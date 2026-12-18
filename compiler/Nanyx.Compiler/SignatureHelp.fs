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

/// What a call calls, or a literal of a named type makes, as signature help and completion read it: its signature as
/// written, with its defaults and `?`, where each parameter is written in it, how many of its parameters are positional,
/// its named ones in order, which of those have defaults and which are marked optional, and each one's type, with the
/// type a `?` wraps for one marked optional.
type Callee =
    { Label: string
      Spans: (int * int) list
      Positional: int
      Named: string list
      Defaulted: Set<string>
      Optional: Set<string>
      Types: Map<string, Ty> }

/// The positional parameters' count and the named ones of the record `fields`, in `order`, then by name.
let private split (fields: Map<string, Ty>) (order: FieldOrder) =
    let isPositional (name: string) = Seq.forall System.Char.IsDigit name
    let named = order.Names |> List.filter (fun name -> fields.ContainsKey name && not (isPositional name))
    let rest = fields.Keys |> Seq.filter (fun name -> not (isPositional name) && not (List.contains name named)) |> Seq.sort |> List.ofSeq
    fields.Keys |> Seq.filter isPositional |> Seq.length, named @ rest

/// The type a field marked optional with `?` is shown at: the one its `#some` holds.
let private wrapped (optional: Set<string>) (fields: Map<string, Ty>) =
    fields
    |> Map.map (fun name ty ->
        match Unifier.unalias ty with
        | TyUnion members when optional.Contains name -> members |> List.tryPick (function TyTag("some", Some payload) -> Some payload | _ -> None) |> Option.defaultValue ty
        | _ -> ty)

/// A def or a context's member called `callee`, whose type is `ty` after `contexts`, with the defaults and `?` of its
/// parameters, `defaults`.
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
    let defaulted, optional = defaults |> Option.map (fun d -> d.Defaults.Keys |> Set.ofSeq, d.Optional) |> Option.defaultValue (Set.empty, Set.empty)
    let positional, named, types =
        match Unifier.unalias ty with
        | TyFunc(TyRecord(fields, order), _, _) ->
            let positional, named = split fields order
            positional, named, wrapped optional fields
        | TyFunc _ -> 1, [], Map.empty
        | _ -> 0, [], Map.empty
    { Label = label; Spans = parameterSpans label start; Positional = positional; Named = named; Defaulted = defaulted; Optional = optional; Types = types }

/// The constructor of the type `info`, named `callee`, with its fields' defaults and `?`.
let private ofConstructor (names: TypeNotation) (typed: TypedModule) (callee: string) (info: TypeDefInfo) : Callee option =
    match Unifier.unalias info.Underlying with
    | TyRecord(fields, order) as record ->
        let shown, spliced = FieldDefaults.shownWithDefaults info.DefaultTexts info.OptionalFields None record
        let label = $"{callee}{spliced (Unifier.tyToDisplayStringIn (Definition.typeDefsBesides info typed.TypeDefs) names shown)}"
        let positional, named = split fields order
        Some
            { Label = label
              Spans = parameterSpans label callee.Length
              Positional = positional
              Named = named
              Defaulted = info.FieldDefaults.Keys |> Set.ofSeq
              Optional = info.OptionalFields
              Types = wrapped info.OptionalFields fields }
    | _ -> None

/// What `callee`, a name written at `offset` in the compiled root module before a call's arguments, calls: a name in scope
/// there, a member of a context given there (`log` in a def whose signature requires `Logger`), which hides any but a
/// local of its name, as `Completion.typedNamesInScope` says, a name an import's alias qualifies (`shapes.area`) or a def
/// attached to a type, by its whole name, or a type, whose constructor takes its fields. `None` when it names nothing
/// that takes arguments.
let internal calleeAt (names: TypeNotation) (result: CompileResult) (offset: int) (callee: string) : Callee option =
    match result.Typed with
    | None -> None
    | Some typed ->
        let isFunction (ty: Ty) = match Unifier.unalias ty with TyFunc _ -> true | _ -> false
        let inScope = Completion.namesInScope result offset |> List.tryFind (fun symbol -> symbol.Name = callee)
        let ofSymbol (symbol: Symbol) =
            match Hover.declaredType typed symbol with
            | Some (ty, contexts) when isFunction ty -> Some (ofFunction names typed callee ty contexts (typed.ParameterDefaults |> Map.tryFind symbol.Id))
            | _ -> None
        let local () = inScope |> Option.filter Completion.isLocal |> Option.bind ofSymbol
        let contextMember () =
            Completion.memberInScope result offset callee
            |> Option.filter (snd >> isFunction)
            |> Option.map (fun (_, ty) -> ofFunction names typed callee ty [] None)
        let named () =
            inScope
            |> Option.orElseWith (fun () -> typed.ModuleNames |> Map.tryFind callee |> Option.bind typed.Symbols.TryFind)
            |> Option.orElseWith (fun () ->
                typed.Symbols.Values |> Seq.tryFind (fun symbol -> symbol.Name = callee && symbol.Kind = TopLevelValue))
            |> Option.bind ofSymbol
        let constructor () =
            typed.TypeDefs |> Map.tryFind callee |> Option.filter (fun info -> not info.IsContext) |> Option.bind (ofConstructor names typed callee)
        local () |> Option.orElseWith contextMember |> Option.orElseWith named |> Option.orElseWith constructor

/// The named type a record literal whose `(` is at `offset` in the compiled root module is expected to be, as its
/// constructor (see `ofConstructor`), if what it is written in says.
let internal literalAt (names: TypeNotation) (result: CompileResult) (offset: int) : Callee option =
    match result.Syntax, result.Typed with
    | Some syntax, Some typed ->
        Hover.expressionsAt offset syntax
        |> List.tryPick (fun expr -> if expr.Span.Start = offset then typed.NamedLiterals |> Map.tryFind expr.Id else None)
        |> Option.bind (fun name -> typed.TypeDefs |> Map.tryFind name |> Option.bind (ofConstructor names typed name))
    | _ -> None

/// The signature of what the call at `offset` in the compiled root module calls, `callee` as its text writes it, which
/// has written `written` so far; `None` when `callee` names nothing in scope there that takes arguments. Its named
/// parameters still to give are noted after it: those with no default first, then those with one, then those marked
/// optional.
let at (names: TypeNotation) (result: CompileResult) (offset: int) (callee: string) (written: Written) : Signature option =
    calleeAt names result offset callee
    |> Option.map (fun found ->
        let positional, named = found.Positional, found.Named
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
            match List.tryItem (positional + List.findIndex ((=) name) named) found.Spans with
            | Some (start, finish) -> found.Label.Substring(start, finish - start)
            | None -> name
        let required = missing |> List.filter (fun name -> not (found.Defaulted.Contains name) && not (found.Optional.Contains name))
        let withDefaults = missing |> List.filter (fun name -> found.Defaulted.Contains name && not (found.Optional.Contains name))
        let optionals = missing |> List.filter found.Optional.Contains
        let documentation =
            match required @ withDefaults @ optionals with
            | [] -> None
            | toGive -> Some ("Still to give: " + (toGive |> List.map (fun name -> $"`{writtenOf name}`") |> String.concat ", "))
        { Label = found.Label; Parameters = found.Spans; Active = active; Documentation = documentation })

/// What completion offers where a named argument or field goes, first in a call's brackets, `callee`'s, or a literal's whose
/// `(` is at `opening`, or after a comma there, at `offset` in the compiled root module: each named parameter or field it
/// doesn't give yet (`given`), as `x = `, with its type, and its default if it has one. Those with no default come first,
/// then those with one, then those marked optional, which are offered as `x = ` too, at the type `?` wraps, and as
/// `x? = `, at the option it is. Each is its label, the text it writes, a note of its type, and its rank, smallest first.
let namedArgumentsAt (names: TypeNotation) (result: CompileResult) (offset: int) (callee: string option) (opening: int) (given: string list) : (string * string * string * int) list =
    let found =
        match callee with
        | Some callee -> calleeAt names result offset callee
        | None -> literalAt names result opening
    match found, result.Typed with
    | Some found, Some typed ->
        let given = Set.ofList given
        let typeText (ty: Ty) = Unifier.tyToDisplayStringIn typed.TypeDefs names ty
        let written (name: string) =
            match List.tryItem (found.Positional + List.findIndex ((=) name) found.Named) found.Spans with
            | Some (start, finish) -> found.Label.Substring(start, finish - start)
            | None -> name
        found.Named
        |> List.filter (fun name -> not (given.Contains name))
        |> List.collect (fun name ->
            let ty = found.Types |> Map.tryFind name |> Option.map typeText |> Option.defaultValue ""
            if found.Optional.Contains name then
                [ $"{name} =", $"{name} = ", ty, 2; $"{name}? =", $"{name}? = ", $"#some({ty}) | #none", 2 ]
            elif found.Defaulted.Contains name then [ $"{name} =", $"{name} = ", written name, 1 ]
            else [ $"{name} =", $"{name} = ", ty, 0 ])
    | _ -> []