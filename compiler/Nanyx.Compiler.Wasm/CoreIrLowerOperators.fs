/// How the lowering (see `CoreIrLower`) lowers a binary operator: `++` on a list literal, `++` of lists and strings,
/// comparisons, `and` and `or`, and the arithmetic that isn't a call.
module internal Transpiler.Wasm.CoreIrLowerOperators

open NyxCompiler
open Parser.Program
open Transpiler.Wasm.WasmRuntime
open Transpiler.Wasm.Wat
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrLowerTypes
open Transpiler.Wasm.CoreIrLowerScope

/// What lowering a binary operator needs from the function being lowered.
type OperatorTools =
    { /// The type of an expression, at the function's type arguments.
      TypeOf: Expression -> IrType
      /// Lowers expressions to atoms, binding a temporary for each that isn't one, and passes them on.
      Atoms: Scope -> Expression list -> (Atom list -> Expr) -> Expr
      /// Lowers an expression in tail position, adapted to the type it is given.
      Branch: Scope -> Expression -> IrType -> Expr
      /// Binds a value to a temporary, and passes it on as an atom.
      BindTemp: Expr -> (Atom -> Expr) -> Expr
      /// Lowers an expression to a value that is not a `Let`, and passes that on.
      Complex: Scope -> Expression -> (Expr -> Expr) -> Expr }

/// The operands of a chain of `++` on strings, `"a" ++ s ++ "b"`, in order, whichever way it groups.
let rec private joinedStrings (tools: OperatorTools) (expr: Expression) : Expression list =
    match expr.Kind with
    | BinaryOp("++", _, left, right) when tools.TypeOf left = IrString -> joinedStrings tools left @ joinedStrings tools right
    | _ -> [ expr ]

/// Whether lowering `expr`, a `++`, stores its operands in locals: a chain of `++` on strings with an operand that isn't
/// a literal is an interpolated string, which holds its holes in them.
let storesHoles (tools: OperatorTools) (expr: Expression) =
    match expr.Kind with
    | BinaryOp("++", _, left, _) when tools.TypeOf left = IrString ->
        joinedStrings tools expr |> List.exists (fun operand -> match operand.Kind with LiteralExpr(StringLit _) -> false | _ -> true)
    | _ -> false

/// The binary operator `op` on `left` and `right`, at `expr`.
let binaryOp (tools: OperatorTools) (scope: Scope) (expr: Expression) (op: string) (left: Expression) (right: Expression) (k: Expr -> Expr) : Expr =
    match op, left, right with
    | "++", Kind (ListExpr items), rest when not items.IsEmpty ->
        // `[a, b] ++ rest`, which is what `[a, b, ...rest]` is: a cell for each element, put in front of `rest`
        // rather than copied from a list of their own. The elements are evaluated first, then `rest`, as `++`
        // evaluates them.
        let ty = tools.TypeOf expr
        tools.Atoms scope (items @ [ rest ]) (fun atoms ->
            let tail = List.last atoms
            let cons head tail = Expr.make (CallRuntime(Helpers.listCons, [ head; tail ], true)) ty
            let rec build (heads: Atom list) (k: Expr -> Expr) =
                match heads with
                | [ head ] -> k (cons head tail)
                | head :: others -> build others (fun inner -> tools.BindTemp inner (fun cell -> k (cons head cell)))
                | [] -> cannot "an empty list in front of ++"
            build (List.take items.Length atoms) k)
    | "++", _, _ when tools.TypeOf left = IrString ->
        // A chain of `++` on strings is the interpolated string of its operands (#3654): the literals its text, the
        // rest its holes, each evaluated once, left to right, and the string built with one allocation. One of
        // literals alone is a literal, so that a top-level value made of them is inlined where it is read rather than
        // built once (see `CoreIrCachedValues.isCached`).
        let literal (operand: Expression) =
            match operand.Kind with
            | LiteralExpr(StringLit value) -> Some value
            | _ -> None
        let operands = joinedStrings tools expr
        match operands |> List.map literal with
        | texts when texts |> List.forall Option.isSome -> k (Expr.make (Atom(AString(texts |> List.choose id |> String.concat ""))) IrString)
        | _ ->
            let parts = operands |> List.map (fun operand -> match literal operand with Some text -> StringText text | None -> StringExpr operand)
            tools.Complex scope { expr with Kind = InterpolatedString parts } k
    | "++", _, _ ->
        // Joining lists: a runtime helper.
        match tools.TypeOf left with
        | IrList _ -> tools.Atoms scope [ left; right ] (fun atoms -> k (Expr.make (CallRuntime(Helpers.listConcat, atoms, true)) (tools.TypeOf expr)))
        | other -> cannot $"the operator `++` on a value of type '{IrType.show other}'"
    | ("==" | "!="), _, _ when (match tools.TypeOf left with
                                | IrString | IrTags _ | IrRecord _ | IrList _ | IrRecursive _ -> true
                                | _ -> false) ->
        // A string, a record, a list and a tag with a payload are pointers: equality compares what they point to,
        // by the operands' structure (see `CoreIrEquality`).
        let helper =
            match tools.TypeOf left with
            | IrString -> Helpers.stringEquals
            | _ -> Helpers.valueEquals
        tools.Atoms scope [ left; right ] (fun atoms ->
            let equal = Expr.make (CallRuntime(helper, atoms, true)) IrBool
            if op = "==" then k equal
            else tools.BindTemp equal (fun result -> k (Expr.make (Prim(Not, [ result ])) IrBool)))
    | ("<" | "<=" | ">" | ">="), _, _ when (match tools.TypeOf left with
                                            | IrString | IrList _ -> true
                                            | IrRecord fields -> IrType.isTuple fields
                                            | _ -> false) ->
        // A string, a tuple and a list are ordered by their structure (see `CoreIrOrdering`): their order, a
        // number, is compared with 0. Records, tags and functions have no order: a local function that orders them
        // is not supported. (A record inside a list or tuple is ordered field by field, only where a generic
        // function orders a `list(a)`, see `CoreIrOrdering`.)
        if IrType.holdsUnordered (tools.TypeOf left) then cannot $"the operator `{op}` on a value of type '{IrType.show (tools.TypeOf left)}'"
        tools.Atoms scope [ left; right ] (fun atoms ->
            let order = Expr.make (CallRuntime(Helpers.valueCompare, atoms, true)) IrInt
            tools.BindTemp order (fun result -> k (Expr.make (Prim(Binary op, [ result; AInt 0L ])) IrBool)))
    | ("and" | "or"), _, _ ->
        // `a and b` evaluates `b` only when `a` is true, and `a or b` only when `a` is false: an `if`. A `b` of a
        // name or a literal, or an operator on those, that is one instruction that cannot trap or call anything, is
        // evaluated anyway, with `i32.and` or `i32.or`, which costs less than a branch. Lowering it to see is done
        // only for those, which lower to nothing but what they give.
        let ty = tools.TypeOf expr
        let isPlain (operand: Expression) =
            match operand.Kind with
            | LiteralExpr _
            | IdentifierExpr _ -> true
            | _ -> false
        let isSmall =
            match right.Kind with
            | BinaryOp(_, _, rightLeft, rightRight) -> isPlain rightLeft && isPlain rightRight
            | _ -> isPlain right
        if isSmall && Expr.isSafeInstruction (tools.Branch scope right ty) then
            tools.Atoms scope [ left; right ] (fun atoms -> k (Expr.make (Prim(Binary op, atoms)) ty))
        else
            tools.Atoms scope [ left ] (fun atoms ->
                let decided = Expr.make (Atom(ABool(op = "or"))) ty
                let right = tools.Branch scope right ty
                let ifTrue, ifFalse = if op = "and" then right, decided else decided, right
                k (Expr.make (If(atoms.Head, ifTrue, ifFalse)) ty))
    | _ when IrType.isFloat (tools.TypeOf left) || IrType.isFloat (tools.TypeOf right) ->
        // An instruction on the floats' values.
        // `//` and `%` have no instruction: each calls a runtime helper (see `CoreIrEmit`).
        if op <> "//" && op <> "%" && (wasmFloatInstruction op).IsNone then cannot $"the operator `{op}` on floats"
        let ty = tools.TypeOf expr
        tools.Atoms scope [ left; right ] (fun atoms -> k (Expr.make (Prim(FloatBinary op, atoms)) ty))
    | "/", _, _ -> tools.Atoms scope [ left; right ] (fun atoms -> CoreIrLowerDivision.fractional tools.BindTemp atoms (tools.TypeOf expr) k)
    | _ ->
        if op <> "//" && (wasmBinaryInstruction op).IsNone then cannot $"the operator `{op}`"
        for operand in [ left; right ] do
            match tools.TypeOf operand with
            | IrInt | IrSized _ | IrBool | IrUnit | IrError -> ()
            | other -> cannot $"the operator `{op}` on a value of type '{IrType.show other}'"
        let ty = tools.TypeOf expr
        tools.Atoms scope [ left; right ] (fun atoms -> k (Expr.make (Prim(Binary op, atoms)) ty))
