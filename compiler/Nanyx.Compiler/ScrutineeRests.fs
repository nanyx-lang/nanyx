namespace NyxCompiler

open Parser.Program
open NyxCompiler.InferState

/// The rest variables of the unions a match takes apart, and what they ask of its arms. A union whose rest can
/// still stand for tags needs a catch-all arm for them; one whose rest nothing can add a tag to has only the tags
/// written, and is checked against those.
module internal ScrutineeRests =
    let private hasRest (ty: Ty) =
        match ty with
        | TyUnion items -> items |> List.exists (function TyVar _ -> true | _ -> false)
        | _ -> false

    /// The types of a match's scrutinees as far as the constraints gathered so far determine them, for the
    /// exhaustiveness check. A scrutinee's type may still be a variable (a call's result, a local bound to one), so
    /// it is resolved, and before the arms add their constraints: a lone `#some(_)` arm would otherwise narrow the
    /// variable to that tag first and the check would pass silently (#61).
    ///
    /// A rest that nothing can add a tag to is left out, as it is from the type of a def bound to the same value
    /// (`generalizeDef`): one in no function's input, not named in an annotation, and not shared with `env`. So the
    /// room a call leaves when it widens a union, as `find(1) \bindSome(parseDigit)` does to give
    /// `#some(int) | #notFound | #invalidInt | r`, asks for no catch-all arm (#183), and so does one in a payload. A
    /// rest made up for a join (see `JoinRests`) is closed for good, with the state given back holding the constraint that
    /// closes it.
    let resolve (env: TypeEnv) (state: InferState) (scrutineeTypes: Ty list) : Ty list * InferState =
        let subst = fst (Solving.solve state.Constraints)
        let resolved = scrutineeTypes |> List.map (Unifier.apply subst >> Unifier.unalias)
        // A rest made up for a closed union given for a variable, to take the join of what else is given for it
        // (see `JoinRests`), is closed where a match reads it: the match takes apart the tags given, and the constraint
        // closing it makes a later type given with tags of its own a mismatch, in whatever order the two are solved.
        let state, resolved =
            List.zip scrutineeTypes resolved
            |> List.fold (fun (state, acc) (scrutineeTy, ty) ->
                match JoinRests.inType ty with
                | [] -> state, ty :: acc
                | joins ->
                    let closed = Unifier.apply (joins |> List.map (fun v -> v.Id, TyUnion []) |> Map.ofList) ty |> Unifier.unalias
                    addConstraint scrutineeTy closed state, closed :: acc) (state, [])
        let resolved = List.rev resolved
        // A rest may be in a tag's payload too: `#error(#notFound | #invalidInt | r)` (#679).
        if resolved |> List.forall (Unifier.outputOnlyRestVars >> List.isEmpty) then
            resolved, state
        else
            let envVars = envVarsUnder subst env
            resolved
            |> List.map (fun ty ->
                let closing =
                    Unifier.outputOnlyRestVars ty
                    |> List.filter (fun v -> v.Name.IsNone && not (envVars.Contains v.Id))
                    |> List.map (fun v -> v.Id, TyUnion [])
                    |> Map.ofList
                if closing.IsEmpty then ty else Unifier.apply closing ty |> Unifier.unalias),
            state

    /// The error for a match with no catch-all arm on a union that can still have tags it does not name, given the
    /// scrutinees' types from `resolve`, reported at `headSpan`.
    let missingCatchAll (resolved: Ty list) (arms: MatchArm list) (headSpan: SourceSpan) : Diagnostic option =
        let hasCatchAll = arms |> List.exists (fst >> List.exists PatternSpace.isCatchAll)
        if resolved |> List.exists hasRest && not hasCatchAll then
            Some (Diagnostics.at DiagnosticCodes.MissingCatchAllArm headSpan "This match is on a union with a rest, which stands for tags it doesn't name: add a catch-all arm, `_ -> ...`")
        else
            None
