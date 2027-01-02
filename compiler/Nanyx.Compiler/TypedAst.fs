namespace NyxCompiler

open Parser.Program

type SymbolKind =
    /// A def at the top level of a module.
    | TopLevelValue
    /// A def in a block.
    | LocalValue
    | Parameter
    /// A name a pattern binds, in a match arm or an `if ... is`.
    | PatternVariable
    /// An import: the module it brings in, under its alias if it has one.
    | ImportedModule
    /// A type definition or a context. A name written in a type refers to it; it is not a value in scope.
    | TypeDefinition
    /// A member of a context, declared in the context's definition. A name in a def that requires the context, or
    /// a qualified `Context.member`, refers to it.
    | ContextMember
    /// A unit of measure, declared by a `unit` line. A number written with it, `2km`, refers to it, and so does one in
    /// another unit's definition.
    | UnitOfMeasure

/// Identifies a declaration.
type SymbolId =
    /// A declaration at a module's top level, known by its name: the same symbol each time its module is checked, in
    /// any process, so what imports the module keeps holding the same symbols when the module is checked again.
    | Definition of DefinitionSymbol
    /// Any other, which no other module holds: the next number of the process, like a `NodeId`.
    | Local of int64

/// What tells a declaration at a module's top level from every other.
and DefinitionSymbol =
    { Kind: SymbolKind
      /// The definition's name (see Names, in The compiler's architecture).
      Name: Nanyx.Name
      /// The file of a module that declares no name, which another file may share its module's name with, as
      /// `a/util.nyx` and `b/util.nyx` of a script do. Empty for any other.
      File: string
      /// Which of the declarations of this kind and name in its module this is, from 1: a second is a mistake, or
      /// another context's member of the name.
      Place: int }

module SymbolId =
    let private last = ref 0L

    /// The next number of the process, which no `Local` symbol has.
    let nextNumber () : int64 = System.Threading.Interlocked.Increment(&last.contents)

    let next () : SymbolId = Local (nextNumber ())

    /// Makes `first` the next number, if none from it on has been given (see `NodeId.startAt`).
    let startAt (first: int64) = IdCounter.raiseTo last (first - 1L)

    let private numbers = System.Collections.Concurrent.ConcurrentDictionary<DefinitionSymbol, int64>()
    let private lastNumbered = ref 0L

    /// A number for `id` that no other symbol of the process has, for what must know a symbol by a number: a
    /// `Local`'s own, and for a `Definition` one below zero, the same whenever it is asked for in this process.
    let numberOf (id: SymbolId) : int64 =
        match id with
        | Local number -> number
        | Definition definition -> numbers.GetOrAdd(definition, fun _ -> System.Threading.Interlocked.Decrement(&lastNumbered.contents))
/// A property a built-in type has, read with a dot as a record's field is: `s.length`. A dot on a value reads only
/// these and a record's fields, never a definition attached to the value's type; that is a pipe's.
type BuiltInProperty =
    /// A string's `length`: its number of bytes, as `string.length` gives it.
    | StringLength
    /// A list's `length`: its number of elements, as `list.length` gives it.
    | ListLength

/// Something a name can refer to, and where it is declared. A symbol from an imported module is declared in
/// that module's file.
type Symbol =
    { Id: SymbolId
      Name: string
      Kind: SymbolKind
      Declaration: SourceSpan
      IsExported: bool }

/// Where a name can be written and mean a symbol: the text from its declaration to the end of what declares it.
module Scope =
    /// The scope of a name visible throughout a module, wherever it is declared: a top-level def or an import.
    let wholeModule (file: string) : SourceSpan =
        { File = file; Start = 0; End = System.Int32.MaxValue; StartLine = 0; StartColumn = 0 }

    /// The scope of a name declared at `declaration` and visible until `scopeEnd`: the end of the block for a local,
    /// of the lambda for a parameter, of the arm for a pattern variable. A local def is in scope in its own value, so
    /// it can call itself.
    let until (scopeEnd: int) (declaration: SourceSpan) : SourceSpan =
        { declaration with End = max scopeEnd declaration.End }

/// Where a module's source came from, which decides how its imports are resolved and what is in scope.
type ModuleOrigin =
    /// A file on disk: imports by path are relative to its directory.
    | SourceFile of fullPath: string
    /// A module of the embedded standard library, checkedModule with the compiler intrinsics in scope.
    | StandardLibraryModule of name: string
    /// Source given directly (e.g. by tests): only standard-library imports can be resolved.
    | InMemory

module ModuleOrigin =
    /// The name of the standard library module every other module imports without saying so (`nanyx/prelude`).
    let preludeName = "prelude"

    /// The name of the standard library module whose context, `HostRuntime`, the toolchain provides only to hosts
    /// (`nanyx/host.runtime`).
    let hostRuntimeName = "host.runtime"

    /// The name of the standard library module whose context, `Async`, a function that can wait requires
    /// (`nanyx/async`).
    let asyncName = "async"

/// The call the compiler makes the body of each def that starts a task into (see `TaskScopes`): `nanyx/async`'s
/// `Async.concurrent`, imported under an alias no code can write.
module TaskScopeSyntax =
    /// The scoped context a task belongs to, which `Async.concurrent` supplies.
    let context = "TaskScope"
    let alias = "__async"
    let scopeCall = alias + ".Async.concurrent"
    let private inCallersScopePrefix = "__inScope_"
    /// The made-up name of the def that runs the body of the scope def `name` in its caller's scope, which a scope def
    /// that calls `name` last calls instead (see `TaskScopes`).
    let inCallersScope (name: string) = inCallersScopePrefix + name
    /// The scope def whose body the def of a made-up name runs in its caller's scope (see `inCallersScope`).
    let (|InCallersScope|_|) (name: string) =
        if name.StartsWith inCallersScopePrefix then Some (name.Substring inCallersScopePrefix.Length) else None

/// What makes a nominal type the type it is: the module that defines it, and the name it is defined under there
/// (`Person`, or `money.Money` in a `module money =` block). Two modules that each define a `Person` define two
/// types.
type NominalId =
    { Home: ModuleOrigin
      Name: string }

/// How a parameter of a nominal type lets a value of the type at one argument be given where one at another is expected
/// (see `Variances`): at an argument that it can be given for, `Covariant`, as a `list(undefined)` can be for a
/// `list(int)`; at one that can be given for it, `Contravariant`, as a function's input; at the same one only,
/// `Invariant`; or at any, `Unused`, when the definition never names the parameter.
type Variance =
    | Unused
    | Covariant
    | Contravariant
    | Invariant

/// What a nominal type holds besides its identity and arguments: whether what it is made from is private to its home
/// module, and the variance of each of its parameters, which its definition decides (see `Variances`). Two values are
/// equal when they agree on privacy: a type's variances are those of its definition wherever it is written, and a
/// `TyNominal` made while its definition was still being read holds none yet.
[<CustomEquality; CustomComparison>]
type NominalFacts =
    { IsPrivate: bool
      Variances: Variance list }

    override this.Equals(other: obj) =
        match other with
        | :? NominalFacts as facts -> this.IsPrivate = facts.IsPrivate
        | _ -> false

    override this.GetHashCode() = hash this.IsPrivate

    interface System.IComparable with
        member this.CompareTo(other: obj) =
            match other with
            | :? NominalFacts as facts -> compare this.IsPrivate facts.IsPrivate
            | _ -> invalidArg (nameof other) "A NominalFacts is compared only with another"

/// The order a record type's named fields are written in, for showing it as written: `(string, start: int, length: int)`
/// rather than in the order of the names. It is no part of the type: two records with the same fields are one type
/// whatever the order of each, so an order equals every other. A record whose fields were never written in an order
/// (one inference builds from fields read) has none, and is shown in the order of the names.
[<CustomEquality; CustomComparison>]
type FieldOrder =
    | FieldOrder of string list

    member this.Names = let (FieldOrder names) = this in names

    override _.Equals(other) = other :? FieldOrder
    override _.GetHashCode() = 0

    interface System.IComparable with
        member _.CompareTo(_) = 0

module FieldOrder =
    /// No order: the fields are shown in the order of their names.
    let none = FieldOrder []

    /// The fields of a record written in the order of `fields`.
    let ofList (fields: (string * 'T) list) = FieldOrder(fields |> List.map fst)

    /// `order` less the fields not in `fields`.
    let within (fields: Map<string, 'T>) (FieldOrder names) = FieldOrder(names |> List.filter fields.ContainsKey)


/// What a type variable stands for: any type, or a scoped context's scope (see `FunctionContexts.scoped`).
type TyVarKind =
    | Ordinary
    /// The scope a call that supplies a scoped context starts, which stays the call's (see `ScopedCalls.enter`).
    | CallScope
    /// The scope of the scoped context of this name that a signature writes, shared by every one of that name in it.
    | SignatureScope of context: string
    /// A rest made up for a closed tag union given where a variable is expected, so that one given for it later widens
    /// it to their join rather than having to fit the first (see `JoinRests`, #4038). A match on a union with
    /// one closes it (see `ScrutineeRests`).
    | JoinRest

/// A dimension a measured value is of: base dimensions, each with its exponent, sorted by dimension and none with the
/// exponent 0, so that two equal dimensions are equal lists. A dimension declared with `dimension Time` is `Time` with
/// the exponent 1; the first step of units of measure writes no other (see `Units`).
type Dimension = (NominalId * int) list

/// Internal types used during type inference.
type TyVar =
    { Id: int
      Name: string option
      Kind: TyVarKind }

module TyVar =
    /// The variable `id`, named `name` if it is written in a type, that stands for any type.
    let ordinary (id: int) (name: string option) : TyVar = { Id = id; Name = name; Kind = Ordinary }

    /// The name of the `n`th context variable the compiler infers for an unannotated def, from 1: `'1`, `'2`, ... A
    /// call and an import find a def's context variables by name, so an inferred one needs a name while checking, but
    /// this one is not an identifier, so no annotation can write it. It is never shown: a reader sees `κ`, `λ`, ... (or
    /// `c`, `d`, ... in ASCII), given when the type is printed (see `Unifier.displayRenaming`).
    let inferredContextName (n: int) : string = $"'{n}"

    /// Whether `name` is one `inferredContextName` gives.
    let isInferredContextName (name: string) : bool =
        name.Length > 1 && name[0] = '\'' && name |> Seq.skip 1 |> Seq.forall System.Char.IsDigit

    /// The letters a context variable the compiler inferred is written with where Latin letters are, in order: c, d,
    /// ..., , as an annotation would name it.
    let inferredContextLetters = "cdefghijklmnopqrstuvwxyzab"

    /// The name a type that is printed on its own, with no other variables to keep clear of, gives the context variable
    /// named `name` (see `inferredContextName`): `c` for `'1`, `d` for `'2`, ..., then `c1`, ...
    let inferredContextFallback (name: string) : string =
        let letters = inferredContextLetters
        let index = int (name.Substring 1) - 1
        let round = index / letters.Length
        if round = 0 then string letters[index] else $"{letters[index % letters.Length]}{round}"

    /// Whether `v` is a context variable the compiler inferred (see `inferredContextName`).
    let isInferredContext (v: TyVar) : bool = v.Name |> Option.exists isInferredContextName

type Ty =
    | TyVar of TyVar
    | TyPrimitive of string
    /// A nominal type: its identity, the arguments it is applied to, the type it is made from (its definition's, with
    /// those arguments for its parameters), and whether that is private to its home module and its parameters'
    /// variances. It is written by its own name and its arguments, `Person` or `Box(int)`.
    | TyNominal of NominalId * Ty list * Ty * NominalFacts
    /// A function: its input, its result, and the contexts it requires where it is called (see `FunctionContexts`).
    /// Each context is one applied to its arguments, `TyApply("Console", [])` or `TyApply("Show", [a])`, or a context
    /// variable, `c` in `[c] a -> b`, which stands for any contexts. A function that requires none is pure.
    | TyFunc of Ty * Ty * Ty list
    /// A record: its fields, by name (a positional field's is its index, `0`), and the order its named ones are written
    /// in, which only showing it reads (see `FieldOrder`).
    | TyRecord of Map<string, Ty> * FieldOrder
    /// A record known to have at least these fields, its others standing for the row variable: what reading `p.name`
    /// tells inference about a `p` of no other known type. The variable is solved to a record (or another open one)
    /// with the remaining fields, as a union's rest variable is to its remaining tags.
    | TyOpenRecord of Map<string, Ty> * TyVar
    | TyTag of string * Ty option
    | TyApply of string * Ty list
    | TyUnion of Ty list
    /// A type alias by name, with its arguments, and the type it stands for. It is that type in every way but how it
    /// is written: inference, unification and codegen look straight through it, and a type shown to a reader keeps
    /// the name the user gave it (`Customer`, not `(name: string)`). An alias that names itself holds its definition
    /// closed instead, and is unfolded where it is looked through (see `RecursiveAliases`).
    | TyAlias of string * Ty list * Ty
    /// What a recursive alias stands for, closed: its definition, in which its parameters are `TyParam`s and it names
    /// itself as `TySelf`, so that it has no type variables, and the arguments it is applied to. It is only ever what
    /// a `TyAlias` stands for (see `RecursiveAliases`).
    | TyRecursive of body: Ty * args: Ty list
    /// The recursive alias being defined, named inside its own definition, with its arguments.
    | TySelf of Ty list
    /// The parameter at this position of the recursive alias whose definition this is in.
    | TyParam of int
    /// In a member's definition in a group of types that name each other (see `TyGroup`), the member at this position,
    /// with its arguments.
    | TyMember of int * Ty list
    /// What a type of a group of types that name each other is closed over, as the body of its `TyRecursive`: the
    /// definition of every member of the group, in each of which a member's parameters are `TyParam`s and each name of a
    /// member is a `TyMember`, and which member this type is (see `RecursiveAliases`).
    | TyGroup of selected: int * members: GroupMember list
    /// A scoped context's scope, a type variable, as the context and a cell's type hold it (see
    /// `FunctionContexts.scoped`). A reader never sees it.
    | TyScope of Ty
    /// The contexts a type generic in contexts carries, as the last argument of its nominal type (see
    /// `FunctionContexts.carried`). A reader writes them in front of the type, `[FileSystem] Stream(string)`.
    | TyContexts of Ty list
    /// A measured value: a number of the storage type with a dimension, `Time(int)`, which is its storage at run time,
    /// measured in the dimension's default storage unit (see `Units`).
    | TyMeasure of Dimension * storage: Ty

/// A member of a group of types that name each other (see `TyGroup`): its name, its identity and whether it is private
/// when it is a nominal type rather than an alias, and its closed definition.
and GroupMember =
    { Name: string
      Nominal: (NominalId * NominalFacts) option
      Body: Ty }

/// The types a type is made of, one level down, for walks that treat most cases alike: such a walk matches the cases it
/// treats differently, and hands the others to `Ty.map`, `Ty.fold` or `Ty.exists`.
module Ty =
    /// `types` with each one once, the first of those that are equal kept, as `List.distinct` gives them. A substitution
    /// asks this of every union it is applied to, most of which have a member or two, so a short list is compared
    /// member by member rather than hashed into a set.
    let distinct (types: Ty list) : Ty list =
        match types with
        | [] | [ _ ] -> types
        | [ first; second ] -> if first = second then [ first ] else types
        | _ when List.length types > 16 -> List.distinct types
        | _ -> ([], types) ||> List.fold (fun kept ty -> if List.contains ty kept then kept else ty :: kept) |> List.rev

    /// The types `ty` is made of, one level down: a nominal's or an alias's arguments then what it stands for, a function's input, result and contexts, a record's fields in order of their names, an open record's fields
    /// then its row as a variable, a tag's payload, an applied type's arguments, a union's members, the contexts a type
    /// carries, a closed recursive definition then its arguments, the arguments of a reference to the alias or to a
    /// member of a group inside one, the definitions of a group's members, and a measured value's storage.
    let children (ty: Ty) : Ty list =
        match ty with
        | TyVar _
        | TyPrimitive _
        | TyParam _ -> []
        | TyRecursive(body, args) -> body :: args
        | TySelf args
        | TyMember(_, args) -> args
        | TyGroup(_, members) -> members |> List.map _.Body
        | TyNominal(_, args, underlying, _) -> args @ [ underlying ]
        | TyAlias(_, args, underlying) -> args @ [ underlying ]
        | TyFunc(input, output, contexts) -> input :: output :: contexts
        | TyRecord(fields, _) -> fields |> Map.toList |> List.map snd
        | TyOpenRecord(fields, row) -> (fields |> Map.toList |> List.map snd) @ [ TyVar row ]
        | TyTag(_, payload) -> Option.toList payload
        | TyApply(_, args)
        | TyUnion args
        | TyContexts args -> args
        | TyScope scope -> [ scope ]
        | TyMeasure(_, storage) -> [ storage ]

    /// `types` with `f` applied to each, or `types` itself, the same list, when `f` gives each back as it is: a
    /// substitution leaves most types it is applied to as they are, and makes no copy of them then.
    let mapList (f: Ty -> Ty) (types: Ty list) : Ty list =
        let rec go (index: int) (rest: Ty list) =
            match rest with
            | [] -> types
            | ty :: more ->
                let mapped = f ty
                if obj.ReferenceEquals(mapped, ty) then go (index + 1) more
                else List.take index types @ (mapped :: List.map f more)
        go 0 types

    /// `fields` with `f` applied to each field's type, or `fields` itself when `f` gives each back as it is (see
    /// `mapList`).
    let mapFields (f: Ty -> Ty) (fields: Map<string, Ty>) : Map<string, Ty> =
        let mutable changed = []
        fields
        |> Map.iter (fun name field ->
            let mapped = f field
            if not (obj.ReferenceEquals(mapped, field)) then changed <- (name, mapped) :: changed)
        changed |> List.fold (fun acc (name, mapped) -> acc |> Map.add name mapped) fields

    /// `ty` with `f` applied to each of the types it is made of, one level down (see `children`). An open record's row
    /// is kept as it is. When `f` gives each back as it is, so is `ty`, the same object (see `mapList`).
    let map (f: Ty -> Ty) (ty: Ty) : Ty =
        let same (a: obj) (b: obj) = obj.ReferenceEquals(a, b)
        match ty with
        | TyVar _
        | TyPrimitive _
        | TyParam _ -> ty
        | TyRecursive(body, args) ->
            let body', args' = f body, mapList f args
            if same body' body && same args' args then ty else TyRecursive(body', args')
        | TySelf args ->
            let args' = mapList f args
            if same args' args then ty else TySelf args'
        | TyMember(index, args) ->
            let args' = mapList f args
            if same args' args then ty else TyMember(index, args')
        | TyGroup(selected, members) ->
            let bodies = members |> List.map (fun m -> m, f m.Body)
            if bodies |> List.forall (fun (m, body) -> same body m.Body) then ty
            else TyGroup(selected, bodies |> List.map (fun (m, body) -> { m with Body = body }))
        | TyNominal(id, args, underlying, facts) ->
            let args', underlying' = mapList f args, f underlying
            if same args' args && same underlying' underlying then ty else TyNominal(id, args', underlying', facts)
        | TyAlias(name, args, underlying) ->
            let args', underlying' = mapList f args, f underlying
            if same args' args && same underlying' underlying then ty else TyAlias(name, args', underlying')
        | TyFunc(input, output, contexts) ->
            let input', output', contexts' = f input, f output, mapList f contexts
            if same input' input && same output' output && same contexts' contexts then ty else TyFunc(input', output', contexts')
        | TyRecord(fields, order) ->
            let fields' = mapFields f fields
            if same fields' fields then ty else TyRecord(fields', order)
        | TyOpenRecord(fields, row) ->
            let fields' = mapFields f fields
            if same fields' fields then ty else TyOpenRecord(fields', row)
        | TyTag(_, None) -> ty
        | TyTag(name, Some payload) ->
            let payload' = f payload
            if same payload' payload then ty else TyTag(name, Some payload')
        | TyApply(name, args) ->
            let args' = mapList f args
            if same args' args then ty else TyApply(name, args')
        | TyUnion items ->
            let items' = mapList f items
            if same items' items then ty else TyUnion items'
        | TyScope scope ->
            let scope' = f scope
            if same scope' scope then ty else TyScope scope'
        | TyContexts contexts ->
            let contexts' = mapList f contexts
            if same contexts' contexts then ty else TyContexts contexts'
        | TyMeasure(dimension, storage) ->
            let storage' = f storage
            if same storage' storage then ty else TyMeasure(dimension, storage')

    /// `f` folded over the types `ty` is made of, one level down, in the order `children` gives them.
    let fold (f: 'State -> Ty -> 'State) (state: 'State) (ty: Ty) : 'State = children ty |> List.fold f state

    /// Whether `predicate` holds for one of the types `ty` is made of, one level down.
    let exists (predicate: Ty -> bool) (ty: Ty) : bool = children ty |> List.exists predicate

module Dimension =
    /// The dimension `id` declares, alone.
    let ofBase (id: NominalId) : Dimension = [ id, 1 ]

    /// The base dimensions of `parts`, each once, with the sum of its exponents, but for those that sum to none, in
    /// order of their names, and of their home modules only between two of one name: so a dimension is one list however
    /// it is written, `Length * Time / Time` is `Length`, and it is written the same however its program is compiled,
    /// from files or from memory (#3240).
    let private normalized (parts: (NominalId * int) list) : Dimension =
        parts
        |> List.groupBy fst
        |> List.map (fun (id, each) -> id, each |> List.sumBy snd)
        |> List.filter (fun (_, exponent) -> exponent <> 0)
        |> List.sortBy (fun (id, _) -> id.Name, id.Home)

    /// The dimension of a product of a value of `left` and one of `right`: their exponents added.
    let multiply (left: Dimension) (right: Dimension) : Dimension = normalized (left @ right)

    /// The dimension of a value of `left` divided by one of `right`: `right`'s exponents taken off `left`'s.
    let divide (left: Dimension) (right: Dimension) : Dimension =
        normalized (left @ (right |> List.map (fun (id, exponent) -> id, -exponent)))

    /// Whether `dimension` is a product or quotient of dimensions, not one alone.
    let isDerived (dimension: Dimension) : bool =
        match dimension with
        | [ _, 1 ] -> false
        | _ -> true

    /// The base dimensions `dimension` multiplies by, each as many times as its exponent says, and those it divides by.
    let parts (dimension: Dimension) : NominalId list * NominalId list =
        let repeated (sign: int) =
            dimension |> List.collect (fun (id, exponent) -> if sign * exponent > 0 then List.replicate (abs exponent) id else [])
        repeated 1, repeated -1

    /// `dimension` written with `written` for each base dimension, joined by `times` and `over`: `Length / Time`,
    /// `Time * Time`, or `Length / (Time * Time)`, with a divisor of more than one part in brackets. A dimension of
    /// nothing above a divisor is written `1`.
    let writtenWith (written: NominalId -> string) (times: string) (over: string) (dimension: Dimension) : string =
        let above, below = parts dimension
        let product (ids: NominalId list) = ids |> List.map written |> String.concat times
        let dividend = if above.IsEmpty then "1" else product above
        match below with
        | [] -> dividend
        | [ single ] -> dividend + over + written single
        | _ -> $"{dividend}{over}({product below})"

    /// What joins the parts of a product of dimensions as source writes it, `Mass * Time`, and as a reader is shown it,
    /// with a multiplication sign, `Mass × Time`.
    let sourceTimes, shownTimes = " * ", " × "

    /// `dimension` as source writes it: `Time`, or a product and quotient of dimensions, `Length / Time`, `Mass * Time`.
    let text (dimension: Dimension) : string = writtenWith _.Name sourceTimes " / " dimension

    /// `dimension` as a message or a type shown to a reader writes it: as `text`, but with a product written with a
    /// multiplication sign, `Mass × Time`.
    let shown (dimension: Dimension) : string = writtenWith _.Name shownTimes " / " dimension

    /// `dimension` written where it is applied to a number, as a measured value is written by `dbg`: `Time`, or a
    /// derived dimension in brackets, `(Length / Time)`, so that `(Length / Time)(1.0)` doesn't read as `Length` over
    /// `Time(1.0)` (#2970).
    let applied (dimension: Dimension) : string = if isDerived dimension then $"({text dimension})" else text dimension

    /// A value of `dimension` stored as `storage`: a measured value, or the plain number a dimension of nothing is, as
    /// `Length / Length` is.
    let measured (dimension: Dimension) (storage: Ty) : Ty =
        if dimension.IsEmpty then storage else TyMeasure(dimension, storage)

/// A simple typed expression placeholder for future expansion. `Arguments` are a call's arguments (a pipe's
/// include the piped value first), so a lambda passed to a call keeps its inferred type.
type TypedExpr =
    { Expr: Expression; Type: Ty; Body: TypedExpr option; Statements: TypedStatement list option; MatchArms: TypedMatchArm list option
      Arguments: TypedExpr list option }

and TypedPattern =
    { Pattern: Pattern; Type: Ty }

and TypedMatchArm = TypedPattern list * TypedExpr

and TypedStatement =
    | TypedDefStatement of bool * Identifier * TypeExpr option * TypedExpr
    | TypedExprStatement of TypedExpr
    | TypedImportStatement of ImportItem list
    | TypedTypeDefStatement of Identifier * TypeDefModifier list * (Identifier * TypeExpr option) list * TypeExpr
    | TypedUseStatement of TypedExpr

type TypedDefinition =
    | TypedValueDef of bool * Identifier * TypeExpr option * TypedExpr
    | TypedTypeDef of Identifier * TypeDefModifier list * (Identifier * TypeExpr option) list * TypeExpr

type TypedTopLevelItem =
    | TypedModuleDecl of ModuleName
    | TypedImport of ImportItem list
    | TypedDef of TypedDefinition
    | TypedExprItem of TypedExpr

/// A type definition: its parameters, the type it stands for, and the symbol it declares (`None` for one the
/// compiler made up, which has no name written in the source). Each parameter's variable is named as the parameter
/// is written. A context's `Members` are its members' symbols, by name; any other type has none. `Name` is the name
/// the type is defined under in `Home`, the module that defines it, whatever it is written as elsewhere (`m.Email`
/// under an alias): the two are a nominal type's identity (see `TypeDefInfo.nominalId`).
/// An attribute written before a field of a record type's definition, `@json(name = "user_id")`: its name, and its
/// argument's values as text, each by its field's name, or by its position in a tuple (`"0"` for a lone value). A
/// type's description gives them to a library that reads the field (see `TypeValues.descriptionMembers`).
type FieldAttribute =
    { Name: string
      Arguments: (string * string) list }

type TypeDefInfo =
    { Name: string
      Home: ModuleOrigin
      /// The type's parameters: those its definition writes, `WrittenParameters` of them, then a storage for each field
      /// declared at a dimension alone, `timeout: Time`, which the type is generic in though it doesn't write it (#3984).
      Parameters: TyVar list
      /// How many of `Parameters` the definition writes, as a use of the type writes its arguments: the first.
      WrittenParameters: int
      Underlying: Ty
      /// Declared `protected` or `private`: a nominal type, as opposed to an alias of its shape.
      IsNominal: bool
      IsPrivate: bool
      /// The variance of each of `Parameters`, as its definition decides it (see `Variances`), all `Invariant` until it
      /// is worked out.
      Variances: Variance list
      IsContext: bool
      /// Declared `scoped context`.
      IsScoped: bool
      /// The scoped context whose scope each value of the type belongs to, as `type Cursor = [Tx] protected (...)`
      /// declares it: the value carries the scope as a last argument its type is applied to, which is never shown.
      ScopedBy: string option
      /// For a type in a scoped context's scope, the variable `Underlying` writes that scope as: what the type's
      /// representation holds of the scope is of the value's own (see `TypeResolution.undeclaredHeldScopes`).
      Scope: TyVar option
      /// For a type generic in contexts, as `type Stream(a) = [k] protected (...)` declares it, the context variable
      /// `Underlying` writes its contexts as. A value carries its contexts as a last argument its type is applied to (see
      /// `FunctionContexts.carried`), after the scope of a type in a scoped context's scope, if any.
      ContextVariable: TyVar option
      /// A context's associated types, by name: the last of its `Parameters`, which a signature does not write (see
      /// `AssociatedTypes`). Empty for any other type.
      AssociatedTypes: string list
      /// Which of `AssociatedTypes` are associated contexts, each a context variable the instance fixes (see
      /// `AssociatedTypes`). Empty for any other type.
      AssociatedContexts: string list
      /// The contexts its parameters must have, as `type [Num(a)] Length(a)` writes them, each applied to some of
      /// `Parameters` by name (see `TypeBounds`). Empty for a type with no bound.
      Bound: BoundContext list
      Symbol: SymbolId option
      Members: Map<string, SymbolId>
      /// The doc comment the definition has, as Markdown, or empty: what the type's description says of it.
      Doc: string
      /// The attributes written before each field of a record type's definition, or each member of a context's, by the
      /// field's name: `@customKeywordType(#collect)` before `emit` (see `CollectStatements`).
      FieldAttributes: Map<string, FieldAttribute list>
      /// The function that gives the default of each named field of a record type's definition that has one, by the
      /// field's name: its name where this module calls it (see `FieldDefaults`).
      FieldDefaults: Map<string, string>
      /// The source text of each of those defaults, by the field's name, as a reader is shown it.
      DefaultTexts: Map<string, string>
      /// The named fields of a record type's definition written `x?: T`, which a literal gives as `x = v` or `x? = o`
      /// (see `OptionalFieldSyntax`). Each has the default `#none` too.
      OptionalFields: Set<string>
      /// Declared `dimension Time` or `dimension Bytes(int)`: a kind of quantity, a private nominal type generic in the
      /// number that stores it unless constrained to one (see `Units`).
      IsDimension: bool }

module TypeDefInfo =
    /// The identity of the nominal type `info` defines.
    let nominalId (info: TypeDefInfo) : NominalId = { Home = info.Home; Name = info.Name }

    /// What a nominal type `info` defines holds besides its identity (see `NominalFacts`).
    let facts (info: TypeDefInfo) : NominalFacts = { IsPrivate = info.IsPrivate; Variances = info.Variances }

/// The defaults of the named parameters of a def or a context's member, and those of them marked optional with `?`
/// (see `FieldDefaults`): the function that gives each default, by the parameter's name, where this module calls it.
type NamedDefaults =
    { Defaults: Map<string, string>
      /// The source text of each default, by the parameter's name, as a reader is shown it.
      Texts: Map<string, string>
      Optional: Set<string> }
/// A parameter of the lambda that is the value of a def without a signature, as its defaults make it (see
/// `LambdaDefaultSyntax`): positional, named with a default, or named and marked optional with `?`, each with the type
/// written for it, if any.
type LambdaParameter =
    | PositionalParameter of TypeExpr option
    | DefaultedParameter of TypeExpr option * Expression
    | OptionalParameter of TypeExpr option
/// An attribute that marks a unit: `@storageUnit`, which sets its dimension's default storage unit by hand, or
/// `@baseUnit`, which marks its default display unit (see `Units`).
type UnitMark =
    | StorageUnitMark
    | DisplayUnitMark

/// A unit of measure, `unit ms: Time = 1_000us`: its dimension's identity, how many of the dimension's default storage
/// units it is, exactly, and the module it is declared in, which exports it if `IsExport` (see `Units`). A unit's name
/// is of a kind of its own, apart from values and types.
type UnitInfo =
    { Name: string
      /// What it is a unit of: a dimension, `Time`, or a derived dimension, `Length / Time`.
      Dimension: Dimension
      /// How many of its dimension's default storage units it is; for a unit of a derived dimension, how many of its
      /// parts' default storage units, multiplied and divided as the parts are.
      Scale: Rational
      Home: ModuleOrigin
      IsExport: bool
      /// What it is declared as, as written: a multiple of another unit, `1_000us`, or of its parts' units, `1km / 1hr`;
      /// none for the unit its dimension's others are defined from.
      Multiple: Expression option
      /// The attributes written before it, `@storageUnit` and `@baseUnit`.
      Marks: UnitMark list
      /// Whether it is its dimension's default display unit: the one `@baseUnit` marks, or, if none is marked, its
      /// default storage unit, or the smallest unit that one is a decimal of where the compiler made it up.
      IsDisplay: bool
      /// The symbol of its name, which a number written with it refers to (see `UnitOfMeasure`).
      Symbol: SymbolId option }

module UnitInfo =
    /// Whether `info` is its dimension's default storage unit, the one its values are stored as a number of.
    let isStorage (info: UnitInfo) = info.Scale = Rational.one

    /// The default storage unit of a dimension whose units are `units`, as a number of a unit writes it: the unit's
    /// name, `ns`, or, where no declared unit is one and the compiler made one up, the exact decimal of the smallest unit
    /// it is a decimal of, `0.2mm`. None if `units` has neither.
    let storageText (units: UnitInfo list) : string option =
        match units |> List.tryFind isStorage with
        | Some storage -> Some storage.Name
        | None ->
            Rational.smallestDecimalOf Rational.one (units |> List.map (fun info -> info, info.Scale))
            |> Option.map (fun (info, number) -> number + info.Name)

/// A definition marked `@component`, which a component built from the program exports, in the WIT interface its module
/// names (see `ComponentInterface`).
type ComponentExport =
    { /// The module it is defined in, whose name is the interface's.
      Module: string
      /// Its name in that module.
      Name: string
      /// The name the program knows it by: its own in its module, or the one an import inlines it under.
      Definition: string
      /// Whether it can wait: the type written for it requires `Async`. It is then an `async func`.
      Waits: bool }

/// The crash a test marked `@test(#crashes)` expects, which it passes only by reaching (#3078).
type ExpectedCrash =
    /// Any crash: `@test(#crashes)`.
    | AnyCrash
    /// A crash whose message contains the text: `@test(#crashes("too big"))`.
    | CrashContaining of text: string

/// A row of a test marked `@test(#cases(rows))`, which runs as a test of its own: its number, from 1, which names it,
/// `` `polish notation` [2] ``, and its values as they are written, `(input = "42", expected = 42.0)`.
type TestRow = { Number: int; Values: string }

/// A definition marked `@test`, which a test build runs (see `TypedModule.Tests`); one marked `@test(#cases(rows))` is a
/// test for each of its rows.
type Test =
    { /// The module it is defined in, which groups it with the module's other tests.
      Module: string
      /// Its name in that module: a test is reported as `` geometry.`adds points` ``.
      Name: string
      /// The name the program knows it by: its own in its module, or the one an import inlines it under.
      Definition: string
      /// Where it is written.
      Span: SourceSpan
      /// Whether it is marked `@test(#io)`, and so runs with the console host's real `Console`, `Env` and `FileSystem`
      /// (see `Hosts.ioTestContexts`).
      Io: bool
      /// The crash it is marked to expect, if it is: it passes only by reaching one.
      Crashes: ExpectedCrash option
      /// The row it runs, for a test marked `@test(#cases(rows))`, which is a test for each of its rows (see `TestCases`).
      Row: TestRow option }

/// A member of an ambient context (one the runtime supplies, as the host's prelude's definitions are its `Console`) and the
/// top-level definition that stands in for it (see `TypedModule.AmbientMembers`).
type AmbientMember =
    { Context: string
      Member: string
      Definition: string }

module AmbientMember =
    /// The name an import gives the definition that stands in for `memberName` of the ambient context it imports as
    /// `context`: the member's own name, or under the alias of an aliased import (`c.println` for `c.Console`).
    let definitionName (context: string) (memberName: string) =
        match context.LastIndexOf '.' with
        | dot when dot > 0 -> $"{context.Substring(0, dot)}.{memberName}"
        | _ -> memberName

/// What provides a context where a call requires it, such as `Console`, or `Sum(Point)` from an instance in scope (see
/// `TypedModule.ContextProviders`).
type ContextProvider =
    /// The type of the def around the call declares it: the context as the annotation writes it.
    | FromSignature of SourceSpan
    /// A `use` around the call loads it: the node of the value the `use` loads, as `TypedModule.UseContexts` has it.
    | FromUse of NodeId
    /// The def around the call does not write its type, and is inferred to require the context itself.
    | FromInference
    /// The runtime supplies it, at the top level of the module (see `TypedModule.AmbientContexts`).
    | FromRuntime

/// Where a call finds an instance of a parameterised context its callee requires, such as `Sum(Point)` for a callee
/// that requires `[Sum(a)]`.
type ContextInstance =
    /// An instance in scope where the call is: one a `use` loads, or one the type of the function around the call
    /// declares or, where it does not write its type, was inferred to require. The context is as it is written there
    /// (`Sum(Point)`, `Sum(a)`), with what put it there.
    | InstanceInScope of TypeExpr * ContextProvider
    /// An instance the compiler builds from the definitions attached to the type: each member's name, and the
    /// definition it is (`+`, `Point.+`).
    | InstanceSynthesized of (string * string) list
    /// An instance whose members are definitions that require instances of their own: one the compiler derives from the
    /// parts of a type with type variables in it (see `StructuralInstances`), whose one member's definition requires the
    /// context of each variable, or one built from attached definitions of which some require parameterised contexts,
    /// as `PriorityQueue.step` requires `Ord(p)`. Each member is its name, the definition it is, and the node where the
    /// definition finds the instances it requires, as a call there would (`TypedModule.ContextInstances`), or none for a
    /// definition that requires none. The backend passes such a member as a closure over the definition and those
    /// instances, and any other as `InstanceSynthesized` passes it.
    | InstanceDerived of members: (string * string * NodeId option) list
    /// The compiler's own `ToString` of a built-in type, at an interpolation hole (see `InterpolationHoles`): the
    /// backend writes the value itself.
    | InstanceBuiltIn
    /// The instance of `context`, a parameterised context one of the callee's context variables stands for at the call,
    /// as `ToString(int)` for `c` in `show: [c] ([c] int -> string), int -> string` called with `ToString(int).toString`.
    /// A call's list has one after the contexts the callee writes for each such context it finds one for, which the
    /// backend passes the variable's members from (#4007).
    | InstanceForVariable of context: Ty * instance: ContextInstance

module ContextInstance =
    /// The instance `instance` is, with the context a variable stands for that it is found for left out (see
    /// `InstanceForVariable`): what a call is passed, whichever context it is for.
    let rec unwrapped (instance: ContextInstance) : ContextInstance =
        match instance with
        | InstanceForVariable(_, inner) -> unwrapped inner
        | other -> other

/// A context a call requires, as a type (`Console` is `TyApply("Console", [])`), and what provides it there.
type ProvidedContext = { Context: Ty; Provider: ContextProvider }

/// The module an import brings in: the file it is read from, as its spans name it (a full path, or a standard-library
/// module's import path, `nanyx/string.nyx`), and the name its `module` line declares, if it has one.
type ImportedFile = { File: string; Name: string option }

/// The doc comments of what a module can name, each with what it documents, recorded when the module is checked: the
/// tools read them here as they read types, rather than parse a file for them (see `Documentation.Reader`). A module
/// checked for an import has those of its own file; the root module of a compile has those of every module the compile
/// checked too (see `DocTables`).
type DocTable =
    { /// The doc comment of each symbol declared with one, by the symbol: a def, a type, a context and its members, a
      /// dimension, a unit.
      Symbols: Map<SymbolId, DocComment>
      /// The doc comment of each field of a record type and each tag of a union type declared with one, which have no
      /// symbols of their own, by the symbol of the type whose definition declares it and its name (a tag's without
      /// its `#`).
      Parts: Map<SymbolId * Identifier, DocComment>
      /// The doc comment of each module that has one, by its file, as its spans name it.
      Modules: Map<string, DocComment>
      /// The names each file's top level declares, with where it declares them (see `FileDocComments.TopLevel`), by
      /// the file: where a link in one of the file's doc comments is looked for first.
      TopLevel: Map<string, (Identifier * SourceSpan) list> }

module DocTable =
    let empty: DocTable = { Symbols = Map.empty; Parts = Map.empty; Modules = Map.empty; TopLevel = Map.empty }

    /// The doc comments of both tables, `table`'s where both have one.
    let union (table: DocTable) (other: DocTable) : DocTable =
        let add one two = Map.fold (fun acc key value -> Map.add key value acc) two one
        { Symbols = add table.Symbols other.Symbols
          Parts = add table.Parts other.Parts
          Modules = add table.Modules other.Modules
          TopLevel = add table.TopLevel other.TopLevel }

/// How a module's own definitions are named where the module is the root of a program, which is what the backend
/// compiles: the tools read a module as it is written, and its definitions by the names it writes, and the backend
/// knows every definition by its one name (see `ModuleLinking.rootProgram`).
type RootNames =
    { /// The name of each of the module's own definitions that takes one, by the name the module writes it by.
      Renames: Map<string, string>
      /// How many of `TypedModule.Module`'s items, its last, are the module's own.
      Own: int
      /// The module's declared name, if it declares one.
      Module: string option
      /// Once the names are given, and `Renames` is empty: the name the module writes each of its own definitions by,
      /// by the definition's name. A module's own definitions are exported from its WebAssembly as it writes them,
      /// which is what whatever loads the module calls them by.
      Written: Map<string, string> }

/// A source module of a program, as the program's root holds it for the backend, which compiles a program a module at
/// a time (see Step 4.3, in The compiler's architecture).
[<CustomEquality; NoComparison>]
type ProgramSource =
    { /// The module, by `ModuleOrigins.originKey`.
      Key: string
      /// The module's check, by a number: the same for as long as the process keeps the check, and another once the
      /// module is checked again.
      Check: int64
      /// The modules it merged, by their keys, in the order it merged them.
      Imports: string list
      /// The names the program holds the module's definitions under.
      Definitions: Set<string>
      /// The type the module's check gave one of its nodes, resolved the first time it is asked for, and the same
      /// object for as long as the check is kept; none for a node the check gave no type. It is read from the check,
      /// and holds nothing of a build.
      ExprType: NodeId -> Ty option
      /// The type of the function the call or pipe at one of the module's nodes calls, as `ExprType` gives a node's.
      CalleeType: NodeId -> Ty option }

    override this.Equals(other) =
        match other with
        | :? ProgramSource as other -> this.Key = other.Key && this.Check = other.Check
        | _ -> false

    override this.GetHashCode() = hash this.Key

/// `ExprTypes` holds the resolved type of every expression inference typed, and of every `_` written in a type that
/// it read, by node; `CalleeTypes` the type of
/// the function at each call or pipe, by the call's node; `SymbolTypes` the type of each declaration the module
/// makes itself, by its symbol. Type variables left in them are generalised ones. All three are filled in for the
/// root module of a compile only.
///
/// `Symbols` holds what the module declares and the imported definitions it refers to. `References` says which
/// symbol each name resolved to, by the node of the identifier, call, pipe or qualified name; `ImportReferences`
/// says which import a name brought in by an import came through, a type's name in a type expression among them. `AnnotatedSymbols` are the declarations that
/// write their own type: an annotated def or lambda parameter. `Scopes` says where each name can be written
/// unqualified (see `Scope`): the module's own declarations, the aliases of its imports, and the names its imports
/// and the prelude bring in unqualified, less those the module declares itself.
///
/// `ModuleNames` are the names that can be written anywhere in the module, dotted or not, and the symbol each
/// means: the module's own top-level defs (less those a `module name =` block keeps to itself) and what its imports
/// and the prelude bring in, under the import's alias where it has one (`m.foo`), less what the module declares
/// itself. `ImportedTypes` holds the type each imported definition among them has, as its module gave it.
///
/// `InlinedExprTypes` and `InlinedCalleeTypes` are as `ExprTypes` and `CalleeTypes`, for the nodes of the definitions
/// inlined from the modules the module imports (see `Module`): each resolved as the module it came from resolved it, so
/// that the backend can compile an imported generic definition from its types as it does one of the module's own.
/// Filled in for the root module only, and kept apart from its own types so that what reads those sees only them.
/// `InlinedTypeDefs` holds, the same way, the contexts of the modules those definitions are from that the module's own
/// `TypeDefs` lacks, by name: a context a module keeps private is carried in by no import, but a definition inlined
/// from that module may require it, and the backend types the members it is passed from the context's definition. A
/// module nothing is inlined from gives none, and isn't read for them. All three are found the first time they are
/// asked for, which only the backend does: a check, and the compile of a file that is not the root of a build, never
/// look the inlined definitions' nodes up.
///
/// `ContextInstances` says, by the node of each call (or pipe) to a function that requires a parameterised context,
/// where the call finds each context the callee's type declares, in the order it declares them: `None` for one that is
/// not parameterised, or whose instance is left to be found by its members' names.
///
/// `ContextProviders` says, by the node of each call (or pipe), what provides each context found by its members'
/// names that the call requires: each such context the callee's type declares or was inferred to require, those a
/// function value's type requires, and the context of a member the call calls (`println` is `Console`'s). A context
/// whose members a `use` or the def's signature binds is provided by that; one the ambient instance supplies, by the
/// runtime at the top level, or by inference in a def that does not write its type. A context written out as a record
/// has no name to record it by, and is left out. Before those come the parameterised contexts the call finds an
/// instance of in scope (`InstanceInScope` in `ContextInstances`), each as written where it is put in scope, over
/// variables of their own that keep its names (`Sum(a)`); one the compiler builds, derives or writes itself has no
/// provider, and is left out.
///
/// `UseContexts` holds the instance of a parameterised context each `use` loads, by the node of the value it loads:
/// `Sum(int)` for `use addInt`, where `def addInt: Sum(int) = (...)`. It is written as `InstanceInScope` writes it, so
/// that the backend knows the members the `use` loads by the same names a call finds them by.
///
/// `InferredContextTypes` holds the parameterised contexts each def that does not write its type was inferred to
/// require, top-level or local, by the def's symbol, as types over the variables of its type in `SymbolTypes`: `Show(a)` is
/// `TyApply("Show", [a])`. Resolved for the root module only, as `SymbolTypes` is.
///
/// `ContextTypes` holds the contexts each of the module's own top-level defs requires, written or inferred, and those
/// each local def requires, written or inferred, by the def's symbol, as types over the variables of its type in
/// `SymbolTypes`: those in `InferredContextTypes`, then the ones it writes or needs of the runtime (`Console`). Resolved
/// for the root module only, as `SymbolTypes` is. `LocalContexts` holds the same contexts of each local def as written,
/// or as the type checker writes those it infers: as an instance in scope in the def's value has them (`InstanceInScope`).
/// `ImportedContextTypes` holds the same for each def an import brings in, by its symbol, with the def's type they are
/// over: resolved as the module that declares it resolved them, and with variables of their own that keep the names its
/// annotation gives them. A def that requires no contexts has none.
///
/// `AmbientContexts` are the names of the imported contexts the runtime supplies, as the host's prelude's definitions are
/// its `Console`, in order: the top level of the module runs in them.
///
/// `AmbientMembers` holds the definition in `Module` that stands in for each member of an ambient context: of those in
/// `AmbientContexts`, and of those carried in with the imported functions that require them, which the module cannot
/// name (a module that imports a function requiring `Console` without importing `nanyx.cli/console`, and that sees no host's prelude). The backend passes
/// these where nothing else supplies the context.
///
/// `ImportedFiles` holds the module each of the module's imports brings in, by the import's symbol (see `ImportedFile`).
type TypedModule =
    { Module: Module
      Types: Map<string, Ty>
      TypeDefs: Map<string, TypeDefInfo>
      /// The module's items, typed. Lazy, since only tools ask for them: a module read from the checked library reads
      /// them only then (see `CheckedLibrary`).
      Items: Lazy<TypedTopLevelItem list>
      ExprTypes: Map<NodeId, Ty>
      CalleeTypes: Map<NodeId, Ty>
      SymbolTypes: Map<SymbolId, Ty>
      Symbols: Map<SymbolId, Symbol>
      AnnotatedSymbols: Set<SymbolId>
      References: Map<NodeId, SymbolId>
      ImportReferences: Map<NodeId, SymbolId>
      Scopes: Map<SymbolId, SourceSpan>
      ModuleNames: Map<string, SymbolId>
      ImportedTypes: Map<SymbolId, Ty>
      /// The defaults and `?` of the parameters of each def and context's member that has some, the module's own and those it
      /// imports, by its symbol (see `InferState.ParameterDefaults`).
      ParameterDefaults: Map<SymbolId, NamedDefaults>
      /// What each literal or direct call that leaves out fields or parameters with defaults fills in, by where it is
      /// written, each as `x = default` (see `InferState.DefaultHints`).
      DefaultHints: Map<SourceSpan, string list>
      /// The named type each record literal is expected to be, where what it is written in says, by the literal's node.
      NamedLiterals: Map<NodeId, string>
      /// What each literal or call leaves out, by where it is written: the named fields or parameters it must give, and each
      /// with a default as `x = default` (see `InferState.MissingFields`).
      MissingFields: Map<SourceSpan, string list * string list>
      ContextInstances: Map<NodeId, ContextInstance option list>
      ContextProviders: Map<NodeId, ProvidedContext list>
      UseContexts: Map<NodeId, TypeExpr>
      /// What the associated types of the contexts each call's callee requires are at the call, by the call's node and by
      /// the names the callee's signature gives them: `elem` is `int` where `countAll: [Iter(c)] c -> int` is called with a
      /// `Bag` whose `next` gives `int`s. The backend specialises the callee with them, since its type need not write them.
      AssociatedArguments: Map<NodeId, Map<string, Ty>>
      InferredContextTypes: Map<SymbolId, Ty list>
      ContextTypes: Map<SymbolId, Ty list>
      LocalContexts: Map<SymbolId, TypeExpr list>
      ImportedContextTypes: Map<SymbolId, Ty * Ty list>
      /// The contexts each def in `Module` requires where one is of a type with no variables, by the name the backend knows
      /// the def by: its own and those its imports inline (see `RequiredContexts.declared`).
      DeclaredContexts: Map<string, Ty list>
      AmbientContexts: string list
      AmbientMembers: AmbientMember list
      /// The definitions a component built from the module exports: its own marked `@component`, and those of the
      /// modules it imports, by the names they are inlined under (see `ComponentExport`).
      ComponentExports: ComponentExport list
      /// The module's defs that are parts of the program, for a root to pass to the host with the others (see
      /// `EntryRoots`).
      Parts: string list
      /// The module's tests, its own marked `@test` and those of the modules it imports, by the names they are inlined
      /// under (see `Test`).
      Tests: Test list
      ImportedFiles: Map<SymbolId, ImportedFile>
      InlinedExprTypes: Lazy<Map<NodeId, Ty>>
      InlinedCalleeTypes: Lazy<Map<NodeId, Ty>>
      InlinedTypeDefs: Lazy<Map<string, TypeDefInfo>>
      /// A script's values that need a context, which run in its entry point (see `InferState.ScriptEntryValues`).
      ScriptEntryValues: Set<Identifier>
      /// The units of measure the module can write, by name: its own and those its imports bring in (see `Units`).
      Units: Map<string, UnitInfo>
      /// The names the module's own nodes declare, as the parser recorded them, each where it is written: a record's
      /// fields and a context's members among them, which have no nodes of their own (see `DeclaredNames`).
      Declared: DeclaredNames
      /// The doc comments of what the module can name (see `DocTable`), found the first time they are asked for.
      Docs: Lazy<DocTable>
      /// The names each def of the module whose value is a lambda gives its parameters, by the def's symbol, found the first
      /// time they are asked for (see `ParameterNames`). A compile's root module has those of every module the compile
      /// checked too.
      ParameterNames: Lazy<Map<SymbolId, Identifier list>>
      /// The name each definition of `Module` is written by where its name differs, by the name the backend knows it by:
      /// `perimeter` for an import's `shapes.perimeter`, `helper` for a private `shapes.helper`, `twice` for a block's
      /// `lib.outer.twice`, `ignore` for a module's own `main.ignore` (see `ModuleLinking.nameAsWritten`). A stack names a
      /// function so (see `Nanyx.Runtime.SpanTable`).
      WrittenNames: Map<string, string>
      /// What gives the module's own definitions their names where it is the root of a program (see `RootNames`). None
      /// where they have them already, or the module is no program's root.
      Root: RootNames option
      /// The modules the program was gathered from, each after those it imports, where the module is a program's root:
      /// not the root itself, whose definitions are those of `Module` that are none of theirs.
      Sources: ProgramSource list }
