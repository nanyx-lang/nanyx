namespace Parser.Program

/// A foreign function (see the foreign functions page): `def name: T` at the top level with no value, which an
/// `@extern("module", "name")` before it makes an import of the WebAssembly module. The parser makes its value a call
/// to the built-in "__extern" with no arguments, spanning the declaration; once the attribute is applied, the call has
/// the import's module and name as its arguments. Nothing else makes such a call.
module ExternSyntax =
    let builtIn = "__extern"

    /// The value of a def written without one, before an `@extern` names its import.
    let (|Bodiless|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, []) when name = builtIn -> Some ()
        | _ -> None

    /// The module and name of the import a foreign function is.
    let (|Import|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, [ Kind (LiteralExpr(StringLit importModule)); Kind (LiteralExpr(StringLit importName)) ]) when name = builtIn ->
            Some (importModule, importName)
        | _ -> None

    /// `value`, the bodiless value of a def, as the value of a foreign function that imports `importName` from
    /// `importModule`. It is the same node, so the def's name is still declared by it.
    let import (importModule: string) (importName: string) (value: Expression) =
        let literal text = Expression.from value (LiteralExpr(StringLit text))
        { value with Kind = FunctionCall(builtIn, None, [ literal importModule; literal importName ]) }

/// The value of a def marked `@import`, a function another component exports, which the component built from the program
/// imports: a call of `builtIn` with the WIT interface's full name and the function's.
module ComponentImportSyntax =
    let builtIn = "__componentImport"

    /// The WIT interface and the function a component import names, and the names it gives the function's parameters,
    /// none if it gives none.
    let (|Import|_|) (kind: ExpressionKind) =
        match kind with
        | FunctionCall(name, _, Kind (LiteralExpr(StringLit witInterface)) :: Kind (LiteralExpr(StringLit functionName)) :: parameters) when name = builtIn ->
            let names = parameters |> List.choose (function Kind (LiteralExpr(StringLit parameter)) -> Some parameter | _ -> None)
            if names.Length = parameters.Length then Some (witInterface, functionName, names) else None
        | _ -> None

    /// `value`, the bodiless value of a def, as the value of a component import of `functionName` from `witInterface`,
    /// whose parameters are named `parameters`, or not named if it is empty. It is the same node, so the def's name is
    /// still declared by it.
    let import (witInterface: string) (functionName: string) (parameters: string list) (value: Expression) =
        let literal text = Expression.from value (LiteralExpr(StringLit text))
        { value with Kind = FunctionCall(builtIn, None, literal witInterface :: literal functionName :: List.map literal parameters) }

/// A linter rule as an attribute's argument names it, `default/unusedBindings`: the linter's name and the rule's,
/// written with no spaces around the `/`, which the parser reads as a division of the two names. `@allow` takes rules
/// separated by `,`, which are a tuple of them.
module LinterRuleSyntax =
    let separator = "/"

    /// The linter and the rule `expr` names, if it names one.
    let (|Rule|_|) (expr: Expression) =
        match expr.Kind with
        | BinaryOp(op, _, Kind (IdentifierExpr linter), Kind (IdentifierExpr rule)) when op = separator -> Some (linter, rule)
        | _ -> None

    /// The rules an attribute's argument names, each with the expression that names it, if it names only rules.
    let (|Rules|_|) (argument: Expression) =
        let items = match argument.Kind with TupleExpr items -> items | _ -> [ argument ]
        let rules = items |> List.choose (fun item -> match item with Rule(linter, rule) -> Some (linter, rule, item) | _ -> None)
        if rules.Length = items.Length then Some rules else None

/// How a workflow keyword takes the expression after it, as `@customKeywordType(#kind)` on its member says (see the
/// workflows page). `k! e` is `k(e, { rest of the block })` for `Bind`, `k({ e }, { rest of the block })` for `BindF`,
/// and `k({ e })` for `Delay`, which rewrites nothing else and needs no builder. A lambda with a `Yield` keyword in it
/// is a lazy sequence, `k! e` with the rest of its block `seq.cons(e, { rest of the block })`, and calls no member. A
/// `Collect` member, of type `a -> ()`, is called with each statement of a lambda that is given its context whose value is
/// not `()`, with no keyword written: `emit` collects a builder's items (see `CollectStatements`).
[<RequireQualifiedAccess>]
type KeywordKind =
    | Bind
    | BindF
    | Delay
    | Yield
    | Collect

/// The workflow keywords the language reserves (see the workflows page): `try x` and `yield x`, `WorkflowBindExpr`s of
/// `tryKeyword` and `yieldKeyword`, and `return x`, a `WorkflowReturnExpr`. In a builder's block `try` and `return` call
/// the builder's member of the same name; `yield` is of kind `Yield`.
module WorkflowSyntax =
    /// The attribute that gives a context's member a kind: `@customKeywordType(#delay)`.
    let kindAttribute = "customKeywordType"

    /// The kinds `@customKeywordType` takes, each by the tag that names it: `@customKeywordType(#delay)`.
    let keywordKinds = [ "bind", KeywordKind.Bind; "bindF", KeywordKind.BindF; "delay", KeywordKind.Delay; "yield", KeywordKind.Yield; "collect", KeywordKind.Collect ]

    let tryKeyword = "try"
    let yieldKeyword = "yield"
    let returnKeyword = "return"
    /// The keywords written before their value without `!`, as `try x` and `yield x` are.
    let bareKeywords = [ tryKeyword; yieldKeyword ]
    /// The member that is the value of a builder's block that ends without `return`.
    let zeroMember = "zero"
    /// The member that runs a `for` loop whose body uses a keyword: `for(items, { item -> ... }, { ... })`.
    let forMember = "for"
    /// The tag a `for` loop's body gives back when it is done with an item and the loop goes on to the next, as it does
    /// where the body ends: the body's other results, a failure or a `return`'s value, end the loop (see `forMember`).
    let nextItemTag = "__nextItem"

/// How many times the handler of a context's capturing member may resume the continuation it is given, as
/// `@resumes(#once)` on the member says (see the Effect handlers page): never, at most once, or any number of times.
[<RequireQualifiedAccess>]
type Resumption =
    | Never
    | Once
    | Many

/// A context's capturing member: `@resumes(#many)` before `yield: [c] (a, ([c] () -> answer)) -> answer`. Its type
/// declares its continuation, the rest of the handled code, as its last parameter, and a call leaves it out.
module ResumesSyntax =
    /// The attribute that marks a context's member as capturing: `@resumes(#once)`.
    let attribute = "resumes"
    /// The prelude's context that a block that can be captured requires, and the prelude's functions a `use` of an
    /// instance with a capturing member is read as: the one that runs its block, and the one that makes a member of
    /// `arity` arguments of its handler, where there is one.
    let resuming = "Resuming"
    let handle = "__handle"
    /// The prelude's function the handled code's value is passed through, so that the function of its prompt can stop.
    let handled = "__handled"
    /// The prelude's function that closes the handler of a member called with `arity` arguments over the members it
    /// requires, where its `use` is written, where there is one.
    let handlerOf (arity: int) = if arity >= 0 && arity <= 3 then Some $"__handler{arity}" else None
    /// The prelude's function that makes the continuation the runtime gives into the function a handler is given: one
    /// that may be resumed again for a member marked `#many`, and one that is resumed once at most for any other.
    let continuationOf (resumption: Resumption) =
        match resumption with
        | Resumption.Many -> "__continuationAgain"
        | Resumption.Once
        | Resumption.Never -> "__continuation"
    /// The prelude's function that gives a `use` the tie of its handled code's contexts to its continuations'.
    let tying = "__tying"
    /// The prelude's function a continuation typed as its member declares it is passed through to the member made.
    let retied = "__retied"
    let memberOfHandler (arity: int) = if arity >= 0 && arity <= 3 then Some $"__resuming{arity}" else None

    /// What `@resumes` takes, each by the tag that names it: `@resumes(#many)`.
    let resumptions = [ "never", Resumption.Never; "once", Resumption.Once; "many", Resumption.Many ]

/// Units of measure: `dimension Time`, `@storageUnit unit ns: Time` and `unit ms: Time = 1_000us`. The words are not
/// reserved: each begins a declaration only at the start of a top-level item, with a name after it on its line, so code
/// that uses them as names keeps working.
module UnitSyntax =
    /// The word that begins a dimension's declaration.
    let dimensionKeyword = "dimension"

    /// The word that begins a unit's declaration.
    let unitKeyword = "unit"

    /// The attribute that marks a dimension's default display unit, the unit its values are written in when no other
    /// unit is chosen, written on the unit's line: `@baseUnit unit s: Time = 1_000ms`.
    let baseUnitAttribute = "baseUnit"

    /// The attribute that sets a dimension's default storage unit by hand, the unit its values are stored as a number
    /// of, written on the unit's line: `@storageUnit unit ns: Time`.
    let storageUnitAttribute = "storageUnit"

    /// Whether `item` is an attribute that marks a unit, `@baseUnit` or `@storageUnit`.
    let isUnitAttribute (item: TopLevelItem) =
        match item.Kind with
        | Attribute(name, None) -> name = baseUnitAttribute || name = storageUnitAttribute
        | _ -> false

    /// Whether `attribute` marks a unit and `next`, the item after it, is the unit's declaration or another attribute
    /// that marks it, as in `@storageUnit @baseUnit unit ns: Time`.
    let isUnitAttributeDeclaration (attribute: TopLevelItem) (next: TopLevelItem) =
        isUnitAttribute attribute
        && match next.Kind with
           | UnitDecl _ -> true
           | _ -> isUnitAttribute next

    /// Each unit's declaration among `items`, with the names of the attributes right before it that mark it.
    let unitsWithAttributes (items: TopLevelItem list) : (TopLevelItem * string list) list =
        items
        |> List.fold
            (fun (marks, units) item ->
                match item.Kind with
                | Attribute(name, None) when isUnitAttribute item -> marks @ [ name ], units
                | UnitDecl _ -> [], (item, marks) :: units
                | _ -> [], units)
            ([], [])
        |> snd
        |> List.rev

    /// The operators that join dimensions in a derived dimension, `Length / Time` and `Time * Time` (`TypeProduct`,
    /// `TypeQuotient`), as they are written.
    let times = "*"

    let over = "/"

    /// A number with a unit as it is written: `500ms`.
    let written (number: WrittenNumber) (unitName: string) = WrittenNumber.text number + unitName
