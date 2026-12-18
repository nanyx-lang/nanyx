/// Whether an expression is pure: it can do nothing but give its value, because neither its type nor any call in it
/// requires a context. A call requires one when something provides a context to it, when it finds an instance of one,
/// or when the function it calls requires one, as the callee's type at the call or the def's own contexts say. A
/// context variable counts, since it may stand for any context. Linters ask it (`isPure`, see `LintAnswers`).
module internal NyxCompiler.ExpressionPurity

open Parser.Program

let private hasContexts (ty: Ty) =
    match Unifier.unalias ty with
    | TyFunc(_, _, contexts)
    | TyContexts contexts -> not contexts.IsEmpty
    | _ -> false

let rec private typeRequiresContext (ty: Ty) =
    hasContexts ty || Ty.children (Unifier.unalias ty) |> List.exists typeRequiresContext

let private callRequiresContext (model: SemanticModel) (id: NodeId) =
    let nonEmpty (found: Map<NodeId, 'a list>) = found |> Map.tryFind id |> Option.exists (List.isEmpty >> not)
    let ofDef =
        match model.References |> Map.tryFind id with
        | Some symbol ->
            match model.ContextTypes |> Map.tryFind symbol, model.ImportedContextTypes |> Map.tryFind symbol with
            | Some contexts, _
            | None, Some (_, contexts) -> not contexts.IsEmpty
            | None, None -> false
        | None -> false
    nonEmpty model.ContextProviders
    || nonEmpty model.ContextInstances
    || model.CalleeTypes |> Map.tryFind id |> Option.exists hasContexts
    || ofDef

/// Whether `expr`, an expression of `model`, is pure.
let isPure (model: SemanticModel) (expr: Expression) =
    SyntaxTree.expressionsWithin expr
    |> List.forall (fun within ->
        let nodes = within.Id :: (model.Lowered |> Map.tryFind within.Id |> Option.defaultValue [])
        let typeIsPure = model.Types |> Map.tryFind within.Id |> Option.forall (typeRequiresContext >> not)
        match within.Kind with
        | ContextMemberCall _ -> false
        | _ -> typeIsPure && not (nodes |> List.exists (callRequiresContext model)))
