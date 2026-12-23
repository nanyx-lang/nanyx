namespace Parser.Program

/// `if c then a` with no `else` (see the control-flow page): its else branch is `()`, made up where the then branch is
/// written, so the `if` gives `()` when its condition is false.
module IfSyntax =
    /// The else branch a left-out `else` is, for the then branch `thenExpr`.
    let leftOutElse (thenExpr: Expression) = Expression.from thenExpr UnitExpr

    /// Whether `elseExpr`, the else branch of an `if` whose then branch is `thenExpr`, is one a left-out `else` made up.
    let isLeftOut (thenExpr: Expression) (elseExpr: Expression) = elseExpr.Kind = UnitExpr && elseExpr.Span = thenExpr.Span

/// `for xs, ys | arms` (see the loops page): a call to the built-in "__for" with the iterables and then a lambda that
/// takes one element of each, in order. The loop walks the iterables in step and stops when the shortest ends.
module ForSyntax =
    let builtIn = "__for"

    /// What an iterable that is not a list, a sequence, a map or a set is read as where a `for` loop walks it beside
    /// others: the prelude's function that gives its elements as a sequence, collected through its `Iterable`. A `for`
    /// loop in a sequence's block walks its iterable written as a call to it.
    let toSeq = "__toSeq"

    /// What a `for` loop over one such iterable is read as: the prelude's function that calls the loop's lambda on each
    /// element through the iterable's `Iterable`, there and then, so that nothing is made for each element (#3521). It is
    /// given the iterable through `iterating`.
    let forEach = "__forEach"

    /// The prelude's function a `for` loop gives its iterable to `forEach` through: the iterable beside an empty list of
    /// its elements' type, which its call fixes by finding the iterable's `Iterable`, so that the loop's lambda is checked
    /// against the elements' type, as it is against a sequence's.
    let iterating = "__iterating"

    /// The prelude's function that gives the first and the last value a `for` loop over one `Interval(int)` counts
    /// through, which the loop is read as counting from one to the other, as over a range written in place (#3627).
    let intervalCounted = "__intervalCounted"

    /// The local that holds what `intervalCounted` gives, in the block such a loop is read as. No code can write it.
    let counted = "__counted"

    /// What a sequence a `for` loop in a sequence's block walks, which is written `__toSeq(xs)`, is read as instead: the
    /// prelude's function that gives the sequence as it is, its steps' contexts and all.
    let sequenceItself = "__seqItself"

    /// The loop lambda's parameter for an element of the `position`th iterable (counted from 1). Like a shorthand
    /// lambda's parameter, no code can write it.
    let element (position: int) = if position = 1 then "__for_element" else $"__for_element{position}"

    /// A `for` loop's iterables and its loop lambda, with that lambda's parameters and body.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, args) when name = builtIn && args.Length >= 2 ->
            match List.last args with
            | { Kind = Lambda(parameters, body, _) } as loop -> Some (List.take (args.Length - 1) args, loop, parameters, body)
            | _ -> None
        | _ -> None

/// `while condition -> body` (see the loops page): a call to the built-in "__while" with the condition and the body,
/// both evaluated again each time round. The loop ends when the condition is false, and is unit.
module WhileSyntax =
    let builtIn = "__while"

    /// A `while` loop's condition and body.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ condition; body ]) when name = builtIn -> Some (condition, body)
        | _ -> None

/// What a record literal with a spread is made of, in the order written.
type SpreadPart =
    /// `...r`: every field of the record `r`.
    | SpreadRecord of Expression
    /// `name = value`.
    | SpreadField of Identifier * Expression

/// `rec name = value` (see the functions page): a local def whose value is wrapped in a call to the built-in "__rec",
/// which makes the name visible in its own value. A local def without it can't see itself.
module RecSyntax =
    let builtIn = "__rec"

    /// The value of a `rec` def.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ value ]) when name = builtIn -> Some value
        | _ -> None

/// `use C(T)(members)` (see the contexts page): the value `use` loads is a block that defines the instance under the
/// made-up name "__instance", typed `C(T)`, and gives it back, as `def name: C(T) = (members)` then `use name` would.
module UseInstanceSyntax =
    let name = "__instance"

    /// The context at its types, `C(T)`, and the members, of a `use C(T)(members)`.
    let (|Instance|_|) (kind: ExpressionKind) =
        match kind with
        | Block [ { Statement.Kind = DefStatement(false, defined, Some context, members) }
                  { Statement.Kind = ExprStatement { Expression.Kind = IdentifierExpr result } } ] when defined = name && result = name ->
            Some (context, members)
        | _ -> None

/// `{ (x: int): int -> body }` (see the functions page): a lambda's result annotation. The lambda's body is a block that
/// defines its value under the made-up name "__result", typed as written, and gives it back, as
/// `{ (x: int) -> def r: int = body; r }` would.
module LambdaResultSyntax =
    let name = "__result"

    /// The result type and the body as written, of a lambda body whose result is annotated.
    let (|Annotated|_|) (kind: ExpressionKind) =
        match kind with
        | Block [ { Statement.Kind = DefStatement(false, defined, Some resultType, body) }
                  { Statement.Kind = ExprStatement { Expression.Kind = IdentifierExpr result } } ] when defined = name && result = name ->
            Some (resultType, body)
        | _ -> None

/// `f()(args)` (see the functions page): a call on the result of a call is a block that defines that result under the
/// made-up name "__callee" and calls it, as `def g = f()` then `g(args)` would. `f()()()` nests: the callee of the
/// last call is the block for `f()()`.
module CallResultSyntax =
    let name = "__callee"

    /// The expression called, and the call of it by the made-up name, of `callee(args)` where `callee` is not a name.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | Block [ { Statement.Kind = DefStatement(false, defined, None, callee) }
                  { Statement.Kind = ExprStatement ({ Expression.Kind = FunctionCall(called, None, _) } as call) } ] when
            defined = name && called = name ->
            Some (callee, call)
        | _ -> None

/// `timeout: Time = 30.s`, a default on a field of a `type` (see the records page): the compiler declares a private
/// function attached to the type, of no arguments, that gives the default, and a literal of the type that leaves the
/// field out calls it.
module FieldDefaultSyntax =
    /// The name of the function that gives the default of `field`, a field of the type named `typeName`.
    let defName (typeName: Identifier) (field: Identifier) = $"{typeName}.__default_{field}"

/// `on: string = " "`, a default on a named parameter of a def or a context's member (see the functions page): the
/// compiler declares a private function of no arguments that gives the default, as it does for a type's field (see
/// `FieldDefaultSyntax`), and a direct call that leaves the parameter out calls it.
module ParameterDefaultSyntax =
    /// The name of the function that gives the default of `parameter`, a parameter of the def or the context's member
    /// `owner`, `Context.member`.
    let defName (owner: Identifier) (parameter: Identifier) = $"""__default__{owner.Replace(".", "_")}__{parameter}"""
/// `repository?: string`, a field of a type that may be absent (see the records page): shorthand for
/// `repository: #some(string) | #none = #none`, which the parser reads it as, made up where `string` is written. A
/// literal or call that fills it in gives `repository = v`, a `string` it wraps in `#some`, or `repository? = o`, an
/// option it passes as it is, which the parser reads as a call to the built-in "__optional" with `o`.
module OptionalFieldSyntax =
    let builtIn = "__optional"

    /// The type and the default that `x?: T` is read as, for `T` written as `written`.
    let declared (written: TypeExpr) : TypeExpr * Expression =
        let at kind = TypeExpr.at written.Span kind
        at (TypeUnion [ at (TypeTag("some", Some written)); at (TypeTag("none", None)) ]), Expression.at written.Span (TagExpr("none", None))

    /// `T`, where a field's type and default are what `x?: T` is read as (see `declared`).
    let (|Declared|_|) (fieldType: TypeExpr, defaultValue: Expression option) : TypeExpr option =
        match fieldType.Kind, defaultValue with
        | TypeUnion [ { Kind = TypeTag("some", Some written) } as some; { Kind = TypeTag("none", None) } as none ], Some { Kind = TagExpr("none", None); Span = span } when
            written.Span = fieldType.Span && some.Span = fieldType.Span && none.Span = fieldType.Span && span = fieldType.Span ->
            Some written
        | _ -> None

    /// The value `x? = o` gives, for `o` written as `value`.
    let given (value: Expression) = Expression.at value.Span (FunctionCall(builtIn, None, [ value ]))

    /// The option `x? = o` gives as it is.
    let (|Given|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ value ]) when name = builtIn -> Some value
        | _ -> None

/// `ok` (see the tags page): the reserved word for `#some()`, success with nothing to give, which a function that is
/// run for what it does gives so that `try`, `??` and the prelude's option helpers work on it. The parser reads it as
/// `#some()` wherever it is written, a value, a pattern or a type, and the formatter and the type printer write
/// `#some()` as `ok`.
module OkSyntax =
    let keyword = "ok"

    /// The tag `ok` is, with `()` as its payload.
    let tag = "some"

    let expression (span: SourceSpan) = Expression.at span (TagExpr(tag, Some(Expression.at span UnitExpr)))

    let pattern (span: SourceSpan) = Pattern.at span (TagPattern(tag, Some(Pattern.at span UnitPattern)))

    let typeExpr (span: SourceSpan) = TypeExpr.at span (TypeTag(tag, Some(TypeExpr.at span TypeUnit)))

/// `{ url, retries = 3, timeout? -> ... }`: a default, or `?`, on a parameter of a lambda (see the functions page). A def
/// whose value the lambda is writes its defaults there when it has no signature, which makes those parameters named.
/// The parser keeps one in the parameter's annotation, as a record of one field made up for it, `__default`, with the
/// type written, or `_`, and the default; for `?`, with the type and default `x?: T` is read as (see
/// `OptionalFieldSyntax`). The compiler takes it out before it checks the lambda.
module LambdaDefaultSyntax =
    let field = "__default"

    /// The name the compiler gives the input of a def's lambda of one parameter with a default or `?`, whose field the
    /// parameter is.
    let input = "__defaults"

    /// The annotation of a parameter written with `written` as its type, if any, and `value` as its default, or none for
    /// one marked optional.
    let parameterType (written: TypeExpr option) (value: Expression option) : TypeExpr =
        let held = written |> Option.defaultWith (fun () -> TypeExpr.synthetic TypeHole)
        let fieldType, defaultValue =
            match value with
            | Some value -> held, value
            | None -> OptionalFieldSyntax.declared held
        TypeExpr.synthetic (TypeRecord [ TypeField(field, false, Some fieldType, Some defaultValue) ])

    /// What a parameter's annotation says when it is written with a default or `?`: the type written, if any, and the
    /// default, or none for `?`.
    let (|Defaulted|_|) (typeOpt: TypeExpr option) : (TypeExpr option * Expression option) option =
        let written (held: TypeExpr) =
            match held.Kind with
            | TypeHole when SourceSpan.isNone held.Span -> None
            | _ -> Some held
        match typeOpt with
        | Some { Kind = TypeRecord [ TypeField(name, false, Some fieldType, Some value) ]; Span = span } when name = field && SourceSpan.isNone span ->
            match fieldType, Some value with
            | OptionalFieldSyntax.Declared held -> Some (written held, None)
            | _ -> Some (written fieldType, Some value)
        | _ -> None
/// `record with (f = v, ...)` (see the records page): a call to the built-in "__with" with the record and a record of the
/// updated fields.
module WithSyntax =
    let builtIn = "__with"

    /// The record an update copies, and the record of its updated fields.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ record; updates ]) when name = builtIn -> Some (record, updates)
        | _ -> None

/// `(...a, f = v, ...b)` (see the records page): a call to the built-in "__spread" with a record of its parts, in the
/// order written: each spread record a positional field, each field written out a named one. A later part's field
/// replaces an earlier one's.
module SpreadSyntax =
    let builtIn = "__spread"

    /// The parts of a record literal with a spread.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ Kind (RecordExpr fields) ]) when name = builtIn ->
            fields
            |> List.map (function
                | PositionalField record -> SpreadRecord record
                | NamedField(field, value) -> SpreadField(field, value))
            |> Some
        | _ -> None

/// Where a range ends: at a value it includes, `a..b`, at one it leaves out, `a..<b`, or nowhere, `a..`.
[<RequireQualifiedAccess>]
type RangeEnd =
    | Through of Expression
    | Before of Expression
    | Open

/// `a..b` (see the ranges page): a call to the built-in "__range" with its bounds, or with only its start for the
/// unbounded `a..`; `a..<b`, which leaves its end out, a call to "__rangeBefore".
module RangeSyntax =
    let builtIn = "__range"
    let beforeBuiltIn = "__rangeBefore"

    /// The name the type checker gives a range's bound, the first (`0`) or the last (`1`), once it is inferred, to call
    /// the function the range is read as with it (see `InferCalls`).
    let bound (index: int) = $"__rangeBound{index}"

    /// Whether `name` is a range's built-in.
    let isBuiltIn (name: Identifier) = name = builtIn || name = beforeBuiltIn

    /// A range's start, and where it ends.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ first; last ]) when name = builtIn -> Some (first, RangeEnd.Through last)
        | FunctionCall(name, _, [ first; last ]) when name = beforeBuiltIn -> Some (first, RangeEnd.Before last)
        | FunctionCall(name, _, [ first ]) when name = builtIn -> Some (first, RangeEnd.Open)
        | _ -> None

    /// The value a range ends at, if it has an end.
    let last (rangeEnd: RangeEnd) =
        match rangeEnd with
        | RangeEnd.Through last
        | RangeEnd.Before last -> Some last
        | RangeEnd.Open -> None

/// `x \toString`, `x \tryFormat(spec)`, `x \hash` and `x \compare(y)` on a value whose type attaches no such function,
/// as a list, a record, a tag or a unit quantity does not: the pipe calls the prelude's wrapper of the context's member,
/// which requires the context, so the call finds its instance as any call that requires `ToString`, `Format`, `Hash` or
/// `Ord` does (see the compiler's `inferPipe`). These are the members of every context the compiler derives an instance
/// of but `Eq`, whose one member is the operator `==`; a context it comes to derive one of adds its members here. A
/// user's own context has no derived instance: a pipe finds its member attached to the type, in scope in a function
/// that requires it, or loaded by `use`.
module PipedMemberSyntax =
    let toString = "__toStringOf"
    let tryFormat = "__tryFormatOf"
    let hash = "__hashOf"
    let compare = "__compareOf"

    /// The wrapper a pipe to the member `name` calls, if `name` is a member with one.
    let wrapperOf (name: string) =
        match name with
        | "toString" -> Some toString
        | "tryFormat" -> Some tryFormat
        | "hash" -> Some hash
        | "compare" -> Some compare
        | _ -> None

/// `"{x:.2f}"` (see the strings page): a hole with a format spec is a call to the prelude's "__format" with the hole's
/// value and the spec, without its `:`, as a string literal written where the spec is. `__format` writes the value by
/// the spec as `format` does, and no def of the program's own hides it.
module FormatSyntax =
    let builtIn = "__format"

    /// A hole's value, its spec, and where the spec is written.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ value; { Kind = LiteralExpr (StringLit spec); Span = span } ]) when name = builtIn -> Some (value, spec, span)
        | _ -> None

/// `[k => v, ...]` (see the collections page): a call to the prelude's "__map" with a list of the entries, each a
/// tuple of its key and its value, in the order they are written.
module MapSyntax =
    let builtIn = "__map"

    /// A map literal's entries, each its key and its value.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ Kind (ListExpr entries) ]) when name = builtIn ->
            entries
            |> List.map (function
                | Kind (TupleExpr [ key; value ]) -> Some (key, value)
                | _ -> None)
            |> fun pairs -> if pairs |> List.forall Option.isSome then Some (pairs |> List.choose id) else None
        | _ -> None

/// A square-bracket literal of a type that says how to be built from one (see the collections page): `Array[1, 2]`,
/// or `[1, 2]` where an `Array(int)` is expected. It is a call to the type's attached `fromArray` with an array of the
/// items, `Array.fromArray(__arrayOf([1, 2]))`: the prelude's `__arrayOf` makes the array from a list of the items, in
/// which each spread, `...xs`, is a call to the built-in "__spreadItems", which takes a list or an array.
module CollectionSyntax =
    /// The function a type attaches to build a value from an array of a literal's items.
    let fromArray = "fromArray"
    /// The prelude's context of the types a literal can build, which `fromArray` is the member of, and its function
    /// that builds a value of a type variable through it.
    let fromArrayContext = "FromArray"
    let throughFromArray = "__fromArray"
    let arrayOf = "__arrayOf"
    let spread = "__spreadItems"
    /// What a spread is read as, by its operand's type: the prelude's functions that make a list of an array's elements,
    /// of a list's, of a sequence's, and of anything else `Iterable`'s.
    let spreadArray = "__spreadArray"
    let spreadList = "__spreadList"
    let spreadSeq = "__spreadSeq"
    let spreadIterable = "__spreadIterable"

    /// `[a..b]`, a literal whose one item is a range: its values, as the spread `[...(a..b)]` would give them (see the
    /// Intervals and ranges page). A range beside other items is no such literal.
    let (|LoneRange|_|) (kind: ExpressionKind) =
        match kind with
        | ListExpr [ { Kind = RangeSyntax.Call _ } as range ] -> Some range
        | _ -> None

    /// The items of a literal as the parser writes it, each a run of elements or a spread: `[a, b]` is one run,
    /// `[a, ...xs]` is `[a] ++ xs`, whose list runs span the whole literal, and `[k => v]` is a call to `__map` with a
    /// list of the entries as tuples (see `MapSyntax`). `[a..b]` is read as the spread `[...(a..b)]`, which the parser
    /// writes `[] ++ (a..b)` (see `LoneRange`). None for any other expression.
    let segments (literal: Expression) : Choice<Expression list, Expression> list option =
        let segment (x: Expression) =
            match x.Kind with
            | ListExpr items when x.Span = literal.Span -> Choice1Of2 items
            | _ -> Choice2Of2 x
        let rec flatten (x: Expression) =
            match x.Kind with
            | BinaryOp("++", None, a, b) when x.Span = literal.Span -> segment a :: flatten b
            | _ -> [ segment x ]
        match literal.Kind with
        | LoneRange range -> Some [ Choice1Of2 []; Choice2Of2 range ]
        | ListExpr items -> Some [ Choice1Of2 items ]
        | BinaryOp("++", None, _, _) -> Some (flatten literal)
        | FunctionCall(name, _, [ Kind (ListExpr entries) ]) when name = MapSyntax.builtIn -> Some [ Choice1Of2 entries ]
        | _ -> None

    /// The list of a literal's items, written at `span`: each run of elements a list, and each spread a call to
    /// `__spreadItems`, joined with `++`.
    let listOf (span: SourceSpan) (segments: Choice<Expression list, Expression> list) : Expression =
        let part segment =
            match segment with
            | Choice1Of2 elements -> Expression.at span (ListExpr elements)
            | Choice2Of2 spread' -> Expression.from spread' (FunctionCall(spread, None, [ spread' ]))
        match segments with
        | [] -> Expression.at span (ListExpr [])
        | _ -> segments |> List.map part |> List.reduceBack (fun left right -> Expression.at span (BinaryOp("++", None, left, right)))

    /// The call that builds a `typeName` from the items `segments`, written at `span`, whose name is written at
    /// `nameSpan`.
    let build (typeName: Identifier) (nameSpan: SourceSpan option) (span: SourceSpan) (segments: Choice<Expression list, Expression> list) =
        let array = Expression.at span (FunctionCall(arrayOf, None, [ listOf span segments ]))
        FunctionCall($"{typeName}.{fromArray}", nameSpan, [ array ])

    /// `list`, the list of a literal's items `listOf` builds, with its runs and spreads replaced, in order, by
    /// `segments`, keeping its nodes.
    let withSegments (list: Expression) (segments: Choice<Expression list, Expression> list) : Expression =
        let mutable remaining = segments
        let next () =
            match remaining with
            | head :: rest ->
                remaining <- rest
                Some head
            | [] -> None
        let rec rebuild (x: Expression) =
            match x.Kind with
            | BinaryOp("++", None, a, b) ->
                let a = rebuild a
                { x with Kind = BinaryOp("++", None, a, rebuild b) }
            | ListExpr _ ->
                match next () with
                | Some (Choice1Of2 elements) -> { x with Kind = ListExpr elements }
                | _ -> x
            | FunctionCall(name, span, [ _ ]) when name = spread ->
                match next () with
                | Some (Choice2Of2 operand) -> { x with Kind = FunctionCall(name, span, [ operand ]) }
                | _ -> x
            | _ -> x
        rebuild list

    /// The runs and spreads of `list`, a list of a literal's items as `listOf` builds it.
    let rec listSegments (list: Expression) : Choice<Expression list, Expression> list =
        match list.Kind with
        | BinaryOp("++", None, a, b) -> listSegments a @ listSegments b
        | ListExpr items -> [ Choice1Of2 items ]
        | FunctionCall(name, _, [ operand ]) when name = spread -> [ Choice2Of2 operand ]
        | _ -> [ Choice2Of2 list ]

    /// Whether `item`, an item of a literal, is an entry, `k => v`, which the parser writes as a tuple spanning the key.
    let isEntry (item: Expression) =
        match item.Kind with
        | TupleExpr [ key; _ ] -> item.Span = key.Span
        | _ -> false

    /// The type a literal written `T[...]` builds, where it is written, and the list of its items.
    let (|Construct|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, nameSpan, [ Kind (FunctionCall(array, None, [ items ])) ]) when
            array = arrayOf && name.EndsWith($".{fromArray}") ->
            Some (name.Substring(0, name.Length - fromArray.Length - 1), nameSpan, items)
        | _ -> None

    /// A literal of a type variable with a `FromArray`, as it is read: the call of `__fromArray` with the array of its
    /// items, and the list of them.
    let (|ThroughFromArray|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ Kind (FunctionCall(array, None, [ items ])) ]) when name = throughFromArray && array = arrayOf -> Some items
        | _ -> None

/// `not x`: a call to the built-in "not" with its operand.
module NotSyntax =
    let builtIn = "not"

/// `-x`: a call to the built-in "__negate" with its operand. On a built-in number it is the number's negation; on any
/// other type it calls that type's `negate`, the member of the prelude's `Negate` (see "Negate(a)" in the docs'
/// Contexts page).
module NegateSyntax =
    let builtIn = "__negate"

/// `dbg(x)` or `x \dbg` (see the io page): a call to the built-in "dbg", which prints a value and gives it back. A
/// name in scope called `dbg`, such as a def of the module's own, hides it.
module DbgSyntax =
    let builtIn = "dbg"

    /// What `nanyx run --show-values` makes of each value the program binds or gives: a call of this, which no code can
    /// write, around it, lowered as `dbg` is but reported as a shown value, not a written `dbg` (see the backend's
    /// `ShownValues`).
    let shown = "__show"

    /// What `nanyx run --show-values` makes of each function's body: a call of this, which no code can write, around
    /// it, which tells the runtime the function was entered before the body runs (see the backend's `ShownValues`).
    let entered = "__entered"

/// What `nanyx test --coverage` puts at each place it records running (see the backend's `Coverage`): a call of this,
/// which no code can write, whose first argument is the point's number, an integer literal. Alone it is a statement,
/// `__covered(3)`; around an expression, `__covered(3, body)`, it is the expression, recorded as run first.
module CoverageSyntax =
    let covered = "__covered"

    /// A point: its number, and the expression it is around, if any.
    let (|Point|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, Kind (LiteralExpr (IntLit point)) :: rest) when name = covered && rest.Length <= 1 -> Some(int point, List.tryHead rest)
        | _ -> None

/// `assert(condition)`: built in, as `dbg` is, and called by that name where nothing else is named `assert`. Once the
/// condition is typed, the compiler writes each call as a call to `rewritten`, which carries what its message needs:
/// where it is and its source text, then, for each value the message shows, its label and the expression, which is the
/// same node as in the condition, so that the backend evaluates it once (see the compiler's `Asserts`). An
/// `assert(a == b)` is written as a call to `rewrittenEqual`, which carries its two sides before the values: `a`, what
/// came back, and `b`, what was expected.
module AssertSyntax =
    let builtIn = "assert"
    let rewritten = "__assert"
    let rewrittenEqual = "__assert_equal"

    /// The condition of an `assert` as written.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ condition ]) when name = builtIn -> Some condition
        | _ -> None

    /// The condition, the header of the message, the sides of an `==`, what came back and what was expected, and each
    /// value it shows with its label, of an `assert` the compiler has written as a call to `rewritten` or
    /// `rewrittenEqual`.
    let (|Checked|_|) (kind: ExpressionKind) =
        let rec shown (args: Expression list) =
            match args with
            | { Kind = LiteralExpr(StringLit label) } :: value :: rest -> shown rest |> Option.map (fun others -> (label, value) :: others)
            | [] -> Some []
            | _ -> None
        match kind with
        | FunctionCall(name, _, condition :: { Kind = LiteralExpr(StringLit header) } :: actual :: expected :: values) when name = rewrittenEqual ->
            shown values |> Option.map (fun values -> condition, header, Some(actual, expected), values)
        | FunctionCall(name, _, condition :: { Kind = LiteralExpr(StringLit header) } :: values) when name = rewritten ->
            shown values |> Option.map (fun values -> condition, header, None, values)
        | _ -> None

/// The names the compiler makes up: the built-ins syntax is desugared into (`__for`, `__with`) and the temporaries
/// desugared code binds (`__tuple_3_1`) all start with "__", and a function the backend makes for a definition has a
/// made-up part after the definition's name (see `Nanyx.MadeFunctions`). A made-up definition known by its one name
/// has the "__" after its module, `tested/checks:__tests` (see `Nanyx.Name`).
module MadeUpNames =
    let isMadeUp (name: Identifier) = name.StartsWith "__" || name.Contains ":__" || Nanyx.MadeFunctions.isMade name

/// An error deferred to run time (see the deferred errors page): a call to the built-in "__crash" with the message it
/// writes before it stops the program. The compiler makes it in place of code that failed to check; no code can write it.
module CrashSyntax =
    let builtIn = "__crash"

    /// The message a deferred error writes.
    let (|Call|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ Kind (LiteralExpr(StringLit message)) ]) when name = builtIn -> Some message
        | _ -> None
