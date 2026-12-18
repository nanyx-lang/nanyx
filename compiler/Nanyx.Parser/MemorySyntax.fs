namespace Parser.Program

/// `mut x = e` (see the memory page) declares a cell that holds the value of `e`: a def of `x` whose value is a call to
/// the built-in "__mut" with `e`, spanning the declaration. Nothing else makes such a call: `mut` is not an expression.
module MutSyntax =
    let builtIn = "__mut"

    /// The value a cell is made with.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ value ]) when name = builtIn -> Some value
        | _ -> None

/// `x := e` (see the memory page): a call to the built-in "__assign" with the cell and its new value. Its name span is
/// the `:=`.
module AssignSyntax =
    let builtIn = "__assign"

    /// What is assigned to, and the value assigned.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ target; value ]) when name = builtIn -> Some (target, value)
        | _ -> None

/// The cells of a `memory` block (see `MutSyntax`) as the backend is given them, once the type checker has found them:
/// calls to built-ins no code can write. A cell no lambda captures is a local, still made with `__mut` and changed
/// with `__assign`, and each read of it is a call to `read`. A cell a lambda captures is a box the lambdas share, made
/// with `box`, read with `unbox` and changed with `setBox`. A `for` loop's body is not such a lambda: it runs where it is.
module CellSyntax =
    let read = "__cell_read"
    let box = "__cell_box"
    let unbox = "__cell_unbox"
    let setBox = "__cell_set"

/// Passing a cell to a function (see the memory page). `mut T` is the type of a cell that holds a `T`, a `TypeApply` of
/// `typeName`. `{ mut cell -> ... }` takes one: a parameter annotated `mut _`, or `mut T` for `mut cell: T`, with no
/// source of its own, so that it is written back as it was. `f(mut x)` passes the cell `x`: a call to the built-in
/// "__mut_arg" with the cell's name, spanning both.
module CellPassingSyntax =
    let typeName = "mut"
    let argument = "__mut_arg"

    /// The annotation of a parameter written `mut name`, or `mut name: T` when `held` is `T`.
    let parameterType (held: TypeExpr option) : TypeExpr =
        TypeExpr.synthetic (TypeApply(typeName, [ held |> Option.defaultWith (fun () -> TypeExpr.synthetic TypeHole) ]))

    /// What a parameter's annotation says when it is written `mut name` (`None`) or `mut name: T` (`Some T`).
    let (|CellParameter|_|) (typeOpt: TypeExpr option) : TypeExpr option option =
        match typeOpt with
        | Some { Kind = TypeApply(name, [ held ]); Span = span } when name = typeName && SourceSpan.isNone span ->
            match held.Kind with
            | TypeHole when SourceSpan.isNone held.Span -> Some None
            | _ -> Some (Some held)
        | _ -> None

    /// The cell an argument passes.
    let (|Argument|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ cell ]) when name = argument -> Some cell
        | _ -> None
