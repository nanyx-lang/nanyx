/// An expression evaluated where the debugger stopped (see the Debugger page's "Evaluating at a breakpoint"): compiled as a
/// copy of the stopped frame's script, its top-level code taken out, with the frame's locals it names rebuilt from how
/// `dbg` wrote them, as literals of their types, and run apart from the paused program. Each local is printed again and
/// compared with what it was written as, so one that doesn't read back as the value it was is refused, never
/// approximated. The expression can't use a context: what it calls must be pure, so evaluating it changes nothing outside,
/// and a replay doesn't diverge.
module NyxCompiler.Evaluation

open System
open System.Text
open Parser.Program

/// What a local the expression names is rebuilt as: the literal, after a `def` of its name with its type if it has one
/// that a source can write; or why it can't be.
type Rebuilt =
    | Literal of name: Identifier * typeText: string option * literal: string
    | Refused of name: Identifier * reason: string

/// The name the expression's block is given in the copy of the script, which no program names.
let blockName = "nanyxEvaluatedAtBreakpoint"

/// Each string literal of `text`, a value as `dbg` writes it, made one a source reads back as the same string: `dbg`
/// leaves a brace as it is, which a source would read as the start of a hole, so each is escaped.
let private escapedBraces (text: string) =
    let written = StringBuilder()
    let mutable inString = false
    let mutable escaped = false
    for c in text do
        if inString then
            if escaped then
                escaped <- false
                written.Append c |> ignore
            elif c = '\\' then
                escaped <- true
                written.Append c |> ignore
            elif c = '"' then
                inString <- false
                written.Append c |> ignore
            elif c = '{' || c = '}' then written.Append('\\').Append(c) |> ignore
            else written.Append c |> ignore
        else
            if c = '"' then inString <- true
            written.Append c |> ignore
    written.ToString()

/// `text` with each float `dbg` writes by a name, `NaN` or `Infinity`, outside a string, written as an expression a source
/// reads as it: `0.0 / 0.0`, `1.0 / 0.0` or `-1.0 / 0.0`.
let private namedFloats (text: string) =
    let written = StringBuilder()
    let mutable inString = false
    let mutable escaped = false
    let mutable index = 0
    let wordAt (word: string) =
        String.CompareOrdinal(text, index, word, 0, word.Length) = 0
        && (index + word.Length >= text.Length || not (Char.IsLetterOrDigit text.[index + word.Length]))
        && (index = 0 || not (Char.IsLetterOrDigit text.[index - 1]))
    while index < text.Length do
        let c = text.[index]
        if inString then
            if escaped then escaped <- false
            elif c = '\\' then escaped <- true
            elif c = '"' then inString <- false
            written.Append c |> ignore
            index <- index + 1
        elif c = '"' then
            inString <- true
            written.Append c |> ignore
            index <- index + 1
        elif c = '-' && index + 1 < text.Length && (index + 1 |> fun next -> String.CompareOrdinal(text, next, "Infinity", 0, 8) = 0) then
            written.Append "(-1.0 / 0.0)" |> ignore
            index <- index + 9
        elif wordAt "Infinity" then
            written.Append "(1.0 / 0.0)" |> ignore
            index <- index + 8
        elif wordAt "NaN" then
            written.Append "(0.0 / 0.0)" |> ignore
            index <- index + 3
        else
            written.Append c |> ignore
            index <- index + 1
    written.ToString()

/// Whether `ty`, unaliased, is a mutable array, which a literal can't make the same as: it would be a copy.
let rec private isMutableArray (ty: Ty) =
    match Unifier.unalias ty with
    | TyNominal(id, _, _, _) -> id.Name = "MArray"
    | TyApply(name, _) -> name = "MArray"
    | _ -> false

/// Whether `ty` is a quantity stored as a float, which `dbg` writes in its display unit, rounded.
let private isFloatQuantity (ty: Ty) =
    match Unifier.unalias ty with
    | TyMeasure(_, storage) ->
        match Unifier.unalias storage with
        | TyPrimitive("float" | "F64" | "F32") -> true
        | _ -> false
    | _ -> false

/// The local `name`, of type `ty` if it is known, written by `dbg` as `text`, rebuilt as a literal its type writes, by
/// `typeText`, or refused, saying why. A value cut short, a function, a value `dbg` can't write, a mutable array and a
/// float quantity are refused.
let rebuild (typeText: Ty -> string option) (name: Identifier) (ty: Ty option) (text: string) : Rebuilt =
    let refuse reason = Refused(name, reason)
    if text.Contains "…" then refuse "its value was written cut short in this frame: stop in it to use it whole"
    elif text.StartsWith "<function" then refuse "it is a function, which an expression at a breakpoint can't use yet"
    elif ty |> Option.exists isMutableArray then refuse "it is a mutable array, which an expression would only get a copy of"
    elif text.Contains "<value of" then refuse "it holds a value no printer writes"
    elif ty |> Option.exists isFloatQuantity then refuse "it is a quantity stored as a float, which is written rounded to its display unit"
    else Literal(name, ty |> Option.bind typeText, namedFloats (escapedBraces text))

/// The names among `names` that `expression` writes, outside its strings, in the order of `names`.
let mentioned (names: Identifier list) (expression: string) : Identifier list =
    let words = Collections.Generic.HashSet<string>()
    let current = StringBuilder()
    let mutable inString = false
    let mutable escaped = false
    let finish () =
        if current.Length > 0 then
            words.Add(current.ToString()) |> ignore
            current.Clear() |> ignore
    for c in expression do
        if inString then
            if escaped then escaped <- false
            elif c = '\\' then escaped <- true
            elif c = '"' then inString <- false
        elif c = '"' then
            finish ()
            inString <- true
        elif Char.IsLetterOrDigit c || c = '_' then current.Append c |> ignore
        else finish ()
    finish ()
    names |> List.filter words.Contains

/// The locals in scope at `offset` of `file`, by name, each with its type, as `typed`, the stopped program's module,
/// declares them: a parameter, a local def or a pattern variable whose scope holds the offset, the innermost of a name.
let localsAt (typed: TypedModule) (file: string) (offset: int) : Map<Identifier, Ty> =
    let at = { File = file; Start = offset; End = offset; StartLine = 0; StartColumn = 0 }
    typed.Scopes
    |> Seq.choose (fun entry ->
        match typed.Symbols.TryFind entry.Key, typed.SymbolTypes.TryFind entry.Key with
        | Some symbol, Some ty when (symbol.Kind = LocalValue || symbol.Kind = Parameter || symbol.Kind = PatternVariable)
                                   && SourceSpan.contains entry.Value at ->
            Some (symbol.Declaration.Start, symbol.Name, ty)
        | _ -> None)
    |> Seq.sortBy (fun (declared, _, _) -> declared)
    |> Seq.fold (fun acc (_, name, ty) -> acc |> Map.add name ty) Map.empty

/// The type `ty` as a source writes it, in the notation an editor writes an annotation in, with `typeDefs` naming its
/// types, if a source can write it: not one with a type variable, which is the frame's own.
let typeText (typeDefs: Map<string, TypeDefInfo>) (ty: Ty) : string option =
    let rec hasVariable (ty: Ty) =
        match ty with
        | TyVar _ -> true
        | _ -> Ty.children ty |> List.exists hasVariable
    if hasVariable ty then None else Some (Unifier.tyToDisplayStringIn typeDefs Source ty)

/// The text of `source`, the file at `filePath`, with its `@entry` blanked, as a module the expression's module imports
/// is read, so that the copy's only entry is the expression's block's. The text is the same if it doesn't parse.
let withoutEntry (filePath: string) (source: string) : string =
    match parseModuleFile filePath source with
    | Result.Ok items ->
        let text = StringBuilder(source.ReplaceLineEndings "\n")
        for item in items do
            match item.Kind with
            | Attribute(name, _) when name = Attributes.entryAttribute ->
                for index in item.Span.Start .. min (text.Length - 1) (item.Span.End - 1) do
                    if text.[index] <> '\n' then text.[index] <- ' '
            | _ -> ()
        text.ToString()
    | Result.Error _ -> source

/// The copy of `source`, a script or a named module (`inModule`), an expression is evaluated in, and where its own part
/// starts: `items`, its syntax, each top-level expression blanked, so that it doesn't run, and each top-level value the
/// entry computes with effects, one of `entryValues`, given `???` instead, then the expression's block. The block binds
/// each local of `rebuilt`, writes each with `dbg` for the round trip, and writes `expression`'s value last. It is
/// declared with no contexts, so the expression can only call what is pure. A script calls it at its end; a named
/// module runs nothing at its top level, so it is called by an `@entry` of its own, and the module's own `@entry`, if it
/// has one, is blanked, so that the copy has one.
let snippetSource (inModule: bool) (source: string) (items: TopLevelItem list) (entryValues: Set<Identifier>) (rebuilt: (Identifier * string option * string) list) (expression: string) : string * int =
    let text = StringBuilder(source)
    let blank (span: SourceSpan) =
        for index in span.Start .. min (source.Length - 1) (span.End - 1) do
            if text.[index] <> '\n' then text.[index] <- ' '
    let replaced = Collections.Generic.List<int * int * string>()
    for item in items do
        match item.Kind with
        | Expr _ -> blank item.Span
        | Attribute(name, _) when inModule && name = Attributes.entryAttribute -> blank item.Span
        | Def (ValueDef(_, name, _, value)) when entryValues.Contains name -> replaced.Add((value.Span.Start, value.Span.End, "???"))
        | _ -> ()
    // From the end, so that each span is where it was.
    for start, finish, replacement in replaced |> Seq.sortByDescending (fun (start, _, _) -> start) do
        text.Remove(start, finish - start).Insert(start, replacement.PadRight(finish - start)) |> ignore
    let start = text.Length
    let block = StringBuilder()
    block.Append($"\n\ndef {blockName}: () -> () = {{\n") |> ignore
    for name, typeText, literal in rebuilt do
        match typeText with
        | Some written -> block.Append($"  def {name}: {written} = {literal}\n") |> ignore
        | None -> block.Append($"  def {name} = {literal}\n") |> ignore
    for name, _, _ in rebuilt do
        block.Append($"  dbg({name})\n") |> ignore
    block.Append($"  dbg({expression})\n  ()\n}}\n\n") |> ignore
    if inModule then block.Append($"@{Attributes.entryAttribute}\ndef {blockName}Entry = {{\n  {blockName}()\n}}\n") |> ignore
    else block.Append($"{blockName}()\n") |> ignore
    text.ToString() + block.ToString(), start
