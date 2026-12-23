namespace NyxCompiler

open Parser.Program

/// What the editor's live mode needs to know of a file: whether it has an entry point, a script's or a package's
/// `@entry`, and the contexts that entry point requires, which the Live mode view shows. Live mode re-runs such a file
/// on every save, only once the user has started it (#2055).
module LiveMode =
    /// What an entry point is: a script's statements, or a def marked `@entry`, or as its host names one.
    type EntryKind =
        | Statements
        | EntryDefinition

    /// A file's entry point: what it is, and the names of the contexts it requires, in the order its type has them.
    type Entry = { Kind: EntryKind; Contexts: string list }

    /// The def `module'` passes to its host's `run`, if it passes one: what `Attributes` and `Scripts` make of an
    /// `@entry`, and of a script's statements once they are typed (see `Scripts.asDefinition`).
    let entryName (module': Module) =
        module'
        |> List.tryPick (fun item ->
            match item.Kind with
            | Expr { Kind = FunctionCall(run, _, [ { Kind = IdentifierExpr name } ]) } when run = $"{Hosts.importAlias}.{Hosts.runFunction}" -> Some name
            | _ -> None)

    /// The entry point of the module `typed` is, if it has one, with the contexts it requires, written or inferred. A
    /// module of a program made of parts (see `EntryRoots`) has those it marks: its contexts are the ones they require.
    let entryOf (typed: TypedModule) : Entry option =
        match Option.toList (entryName typed.Module) @ typed.Parts with
        | [] -> None
        | names ->
        let contextsOf (name: string) =
            // Those its type has, as a script's entry point has them once it is typed (see `Scripts.asDefinition`), and
            // those inferred for a def whose type doesn't write them.
            // The entry point may be a record of functions, as a browser app's parts are.
            let rec written (ty: Ty option) =
                match ty |> Option.map Unifier.unalias with
                | Some (TyFunc(_, _, contexts)) -> contexts
                | Some (TyRecord(fields, _)) -> fields.Values |> Seq.collect (Some >> written) |> List.ofSeq
                | _ -> []
            let written = written (typed.Types |> Map.tryFind name)
            let inferred =
                typed.Symbols
                |> Map.values
                |> Seq.tryFind (fun symbol -> symbol.Kind = TopLevelValue && symbol.Name = name)
                |> Option.bind (fun symbol -> typed.ContextTypes |> Map.tryFind symbol.Id)
                |> Option.defaultValue []
            written @ inferred
        Some
            { Kind = (if List.contains Scripts.definitionName names then Statements else EntryDefinition)
              Contexts = names |> List.collect contextsOf |> List.choose TestChecks.contextName |> List.distinct }
