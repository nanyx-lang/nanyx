namespace NyxCompiler

open Parser.Program
open NyxCompiler.InferState

/// String interpolation through the well-known context `ToString` (see "Printing values" in the docs' work in
/// progress). Desugaring makes each hole `"{x}"` a call `__interpolate(x)` to the prelude function of that name, which
/// requires `[ToString(a)]` at its argument's type. So a hole finds its instance as any call does: one loaded with
/// `use`, the one the enclosing function's type declares, or one synthesized from an attached `toString`. A function
/// that does not write its type and interpolates one of its own type variables requires `ToString` of it.
///
/// The built-in types have the compiler's own instance (`InstanceBuiltIn`), which the backend writes itself: int,
/// the sized numbers, float, bool, string, and tags without a payload. The prelude's `int.toString` and the others
/// are written with a hole, which is how they avoid calling themselves. A function that requires `ToString` of a tag
/// is passed the prelude's `__toString` (`builtInFunction`), which writes it the same way. A tag with a payload, a
/// tuple, a record, a list, a map and a set have one the compiler derives from their parts (see `StructuralInstances`).
module InterpolationHoles =
    /// The context a hole requires of its value's type.
    let context = "ToString"

    /// The member of `context`.
    let memberName = "toString"

    /// The prelude function each hole calls.
    let holeFunction = "__interpolate"

    /// The prelude function the derived `toString` of a list calls, with the list and what writes an element.
    let listFunction = "__listToString"

    /// The prelude function the derived `toString` of a map calls, with the map and what writes a key and a value.
    let mapFunction = "__mapToString"

    /// The prelude function the derived `toString` of a set calls, with the set and what writes an element.
    let setFunction = "__setToString"

    /// The prelude function the derived `toString` of an array calls, with the array and what writes an element.
    let arrayFunction = "__arrayToString"

    /// The prelude functions the derived `toString` of a measured value stored as an `int` or as a `float` calls, with
    /// its number of default storage units, its units' names and scales, largest first, and what is written around a
    /// number of default storage units.
    let measuredIntFunction = "__measuredIntToString"
    let measuredFloatFunction = "__measuredFloatToString"

    /// The prelude function the derived `toString` of a value of a derived dimension stored as an `int` calls, with its
    /// number of its parts' default storage units, the name of its parts' default display units, how many of the one
    /// the other is, as a numerator and a denominator, and what is written around a number of default storage units.
    let measuredRatioFunction = "__measuredRatioToString"

    /// Whether a call to `calleeName` is a hole's.
    let isHole (calleeName: Identifier) = calleeName = holeFunction

    /// Whether `ty`, resolved as far as it can be, has the compiler's own `ToString`. A tag union open to more tags has
    /// it when the tags it names do; the backend prints the ones it holds at each type it is used at. A value that
    /// failed to check, or one made of such a value (a list of them), has it, so that the hole is not an error too.
    let hasBuiltInInstance (ty: Ty) =
        let isPlainTag (item: Ty) =
            match Unifier.unalias item with
            | TyTag(_, None)
            | TyVar _ -> true
            | _ -> false
        match Unifier.unalias ty with
        | errorPart when Unifier.holdsError errorPart -> true
        | TyPrimitive("int" | "float" | "bool" | "string") -> true
        | SizedNumberType _ -> true
        | TyTag(_, None) -> true
        | TyUnion items -> items |> List.forall isPlainTag
        | _ -> false

    /// The prelude function that writes a value with the compiler's own `ToString`, through a hole on its type
    /// variable: the member of the compiler's own instance, where one is passed to a function that requires
    /// `ToString` of a tag. The backend writes the hole at each type the function is specialised at.
    let builtInFunction = "__toString"

    /// The members of the compiler's own instance, as `InstanceSynthesized` has them.
    let builtInMembers = [ "toString", builtInFunction ]

    /// Whether `ty` is a tag, or a union of tags. Tags have no name a `toString` can be attached to.
    let private isTags (ty: Ty) =
        match Unifier.unalias ty with
        | TyTag _
        | TyUnion _ -> true
        | _ -> false

    /// Whether a call that requires `ctxName` at `argTys`, with no instance in scope, is passed the compiler's own
    /// `ToString`, whose member is `builtInFunction`: a tag without a payload, or a union of them, when `env` has the
    /// prelude. Every other type the compiler has its own for has an attached `toString` to synthesize one from.
    let passesBuiltIn (env: TypeEnv) (ctxName: Identifier) (argTys: Ty list) =
        match argTys with
        | [ ty ] -> ctxName = context && isTags ty && hasBuiltInInstance ty && (TypeEnv.tryFind builtInFunction env).IsSome
        | _ -> false

    /// `ty` as a diagnostic writes it, with the variables the compiler made up named `a`, `b`, ...
    let private display (ty: Ty) = Unifier.tyToDisplayString Ascii ty

    /// Who requires the context, as a diagnostic about a call to `calleeName` with the context's arguments `argTys`
    /// names it: the function, the hole, a string pattern's hole (see `StringPatterns`), the `for` loop that walks a
    /// value (see `Loops`), or the spread of one in a collection literal (see `CollectionLiterals`).
    let requirer (calleeName: Identifier) (argTys: Ty list) =
        match argTys with
        | [ ty ] when isHole calleeName -> $"Interpolating a value of type '{display ty}'"
        | ty :: _ when calleeName = StringPatternSyntax.hole || calleeName = StringPatternSyntax.fromString ->
            $"A string pattern's hole that reads a value of type '{display ty}'"
        | ty :: _ when calleeName = ForSyntax.toSeq || calleeName = ForSyntax.iterating -> $"A `for` loop over a value of type '{display ty}'"
        | ty :: _ when calleeName = CollectionSyntax.spreadIterable -> $"Spreading a value of type '{display ty}' into a collection literal"
        | _ -> $"'{calleeName}'"

    /// Why a value of the type `ty`, which has no `ToString`, cannot be interpolated, and what to do instead.
    let noInstance (ty: Ty) =
        let tyText = display ty
        match ty, Unifier.unalias ty with
        | (TyAlias(name, _, _) | TyNominal({ Name = name }, _, _, _)), _ ->
            $"'{tyText}' cannot be interpolated because it has no toString: attach '{name}.toString', or load an instance of `ToString({tyText})` with `use`"
        | _, TyFunc _ -> $"'{tyText}' cannot be interpolated: it is a function, and functions have no toString"
        | _ -> $"'{tyText}' cannot be interpolated because it has no toString: turn it into a string first, or print it with `dbg`"

    /// Why a call to `calleeName` that requires `ToString` at `argTys` has no instance: `held`, the value or a part of
    /// it, is a function. A hole says the value cannot be interpolated; another call, such as `println(f)`, names itself.
    let holdsFunction (calleeName: Identifier) (argTys: Ty list) (held: Ty) =
        match argTys with
        | [ ty ] when not (isHole calleeName) ->
            let heldText = display held
            let part = if Unifier.unalias ty = Unifier.unalias held then "" else " in it"
            $"'{calleeName}' requires the context 'ToString({display ty})', and '{heldText}'{part} is a function: functions have no toString"
        | _ -> noInstance held

    /// What to do about the missing `ToString` of `part`, a type variable of the function `defName` (if it is in one):
    /// add it to the function's type, or, where the type writes only contexts and has `ToString` of a variable written
    /// the same already, write the parameters' types, which that variable is not.
    /// The one type the type of the def `name`, as it writes it, names that has a storage it doesn't write (see
    /// `TypeDefInfo.WrittenParameters`), with the arguments it writes, where `part`, the type `ToString` is needed of, is a
    /// variable the def doesn't name, as such a storage is (#3984). None for any other.
    let private withHiddenStorage (state: InferState) (name: Identifier) (part: Ty) : (string * int) option =
        let hasHidden (typeName: string) (written: int) =
            TypeResolution.tryFindTypeDef typeName state
            |> Option.exists (fun info -> info.WrittenParameters = written && info.Parameters.Length > written)
        let rec occurrences (t: TypeExpr) : (string * int) list =
            match t.Kind with
            | TypeName typeName when hasHidden typeName 0 -> [ typeName, 0 ]
            | TypeApply(typeName, args) when hasHidden typeName args.Length -> (typeName, args.Length) :: (args |> List.collect occurrences)
            | _ -> TypeExpr.children t |> List.collect occurrences
        match part, state.WrittenTypes |> Map.tryFind name with
        | TyVar { Name = None }, Some written ->
            match occurrences written |> List.distinct with
            | [ only ] -> Some only
            | _ -> None
        | _ -> None

    let private toStringAdvice (state: InferState) (part: Ty) (defName: Identifier option) =
        let partText = display part
        match defName with
        | Some name when (withHiddenStorage state name part).IsSome ->
            let typeName, written = (withHiddenStorage state name part).Value
            let shown = if written = 0 then typeName else typeName + "(...)"
            let arguments = if written = 0 then partText else "..., " + partText
            $": '{partText}' is the storage of a field of '{typeName}' declared at a dimension alone, which '{shown}' doesn't write: write it in the type of '{name}', as `{typeName}({arguments})`, and add [ToString({partText})] to that type"
        | Some name when ContextFixes.writesOnContextsAlone state name context partText ->
            $": the '{partText}' in 'ToString({partText})' in the type of '{name}' is not the type of this value, because that type writes no parameters: write the type of the parameter, as in '[ToString({partText})] {partText} -> ...'"
        | Some name -> $": add [ToString({partText})] to the type of '{name}'"
        | None -> ""

    /// The error for a hole of the type `ty`, one of the type variables of the function `defName` (if it is in one),
    /// whose type does not require `ToString` of it.
    let undeclared (state: InferState) (ty: Ty) (defName: Identifier option) =
        let tyText = display ty
        $"Interpolating a value of type '{tyText}' requires the context 'ToString({tyText})', which is not available here{toStringAdvice state ty defName}"

    /// The error for a call to `calleeName` that requires `ToString` of `ty`, which holds a union open to tags the
    /// caller of `defName` (the function around the call, if it is in one) chooses.
    let openToCaller (calleeName: Identifier) (ty: Ty) (defName: Identifier option) =
        let tyText = display ty
        let caller =
            match defName with
            | Some name -> $"the caller of '{name}'"
            | None -> "the caller"
        let what =
            if isHole calleeName then $"'{tyText}' cannot be interpolated"
            else $"'{calleeName}' requires the context 'ToString({tyText})', which cannot be derived"
        $"{what}: {caller} chooses the other tags its union may hold, and a toString is derived only for a union whose tags are all known: name every tag in the type, or match on the tags it names"

    /// The error for a call to `calleeName` that requires `ToString` of the structure `ty`, whose variable `part` has
    /// no `ToString` where the call is, in the function `defName` (if it is in one).
    let undeclaredPart (state: InferState) (calleeName: Identifier) (ty: Ty) (part: Ty) (defName: Identifier option) =
        $"'{calleeName}' requires the context 'ToString({display ty})', which is written through 'ToString({display part})', and that is not available here{toStringAdvice state part defName}"

    /// `diagnostic` with the fix that adds `ToString` of `part` to the type of `defName`, if it is in a def that does
    /// not have it written already (see `toStringAdvice`).
    let addToStringFix (state: InferState) (part: Ty) (defName: Identifier option) (diagnostic: Diagnostic) =
        match defName with
        | Some name when not (ContextFixes.writesOnContextsAlone state name context (display part)) && (withHiddenStorage state name part).IsNone ->
            ContextFixes.withAddToType state name $"ToString({display part})" diagnostic
        | _ -> diagnostic

    /// The def the holes found once the whole module is inferred are pending in (see `resolveLater`). No def has it.
    let moduleEnd: Identifier = ""

    /// What becomes of the hole `call`, at `span` in `env`, that needs `ctxName` at `argTys` when no instance is in
    /// scope, the compiler has none of its own and the type has no name to build one from: the instances `found` so
    /// far for the `count` contexts the hole function requires, with this one. A type with nothing left to settle has
    /// no instance, which is an error at the hole. Otherwise the hole is found once its type is known (see
    /// `resolvePending`): a lambda's parameter, say, is typed by the call it is passed to. In a def that does not write
    /// its type, that is once the def is inferred, and the type may turn out to be one of the def's own variables, which
    /// the def then requires `ToString` of (see `ContextInference`). Anywhere else, it is once the module is inferred.
    let resolveLater
        (env: TypeEnv)
        (state: InferState)
        (call: Expression)
        (ctxName: Identifier)
        (argTys: Ty list)
        (span: SourceSpan)
        (found: ContextInstance option list)
        (count: int)
        : Result<ContextInstance option list * InferState, Diagnostic list> =
        let ty = List.head argTys
        let error message = [ Diagnostics.at DiagnosticCodes.MissingContextMembers span message |> Diagnostics.about (WrittenContexts.missingText state ctxName argTys) ]
        if (TypeEnv.freeTyVars ty).IsEmpty then Error (error (noInstance ty))
        else
            let def, annotatedDef =
                match state.ContextScope with
                | DefScope(name, true) -> name, None
                | DefScope(name, false) -> moduleEnd, Some name
                | AmbientScope
                | ScriptValueScope _
                | ValueScope _ -> moduleEnd, None
            let pending =
                { Def = def; Call = call.Id; Callee = holeFunction; Index = found.Length; Count = count
                  Context = ctxName; ArgTys = argTys; Span = span; Errors = error (undeclared state ty annotatedDef) |> List.map (addToStringFix state ty annotatedDef); ChecksOnly = false }
            Ok (found @ [ None ],
                { state with
                    PendingContextInstances = pending :: state.PendingContextInstances
                    HoleScopes = state.HoleScopes |> Map.add call.Id (env, annotatedDef) })

    /// The instance the hole `pending` finds now that its type is known to be `argTys`, when it is not one of the
    /// variables of the def it is in: as it would have found it at once, through `instanceInScope` in the environment
    /// it is written in, the compiler's own, or `synthesize` from a type's attached definitions or its parts. A hole
    /// that finds none failed to check, as it would have then, and the def around it carries on.
    ///
    /// A type variable left open is an error where it is one of the variables of the type the def around the hole
    /// writes (`defScheme` gives a def's type), which does not require `ToString` of it. Any other is a variable of a
    /// local function generic in it, `def show = { x -> "{x}" }` inside a def: local functions require no contexts, so
    /// the backend writes the value at each type the function is specialised at, as it does a built-in type's. A type
    /// with more to it than a variable, such as a function's, has no `ToString` whatever its variables turn out to be.
    let resolvePending
        (instanceInScope: TypeEnv -> Identifier -> Ty list -> (TypeExpr * ContextProvider) option)
        (synthesize: TypeEnv -> Result<ContextInstance * InferState, Diagnostic list> option)
        (defScheme: Identifier -> TypeScheme option)
        (state: InferState)
        (pending: PendingContextInstance)
        (argTys: Ty list)
        : Result<ContextInstance option * InferState, Diagnostic list> =
        let env, annotatedDef = state.HoleScopes |> Map.tryFind pending.Call |> Option.defaultValue (TypeEnv.empty, None)
        let openVars = argTys |> List.map TypeEnv.freeTyVars |> Set.unionMany
        let declaredVars = annotatedDef |> Option.bind defScheme |> Option.map _.Quantified |> Option.defaultValue Set.empty
        let found =
            match instanceInScope env pending.Context argTys with
            | Some inScope -> Ok (InstanceInScope inScope, state)
            | None when argTys |> List.forall hasBuiltInInstance -> Ok (InstanceBuiltIn, state)
            | None ->
                match synthesize env with
                | Some synthesized -> synthesized
                // The prelude's `builtInFunction` writes a value of its type variable with the compiler's own. The
                // error names an associated type the value turned out to be, which it could not when it was made.
                | None when not (Set.intersect openVars declaredVars).IsEmpty && annotatedDef <> Some builtInFunction ->
                    match argTys with
                    | [ ty ] ->
                        let ty = withAssociatedNames state ty
                        Error [ Diagnostics.at DiagnosticCodes.MissingContextMembers pending.Span (undeclared state ty annotatedDef) |> Diagnostics.about (WrittenContexts.missingText state pending.Context [ ty ]) |> addToStringFix state ty annotatedDef ]
                    | _ -> Error pending.Errors
                | None when argTys |> List.forall (Unifier.unalias >> function TyVar _ -> true | _ -> false) -> Ok (InstanceBuiltIn, state)
                | None -> Error [ Diagnostics.at DiagnosticCodes.MissingContextMembers pending.Span (noInstance (List.head argTys)) |> Diagnostics.about (WrittenContexts.missingText state pending.Context argTys) ]
        match found with
        | Ok (instance, next) -> Ok (Some instance, next)
        | Error errors -> Ok (None, { state with FailedExprs = (pending.Call, errors) :: state.FailedExprs })

