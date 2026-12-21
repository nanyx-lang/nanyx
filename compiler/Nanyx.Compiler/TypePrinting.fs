namespace NyxCompiler

open Parser.Program

/// Types written as text: `tyToString` writes a type as a def's annotation would, and `Unifier`'s display functions
/// build on `printTy` to name the variables the compiler made up for a reader.
module TypePrinting =
    /// The number of the first rest variable `unify` makes up, far past where inference numbers its own.
    let internal firstMadeUpRest = 1_000_000_000

    /// Whether `var` is a rest variable `unify` made up when widening a union, or to keep room for more contexts in a
    /// context variable (see `FunctionContexts`). Its number depends on the constraints it was given, so a later
    /// `unify` of more constraints may give the same rest another, and a constraint naming it may name nothing then.
    let isMadeUpRest (var: TyVar) = var.Id >= firstMadeUpRest

    /// The contexts of a function type that are written: not a made-up variable, which only keeps room for more
    /// contexts (see `FunctionContexts.fit`).
    let writtenContexts (contexts: Ty list) =
        contexts |> List.filter (function TyVar v -> not (isMadeUpRest v) | _ -> true)

    let private tryTupleLikeRecord (fields: Map<string, Ty>) : Ty list option * (string * Ty) list =
        let tupleFields, namedFields =
            fields
            |> Map.toList
            |> List.fold (fun (tupleAcc, namedAcc) (name, ty) ->
                match System.Int32.TryParse(name) with
                | true, index when index >= 0 ->
                    ((index, ty) :: tupleAcc, namedAcc)
                | _ -> (tupleAcc, (name, ty) :: namedAcc)) ([], [])
        let orderedTuple = tupleFields |> List.sortBy fst
        let expectedIndices = [0 .. orderedTuple.Length - 1]
        let hasAllIndices =
            orderedTuple
            |> List.map fst
            |> fun indices -> indices = expectedIndices
        if hasAllIndices && orderedTuple.Length > 0 then
            let tupleItems = orderedTuple |> List.map snd
            Some tupleItems, namedFields
        else
            None, namedFields

    /// `index` in subscript digits: `12` is `₁₂`.
    let internal subscript (index: int) =
        string index |> String.map (fun digit -> char (int '₀' + int digit - int '0'))

    /// The scoped contexts the function types of `ty` require, in the order they are printed, each as often.
    let rec private scopedContextsInPrintOrder (ty: Ty) : (string * Ty) list =
        let all = List.collect scopedContextsInPrintOrder
        match ty with
        | TyFunc(arg, ret, contexts) ->
            (writtenContexts contexts |> List.choose (function FunctionContexts.ScopedContext(name, scope) -> Some (name, scope) | _ -> None))
            @ scopedContextsInPrintOrder arg
            @ scopedContextsInPrintOrder ret
        | TyContexts contexts -> writtenContexts contexts |> List.choose (function FunctionContexts.ScopedContext(name, scope) -> Some (name, scope) | _ -> None)
        | TyRecord(fields, _)
        | TyOpenRecord(fields, _) -> all (List.ofSeq fields.Values)
        | TyTag(_, Some payload) -> scopedContextsInPrintOrder payload
        | TyNominal(_, args, _, _)
        | TyAlias(_, args, _)
        | TyApply(_, args)
        | TyUnion args
        | TySelf args
        | TyMember(_, args) -> all args
        | TyRecursive(body, _) -> scopedContextsInPrintOrder body
        | TyGroup(selected, members) -> scopedContextsInPrintOrder members.[selected].Body
        | _ -> []

    /// A union alias in scope, by the name it is known by there, and the tags it stands for: a union that holds all of
    /// them is written with its name (see `unionAliasesIn`).
    type internal UnionAlias = { Name: string; Tags: Ty list }

    /// The marks a type is written with: `Spread` spreads an open record's or union's rest, and `Times` joins the parts
    /// of a product of dimensions.
    type internal Marks =
        { Spread: string
          Times: string }

        /// As source writes them: `(name: a, ...)`, `Mass(float) * Time(float)`.
        static member Source = { Spread = "..."; Times = Dimension.sourceTimes }

        /// For a reader: `(name: α, …)`, `Mass(float) × Time(float)`.
        static member Reader = { Spread = "…"; Times = Dimension.shownTimes }

    /// How `printTy` writes a type: with `Marks`, each scoped context of a
    /// name `ty` requires at more than one scope is numbered by its scope's place in `Scopes`, `Associated` gives
    /// the names of the associated types of a context, its last arguments (see `AssociatedTypes`), and
    /// `AssociatedContexts` which of them are associated contexts, written as a list of contexts, and a union is
    /// written with the names of the `Unions` whose tags it holds (see `withUnionAliases`).
    type internal Printing =
        { Marks: Marks
          Scopes: Map<string, Ty list>
          Associated: string -> string list
          AssociatedContexts: string -> string list
          Unions: UnionAlias list
          /// How many arguments a type of a name writes, where it has more it doesn't write (see
          /// `TypeDefInfo.WrittenParameters`), and the variables a context of the type printed names: an argument it
          /// doesn't write is printed only where it is one of those, as in `[ToString(a)] W(a) -> string` (#3984).
          Written: string -> int option
          ContextVars: Set<string> }

    /// How many arguments a type of each name of `typeDefs` writes, where it has parameters it doesn't write (see
    /// `TypeDefInfo.WrittenParameters`), by the name it is known by there and by its own.
    let writtenArgumentsIn (typeDefs: Map<string, TypeDefInfo>) : string -> int option =
        let counts =
            typeDefs
            |> Map.toList
            |> List.filter (fun (_, info) -> info.WrittenParameters < info.Parameters.Length)
            |> List.collect (fun (name, info) -> [ name, info.WrittenParameters; info.Name, info.WrittenParameters ])
            |> Map.ofList
        fun name -> counts.TryFind name

    /// How a variable is known when the printer is told which variables contexts name: by its id, or, once a reader's
    /// names are put in for the variables (see `Unifier.displayRenaming`), by that name.
    let private variableKey (id: int) = $"#{id}"

    /// Whether `name`, a type printed by name, is a variable's name that a reader's names put in: `a`, `b1`, `α`.
    let private isVariableName (name: string) =
        name.Length > 0
        && (System.Char.IsLower name[0] || (name[0] >= 'α' && name[0] <= 'ω'))
        && name |> Seq.skip 1 |> Seq.forall System.Char.IsDigit

    /// The key `ContextVars` knows `ty` by, if it is a variable, or a variable's name a reader's names put in.
    let private variableKeyOf (ty: Ty) =
        match ty with
        | TyVar v -> Some (variableKey v.Id)
        | TyPrimitive name when isVariableName name -> Some name
        | _ -> None

    /// The variables the contexts of the function types in `ty` name.
    let private contextVariables (ty: Ty) : Set<string> =
        let found = System.Collections.Generic.HashSet<string>()
        let rec vars (ty: Ty) =
            match variableKeyOf ty with
            | Some key -> found.Add key |> ignore
            | None -> Ty.fold (fun () child -> vars child) () ty
        let rec visit (ty: Ty) =
            match ty with
            | TyFunc(input, output, contexts) ->
                contexts |> List.iter vars
                visit input
                visit output
            | _ -> Ty.fold (fun () child -> visit child) () ty
        visit ty
        Set.ofSeq found

    /// `args`, the arguments of a type named `name`, as `p` prints them: without those the type doesn't write, but where
    /// one is a variable a context names.
    let private printedArguments (p: Printing) (name: string) (args: Ty list) : Ty list =
        match p.Written name with
        | Some written when written < args.Length ->
            let hidden = List.skip written args
            if hidden |> List.exists (variableKeyOf >> Option.exists p.ContextVars.Contains) then args
            else List.truncate written args
        | _ -> args

    /// The names of the associated types of each context of `typeDefs`, by the name it is known by there: none for
    /// any other name.
    let associatedIn (typeDefs: Map<string, TypeDefInfo>) (context: string) : string list =
        match typeDefs.TryFind context with
        | Some info when info.IsContext -> info.AssociatedTypes
        | _ -> []

    /// The names of the associated contexts of each context of `typeDefs` (see `TypeDefInfo.AssociatedContexts`), by
    /// the name it is known by there: none for any other name.
    let associatedContextsIn (typeDefs: Map<string, TypeDefInfo>) (context: string) : string list =
        match typeDefs.TryFind context with
        | Some info when info.IsContext -> info.AssociatedContexts
        | _ -> []

    /// The union aliases of `typeDefs` a union is written with, in the order `withUnionAliases` tries them: the one of
    /// the most tags first, then, of as many, by the name each is written by, one with the fewest dots first (one of the
    /// module's own top level, or one it imports by name, before one of a module block or one imported under a module's
    /// alias), then the shortest, then the first by name. An alias a module imports under a module's alias is written
    /// through it, `lib.Answer`, as hover writes a type of it (see `Signatures.writable`). An alias is one of a union of
    /// two or more tags, with no parameters: an alias of one tag would rename that tag wherever it is written.
    let internal unionAliasesIn (typeDefs: Map<string, TypeDefInfo>) : UnionAlias list =
        let dots (name: string) = name |> Seq.filter ((=) '.') |> Seq.length
        typeDefs
        |> Map.toList
        |> List.choose (fun (name, info) ->
            match info.Underlying with
            | TyUnion tags when
                not info.IsNominal
                && not info.IsContext
                && info.Parameters.IsEmpty
                && tags.Length >= 2
                && tags |> List.forall (function TyTag _ -> true | _ -> false)
                ->
                Some (TypeDefInfo.nominalId info, { Name = name; Tags = tags })
            | _ -> None)
        |> List.groupBy fst
        |> List.map (fun ((id: NominalId), named) ->
            let names = named |> List.map snd
            // The compiler knows an alias by its own name, which a module that imports it under an alias doesn't write.
            match names |> List.filter (fun alias -> alias.Name <> id.Name) with
            | [] -> names.Head
            | imported -> imported |> List.minBy (fun alias -> dots alias.Name, alias.Name.Length, alias.Name))
        |> List.sortBy (fun alias -> -alias.Tags.Length, dots alias.Name, alias.Name.Length, alias.Name)

    /// The members of a union, with the tags of each of `aliases` that it holds all of, with the same payloads, written
    /// as the alias, where the first of them is: `#some(string) | FsError`. A union with only some of an alias's tags
    /// is written out. The aliases are tried in order, so of two that hold the same tag, the earlier is written.
    let internal withUnionAliases (aliases: UnionAlias list) (members: Ty list) : Ty list =
        aliases
        |> List.fold (fun (members: Ty list) alias ->
            let isAliasTag ty = List.contains ty alias.Tags
            if alias.Tags |> List.forall (fun tag -> List.contains tag members) then
                let first = List.findIndex isAliasTag members
                members
                |> List.indexed
                |> List.choose (fun (index, item) ->
                    if index = first then Some (TyAlias(alias.Name, [], TyUnion alias.Tags))
                    elif isAliasTag item then None
                    else Some item)
            else members) members

    /// `Printing` for `ty`: the scopes of each scoped context it requires at more than one, in order of first appearance.
    let internal printingFor (marks: Marks) (associated: string -> string list) (associatedContexts: string -> string list) (unions: UnionAlias list) (written: string -> int option) (ty: Ty) : Printing =
        let scopes =
            scopedContextsInPrintOrder ty
            |> List.groupBy fst
            |> List.map (fun (name, found) -> name, found |> List.map snd |> List.distinct)
            |> List.filter (fun (_, scopes) -> scopes.Length > 1)
            |> Map.ofList
        { Marks = marks
          Scopes = scopes
          Associated = associated
          AssociatedContexts = associatedContexts
          Unions = unions
          Written = written
          ContextVars = contextVariables ty }

    /// The variables the contexts among `tys`, types written together, name: a def's contexts are written apart from its
    /// type, `[ToString(a)] W(a) -> string`. `isContext` says which names are contexts.
    let internal namedByContexts (isContext: string -> bool) (tys: Ty list) : Set<string> =
        let rec vars (ty: Ty) : string list =
            match variableKeyOf ty with
            | Some key -> [ key ]
            | None -> Ty.children ty |> List.collect vars
        tys
        |> List.collect (fun ty ->
            match ty with
            | TyApply(name, args)
            | TyAlias(name, args, _) when isContext name -> args |> List.collect vars
            | _ -> [])
        |> Set.ofList

    /// `context` as `p` writes it among a function type's contexts: a scoped one numbered when `p` numbers its name, as
    /// `Memory₁`, and without its scope.
    let private contextAsPrinted (p: Printing) (context: Ty) : Ty =
        match context with
        | FunctionContexts.ScopedContext(name, scope) when p.Scopes.ContainsKey name ->
            TyApply($"{name}{subscript (List.findIndex ((=) scope) p.Scopes.[name] + 1)}", [])
        | _ -> FunctionContexts.withoutScope context

    /// Whether `printTy` writes `ty` with contexts in front: a type generic in contexts that carries some, or the contexts
    /// it carries on their own.
    let rec private writtenWithContexts (ty: Ty) =
        match ty with
        | FunctionContexts.CarryingNominal(_, _, contexts) -> not (writtenContexts contexts).IsEmpty
        | TyContexts _ -> true
        | TyRecursive(body, _) -> writtenWithContexts body
        | TyGroup(selected, members) -> writtenWithContexts members.[selected].Body
        | _ -> false

    /// `ty` with the fewest brackets the grammar allows. `,` binds tighter than `->`, which groups to the right,
    /// and `|` binds tighter than both, so a function needs brackets only where it is an item of a comma list
    /// (`(int, (a -> b))`), the input of another function (`(a -> b) -> c`) or a member of a union; a union never
    /// does. At the top, `signature` writes a function's parameters bare, as a def's annotation would:
    /// `int, (a -> b) -> a`. An open record's rest is spread with `p.Marks.Spread`: `...` as in source, or `…` for a reader.
    /// The name a built-in type whose name the compiler works with differs from is written and printed by: `Map` for
    /// the `map` of `Maps.typeName`, and `Set` for `Sets.typeName`'s `set` (#3920). Any other name is as it is.
    let private writtenName (name: string) =
        match name with
        | "map" -> "Map"
        | "set" -> "Set"
        | _ -> name

    let rec internal printTy (p: Printing) (signature: bool) (ty: Ty) : string =
        // A function, bracketed; in brackets its parameters are not bare.
        let grouped ty =
            match ty with
            | TyFunc _ -> $"({printTy p false ty})"
            // A type generic in contexts written with them reads as a function type's would.
            | _ when writtenWithContexts ty -> $"({printTy p false ty})"
            | _ -> printTy p false ty
        // The items of a tuple, each bracketed where a comma list needs it.
        let items tys = tys |> List.map grouped |> String.concat ", "
        let bareTuple ty =
            match ty with
            | TyRecord(fields, _) ->
                match tryTupleLikeRecord fields with
                | Some tupleItems, [] -> Some (items tupleItems)
                | _ -> None
            | _ -> None
        // The only argument of an application or alias. A record of named fields is written in the application's
        // own brackets, as a tag's payload is: `list(name: string, ...)`. A tuple is not, as its items would read as
        // more arguments.
        let soleArgument ty =
            match ty with
            | TyRecord(fields, _)
            | TyOpenRecord(fields, _) when not fields.IsEmpty && (fst (tryTupleLikeRecord fields)).IsNone ->
                let written = printTy p false ty
                written.Substring(1, written.Length - 2)
            | _ -> printTy p false ty
        match ty with
        // The unit type is written `()`; `unit` is only its internal name.
        | TyPrimitive "unit" -> "()"
        // What failed to check could be anything. It is written as the hole `???` is, the placeholder for code not
        // written yet: a type still to be filled in.
        | TyPrimitive "?error" -> "???"
        | TyPrimitive name -> name
        // A type variable is written bare, as in an annotation: `(t, a) -> t`.
        | TyVar v ->
            match v.Name with
            // A context variable the compiler inferred has a name no one can write (see `TyVar.inferredContextName`).
            | Some name when TyVar.isInferredContextName name -> TyVar.inferredContextFallback name
            | Some name -> name
            | None -> $"t{v.Id}"
        // A type in a scoped context's scope is written without the scope, as `mut T` is: `Cursor`, `MRef(int)`.
        // A type generic in contexts is written with them in front, as a function type is: `[FileSystem] Stream(string)`.
        | TyNominal(nominal, args, _, _) ->
            // The prelude's `Sequence` is shown by its alias, as the built-in types are (see `Seqs`).
            let name = if nominal = Seqs.nominal then Seqs.alias else nominal.Name
            let named =
                match args |> List.filter (function FunctionContexts.ScopedContext _ | FunctionContexts.Carried _ -> false | _ -> true) |> printedArguments p nominal.Name with
                | [] -> name
                | [ arg ] -> $"{name}({soleArgument arg})"
                | args -> $"{name}({items args})"
            match ty with
            | FunctionContexts.CarryingNominal(_, _, contexts) ->
                match writtenContexts contexts |> List.map (contextAsPrinted p) |> List.distinct with
                | [] -> named
                | written -> $"""[{written |> List.map (printTy p false) |> String.concat ", "}] {named}"""
            | _ -> named
        // A context's associated types are written by name, `Iter(c, elem = string)`, and left out where the argument
        // is a variable of that name, as a signature may write them: `Iter(c)`. A reader's type names it so only where
        // the type uses it nowhere else (see `Unifier.associatedRenaming`). A context a signature writes is an alias of
        // its members' record, and one inference finds an application.
        | TyAlias(name, args, _)
        | TyApply(name, args) when (let associated = p.Associated name in not associated.IsEmpty && associated.Length <= args.Length) ->
            let associated = p.Associated name
            let own, ofAssociated = List.splitAt (args.Length - associated.Length) args
            let named =
                List.zip associated ofAssociated
                |> List.choose (fun (associatedName, arg) ->
                    match arg with
                    | TyVar v when v.Name = Some associatedName -> None
                    // An associated context is a list of contexts, as a signature fixes it: `effect = [Console]`.
                    | _ when List.contains associatedName (p.AssociatedContexts name) ->
                        Some $"{associatedName} = {printTy p false (TyContexts (FunctionContexts.flatten [ arg ]))}"
                    | _ -> Some $"{associatedName} = {grouped arg}")
            match own, named with
            | [], [] -> name
            | [ arg ], [] -> $"{name}({soleArgument arg})"
            | _ -> $"""{name}({String.concat ", " (List.map grouped own @ named)})"""
        // An alias is written by name, as the user wrote it: `Customer`, `Validator(int)`.
        // A context renamed where another of its name takes its place is written qualified by its module,
        // `nanyx/clock.Clock` (see `ShadowedContextNames`).
        | TyAlias(name, args, underlying) when ShadowedContextNames.isRenamed name ->
            printTy p signature (TyAlias(ShadowedContextNames.written name, args, underlying))
        | TyAlias(name, args, _) ->
            match printedArguments p name args with
            | [] -> name
            | [ arg ] -> $"{name}({soleArgument arg})"
            | args -> $"{name}({items args})"
        | TyFunc(arg, ret, contexts) ->
            let argText =
                match bareTuple arg with
                | Some bare when signature -> bare
                | _ -> grouped arg
            // A result that requires contexts is bracketed, so that its contexts read as its own.
            let retText =
                match ret with
                | TyFunc(_, _, contexts) when not (writtenContexts contexts).IsEmpty -> $"({printTy p false ret})"
                | _ -> printTy p false ret
            match writtenContexts contexts |> List.map (contextAsPrinted p) |> List.distinct with
            | [] -> $"{argText} -> {retText}"
            | written ->
                $"""[{written |> List.map (printTy p false) |> String.concat ", "}] {argText} -> {retText}"""
        | TyRecord(fields, order) ->
            // Named fields in the order they are written, any the order doesn't name after them by name.
            let inOrder (named: (string * Ty) list) =
                let rank name = List.tryFindIndex ((=) name) order.Names |> Option.defaultValue order.Names.Length
                named |> List.sortBy (fun (name, _) -> rank name, name)
            match tryTupleLikeRecord fields with
            | Some tupleItems, namedFields ->
                // In a tuple's own brackets, contexts in front of the first item are its own (#1728).
                let tupleText =
                    match tupleItems with
                    | (TyNominal _ as first) :: rest when namedFields.IsEmpty && not rest.IsEmpty ->
                        String.concat ", " (printTy p false first :: List.map grouped rest)
                    | _ -> items tupleItems
                let namedText =
                    namedFields
                    |> inOrder
                    |> List.map (fun (name, fieldTy) -> $"{name}: {grouped fieldTy}")
                    |> String.concat ", "
                if namedText = "" then
                    $"({tupleText})"
                elif tupleText = "" then
                    $"({namedText})"
                else
                    $"({tupleText}, {namedText})"
            | None, _ ->
                fields
                |> Map.toList
                |> inOrder
                |> List.map (fun (name, fieldTy) -> $"{name}: {grouped fieldTy}")
                |> String.concat ", "
                |> fun inner -> $"({inner})"
        // An open record's other fields are written as a spread of its row: `(name: string, ...ω)`. A row named
        // nothing (see `displayRenaming`) is written as a bare spread: `(name: string, ...)`.
        | TyOpenRecord(fields, row) ->
            let rowText = $"{p.Marks.Spread}{printTy p false (TyVar row)}"
            match printTy p false (TyRecord(fields, FieldOrder.none)) with
            | "()" -> $"({rowText})"
            | closed -> $"{closed.Substring(0, closed.Length - 1)}, {rowText})"
        // Tags are written with their `#`, as in source: `#some(int) | #notFound`. A record payload's fields are
        // in the tag's own brackets: `#pair(int, string)`, `#authenticated(username: string)`.
        // The tag a custom pattern's `_` stands for is written as the pattern declares it, `_` (#3064).
        | TyTag(name, None) when name = PatternSyntax.noMatchTag -> "_"
        | TyTag(name, payloadOpt) ->
            match payloadOpt with
            | Some (TyRecord(fields, _) as payload) when not fields.IsEmpty ->
                let written = printTy p false payload
                $"#{name}{written}"
            // `#some()` is written `ok`, as in source, and any other tag's unit payload as no payload in the brackets.
            | Some (TyPrimitive "unit") when name = OkSyntax.tag -> OkSyntax.keyword
            | Some (TyPrimitive "unit") -> $"#{name}()"
            | Some payload -> $"#{name}({bareTuple payload |> Option.defaultWith (fun () -> printTy p false payload)})"
            | None -> $"#{name}"
        // A type the checker never learns, a field's in a type's description, is written by its name, without the
        // number that makes it its own: `b` for `b#12` (see `TypeDescriptions.skolem`).
        | TyApply(name, []) when name.Contains '#' -> name.Substring(0, name.IndexOf '#')
        | TyApply(name, args) when ShadowedContextNames.isRenamed name ->
            printTy p signature (TyApply(ShadowedContextNames.written name, args))
        // A context with no arguments is written by its name: `Console`, and `Memory` without its scope.
        | FunctionContexts.PlainContext name -> name
        // A cell's type is written as it is in an annotation, without its scope: `mut int`.
        | FunctionContexts.CellType(held, _) -> $"mut {grouped held}"
        | TyApply(name, [ arg ]) -> $"{writtenName name}({soleArgument arg})"
        | TyApply(name, args) -> $"{writtenName name}({items args})"
        // A union of no tags has no values: the bottom type.
        | TyUnion [] -> "undefined"
        // A rest named nothing (see `displayRenaming`) is written as a bare spread: `#some(int) | ...`. The tags of a
        // union alias in scope are written as its name (see `withUnionAliases`).
        | TyUnion members ->
            // A pattern's `_` goes last, as its declaration writes it: `#Num(float) | _`.
            let isNoMatch = function TyTag(name, None) -> name = PatternSyntax.noMatchTag | _ -> false
            let members = (members |> List.filter (isNoMatch >> not)) @ (members |> List.filter isNoMatch)
            withUnionAliases p.Unions members
            |> List.map (function TyPrimitive "" -> p.Marks.Spread | item -> grouped item)
            |> String.concat " | "
        // Only inside what a recursive alias stands for, which is written by the alias's name.
        | TyRecursive(body, _) -> printTy p signature body
        | TySelf [] -> "self"
        | TySelf args -> $"self({items args})"
        | TyGroup(selected, members) -> printTy p signature members.[selected].Body
        | TyMember(index, []) -> $"member{index}"
        | TyMember(index, args) -> $"member{index}({items args})"
        | TyParam index -> $"${index}"
        // Only where a scoped context's scope is printed on its own, which a reader never sees.
        | TyScope scope -> $"scope({soleArgument scope})"
        // Only where the contexts a type carries are printed on their own, which a reader never sees: they are written
        // in front of the type.
        | TyContexts contexts -> $"""[{writtenContexts contexts |> List.map (contextAsPrinted p >> printTy p false) |> String.concat ", "}]"""
        // A measured value is written as its dimension applied to its storage, `Time(int)`, and one of a derived dimension
        // as each part so, `Length(float) / Time(float)`, as an annotation writes it, but with a product joined by
        // `p.Marks.Times`: `Mass(float) × Time(float)` for a reader.
        | TyMeasure(dimension, storage) when Dimension.isDerived dimension ->
            let stored = printTy p false storage
            Dimension.writtenWith (fun id -> $"{id.Name}({stored})") p.Marks.Times " / " dimension
        | TyMeasure(dimension, storage) -> $"{Dimension.text dimension}({printTy p false storage})"

    /// `ty` as it would be written in a def's annotation: see `printTy`.
    let tyToString (ty: Ty) : string = printTy (printingFor Marks.Source (fun _ -> []) (fun _ -> []) [] (fun _ -> None) ty) true ty

    /// `ty` as `printTy` writes it, with `marks`, the associated types of the contexts of `typeDefs`
    /// written by name, a union that holds all the tags of a union alias of `typeDefs` written with its name, and a type's
    /// argument it doesn't write written only where a context names it, in `ty` or among `contextVars`, as one written
    /// beside it does (see `printedArguments`).
    let internal printWithTypeDefs (typeDefs: Map<string, TypeDefInfo>) (marks: Marks) (contextVars: Set<string>) (ty: Ty) : string =
        let printing = printingFor marks (associatedIn typeDefs) (associatedContextsIn typeDefs) (unionAliasesIn typeDefs) (writtenArgumentsIn typeDefs) ty
        printTy { printing with ContextVars = Set.union printing.ContextVars contextVars } true ty

    /// The variables the contexts of `typeDefs` among `tys`, types written together, name (see `namedByContexts`).
    let internal namedByContextsIn (typeDefs: Map<string, TypeDefInfo>) (tys: Ty list) : Set<string> =
        namedByContexts (fun name -> typeDefs |> Map.tryFind name |> Option.exists _.IsContext) tys

    /// The type variables of `ty` in the order `tyToString` prints them, each as many times as it is printed. A
    /// nominal's or alias's underlying type is not printed, so its variables are not included (its arguments' are).
    let internal varOccurrences (ty: Ty) : TyVar list =
        let rec collect ty =
            match ty with
            | TyVar v -> [ v ]
            | TyPrimitive _
            | TyParam _ -> []
            | TyNominal(_, args, _, _)
            | TyAlias(_, args, _)
            | TyRecursive(_, args)
            | TySelf args
            | TyMember(_, args) -> args |> List.collect collect
            | TyGroup _ -> []
            | TyFunc(arg, ret, contexts) ->
                (writtenContexts contexts |> List.map FunctionContexts.withoutScope |> List.collect collect) @ collect arg @ collect ret
            | TyContexts contexts -> writtenContexts contexts |> List.map FunctionContexts.withoutScope |> List.collect collect
            | TyMeasure(_, storage) -> collect storage
            | TyRecord(fields, _) ->
                match tryTupleLikeRecord fields with
                | Some tupleItems, namedFields ->
                    (tupleItems |> List.collect collect) @ (namedFields |> List.sortBy fst |> List.collect (snd >> collect))
                | None, _ -> fields |> Map.toList |> List.collect (snd >> collect)
            | TyOpenRecord(fields, row) -> collect (TyRecord(fields, FieldOrder.none)) @ [ row ]
            | TyTag(_, payload) -> payload |> Option.map collect |> Option.defaultValue []
            | FunctionContexts.ScopedContext _ -> []
            | FunctionContexts.CellType(held, _) -> collect held
            | TyApply(_, args) -> args |> List.collect collect
            | TyUnion items -> items |> List.collect collect
            | TyScope scope -> collect scope
        collect ty

    /// The type variables of `ty` in the order `tyToString` prints them, each once.
    let internal varsInPrintOrder (ty: Ty) : TyVar list =
        varOccurrences ty |> List.distinctBy (fun v -> v.Id)

    /// Of an instance's associated arguments, by name, the variables named after their associated type that `renamed`
    /// doesn't name, as `cursor` is in `Iterable(α, elem = β)`: a type leaves them out, so they are not names the reader
    /// sees.
    let internal associatedLeftOut (associated: (string * Ty) list) (renamed: int -> bool) : Set<int> =
        associated
        |> List.choose (function
            | name, TyVar v when v.Name = Some name && not (renamed v.Id) -> Some v.Id
            | _ -> None)
        |> Set.ofList
