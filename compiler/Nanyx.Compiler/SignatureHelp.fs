/// What an editor shows while a call's arguments are written: the signature of the def, the context's member or the
/// type's constructor called, written as hover writes it, with its parameters' defaults and `?`, the parameter the cursor
/// is in, and the named parameters the call has still to give, those it must give first. Positions are character offsets
/// into the source as the parser saw it, with line endings normalised to `\n`, as for `Hover`.
module NyxCompiler.SignatureHelp

open Parser.Program

/// What a call writes so far, read from its text: how many positional arguments come before the one the cursor is in, the
/// names of the named arguments it gives, the name of the one the cursor is in, if it is one, and whether a pipe gives
/// it its first argument.
type Written =
    { Positional: int
      Named: string list
      Current: string option
      Piped: bool }

/// A signature as an editor shows it: its text, where each of its parameters is written in it, the parameter the cursor
/// is in, and a note of the named parameters still to give.
type Signature =
    { Label: string
      Parameters: (int * int) list
      Active: int option
      Documentation: string option }

/// Where each parameter is written in `label`, which writes them in brackets from `start`, or, when it doesn't, the one
/// parameter from `start` to the ` -> ` after it: each is what lies between the commas outside any brackets inside them.
let private parameterSpans (label: string) (start: int) : (int * int) list =
    if start < label.Length && label.[start] = '(' then
        let spans = ResizeArray<int * int>()
        let mutable depth = 0
        let mutable from = start + 1
        let mutable index = start + 1
        let mutable closed = false
        while not closed && index < label.Length do
            match label.[index] with
            | '(' | '[' | '{' -> depth <- depth + 1
            | ')' when depth = 0 ->
                if index > from then spans.Add((from, index))
                closed <- true
            | ')' | ']' | '}' -> depth <- depth - 1
            | ',' when depth = 0 ->
                spans.Add((from, index))
                from <- index + 2
            | '"' ->
                // A default that is a string can hold any of these.
                index <- label.IndexOf('"', index + 1) |> max index
            | _ -> ()
            index <- index + 1
        List.ofSeq spans
    else
        match label.IndexOf(" -> ", start) with
        | -1 -> []
        | arrow -> [ start, arrow ]

/// The signature of a def or a context's member called `callee`, whose type is `ty` after `contexts`, with the defaults and
/// `?` of its parameters, `defaults`, as written for the call `written` says.
let private ofFunction (names: TypeNotation) (typed: TypedModule) (callee: string) (ty: Ty) (contexts: Ty list) (defaults: NamedDefaults option) =
    let shown, spliced =
        match defaults with
        | Some defaults -> FieldDefaults.shownWithDefaults defaults.Texts defaults.Optional None ty
        | None -> ty, id
    let written = spliced (Signatures.typeWithContexts typed.TypeDefs names shown (contexts |> FunctionContexts.flatten |> Unifier.writtenContexts))
    let label = $"{callee}: {written}"
    // The parameters start after the contexts, if it requires any.
    let start =
        let after = callee.Length + 2
        if after < label.Length && label.[after] = '[' then label.IndexOf("] ", after) + 2 else after
    let parameters =
        match Unifier.unalias ty with
        | TyFunc(TyRecord(fields, order), _, _) ->
            let positional = fields.Keys |> Seq.filter (Seq.forall System.Char.IsDigit) |> Seq.length
            let named = order.Names |> List.filter (fun name -> fields.ContainsKey name && not (Seq.forall System.Char.IsDigit name))
            let named = named @ (fields.Keys |> Seq.filter (fun name -> not (Seq.forall System.Char.IsDigit name) && not (List.contains name named)) |> Seq.sort |> List.ofSeq)
            positional, named
        | TyFunc _ -> 1, []
        | _ -> 0, []
    label, parameterSpans label start, parameters

/// The signature of the constructor of the type `info`, named `callee`, with its fields' defaults and `?`.
let private ofConstructor (names: TypeNotation) (typed: TypedModule) (callee: string) (info: TypeDefInfo) =
    match Unifier.unalias info.Underlying with
    | TyRecord(fields, order) as record ->
        let shown, spliced = FieldDefaults.shownWithDefaults info.DefaultTexts info.OptionalFields None record
        let label = $"{callee}{spliced (Unifier.tyToDisplayStringIn (Definition.typeDefsBesides info typed.TypeDefs) names shown)}"
        let positional = fields.Keys |> Seq.filter (Seq.forall System.Char.IsDigit) |> Seq.length
        let named = order.Names |> List.filter (fun name -> fields.ContainsKey name && not (Seq.forall System.Char.IsDigit name))
        let named = named @ (fields.Keys |> Seq.filter (fun name -> not (Seq.forall System.Char.IsDigit name) && not (List.contains name named)) |> Seq.sort |> List.ofSeq)
        Some (label, parameterSpans label callee.Length, (positional, named))
    | _ -> None

/// The signature of what the call at `offset` in the compiled root module calls, `callee` as its text writes it, which
/// has written `written` so far; `None` when `callee` names nothing in scope there that takes arguments. Its named
/// parameters still to give are noted after it: those with no default first, then those with one, then those marked
/// optional.
let at (names: TypeNotation) (result: CompileResult) (offset: int) (callee: string) (written: Written) : Signature option =
    match result.Typed with
    | None -> None
    | Some typed ->
        let symbol =
            Completion.namesInScope result offset
            |> List.tryFind (fun symbol -> symbol.Name = callee)
            |> Option.orElseWith (fun () ->
                typed.Symbols.Values |> Seq.tryFind (fun symbol -> symbol.Name = callee && symbol.Kind = TopLevelValue))
        let found =
            match symbol |> Option.bind (fun symbol -> Hover.declaredType typed symbol |> Option.map (fun declared -> symbol, declared)) with
            | Some (symbol, (ty, contexts)) when (match Unifier.unalias ty with TyFunc _ -> true | _ -> false) ->
                let defaults = typed.ParameterDefaults |> Map.tryFind symbol.Id
                let label, spans, parameters = ofFunction names typed callee ty contexts defaults
                Some (label, spans, parameters, defaults |> Option.map (fun d -> d.Defaults.Keys |> Set.ofSeq, d.Optional) |> Option.defaultValue (Set.empty, Set.empty))
            | _ ->
                typed.TypeDefs
                |> Map.tryFind callee
                |> Option.filter (fun info -> not info.IsContext)
                |> Option.bind (fun info ->
                    ofConstructor names typed callee info
                    |> Option.map (fun (label, spans, parameters) -> label, spans, parameters, (info.FieldDefaults.Keys |> Set.ofSeq, info.OptionalFields)))
        found
        |> Option.map (fun (label, spans, (positional, named), (defaulted, optional)) ->
            let position = written.Positional + (if written.Piped then 1 else 0)
            let given = Set.ofList written.Named
            let missing = named |> List.filter (fun name -> not (given.Contains name) && Some name <> written.Current)
            let active =
                match written.Current with
                | Some name -> named |> List.tryFindIndex ((=) name) |> Option.map ((+) positional)
                | None when position < positional -> Some position
                | None -> missing |> List.tryHead |> Option.bind (fun name -> named |> List.tryFindIndex ((=) name)) |> Option.map ((+) positional)
            // What is written of each named parameter in the label: `sep: string = ", "`.
            let writtenOf (name: string) =
                match List.tryItem (positional + List.findIndex ((=) name) named) spans with
                | Some (start, finish) -> label.Substring(start, finish - start)
                | None -> name
            let required = missing |> List.filter (fun name -> not (defaulted.Contains name) && not (optional.Contains name))
            let withDefaults = missing |> List.filter (fun name -> defaulted.Contains name && not (optional.Contains name))
            let optionals = missing |> List.filter optional.Contains
            let documentation =
                match required @ withDefaults @ optionals with
                | [] -> None
                | toGive -> Some ("Still to give: " + (toGive |> List.map (fun name -> $"`{writtenOf name}`") |> String.concat ", "))
            { Label = label; Parameters = spans; Active = active; Documentation = documentation })
