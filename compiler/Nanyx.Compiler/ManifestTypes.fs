/// Checking a `.nyxp` manifest with the type checker (#3389): a manifest is a literal of the record type `Manifest`
/// that the standard library's `nanyx/manifest` declares, so a field misspelt, missing or of the wrong type is the
/// type error any literal of a type would be, with the defaults and `?` the type declares. The manifest is checked as
/// the value of a made-up def annotated with the type, in a module of its own that imports `nanyx/manifest`, and each
/// error is moved back to where the manifest writes what it is about. It is compiled, not run: reading a manifest
/// runs nothing.
module internal NyxCompiler.ManifestTypes

open System
open Parser.Program
open Parser.Program.DataValues

/// What the module the manifest is checked in imports `nanyx/manifest` as.
let private alias = "__manifestTypes"

/// The field a host's or a linter's settings are in, which the types leave out: each is checked against what that host
/// or linter takes once it is read (see `HostSettings` and `Manifest.linterSettings`).
let private settings = "settings"

/// `text` with each field named `settings` in `value`, the manifest it writes, blanked, with the comma that separates
/// it from the next field or the one before: spaces where it is written, so every other span stays where it is.
let private withoutSettings (text: string) (value: DataValue) : string =
    let chars = text.ToCharArray()
    let blank (start: int) (finish: int) =
        for index in start .. finish - 1 do
            if chars.[index] <> '\n' then chars.[index] <- ' '
    let rec walk (value: DataValue) =
        match value.Data with
        | DataRecord fields ->
            for field in fields do
                if field.Name = settings then
                    let start, finish = field.NameSpan.Start, field.Value.Location.End
                    blank start finish
                    // The comma after it, or else the one before it.
                    let mutable after = finish
                    while after < chars.Length && Char.IsWhiteSpace chars.[after] do
                        after <- after + 1
                    if after < chars.Length && chars.[after] = ',' then
                        blank after (after + 1)
                    else
                        let mutable before = start
                        while before > 0 && Char.IsWhiteSpace chars.[before - 1] do
                            before <- before - 1
                        if before > 0 && chars.[before - 1] = ',' then blank (before - 1) before
                else
                    walk field.Value
        | DataList items
        | DataTuple items -> List.iter walk items
        | DataTag(_, Some payload) -> walk payload
        | _ -> ()
    walk value
    String chars

/// The type errors of the manifest at `path`, whose text is `text` and which reads as `value`, as `check` gives them, by
/// compiling it.
let private typeCheck (path: string) (text: string) (value: DataValue) : Diagnostic list =
    let text = withoutSettings (text.Replace("\r\n", "\n").Replace("\r", "\n")) value
    let def = $"def __manifest: {alias}.Manifest = "
    // A manifest written as a record in brackets is the def's value as it is, the def written before its `(`. One
    // written as its fields, each at the start of its line, is put in brackets that open on a line of their own, so that
    // its lines keep their columns.
    let at = value.Location.Start
    let bracketed = at < text.Length && text.[at] = '('
    let at, inserted, lines = if bracketed then at, def, 0 else 0, def + "(\n", 1
    let source = text.Substring(0, at) + inserted + text.Substring at + (if bracketed then "" else "\n)") + $"\nimport nanyx/manifest as {alias}\n"
    let insertionLine = text.Substring(0, at) |> Seq.filter ((=) '\n') |> Seq.length
    // Where `span`, in the module, is in the manifest, if it is in what the manifest writes.
    let moved (span: SourceSpan) : SourceSpan option =
        let length = text.Length + inserted.Length
        if span.Start < at then Some { span with File = path }
        elif span.Start < at + inserted.Length || span.End > length then None
        else
            // On the line the def is written on, what follows it is that much further along.
            let column = if lines = 0 && span.StartLine = insertionLine then span.StartColumn - inserted.Length else span.StartColumn
            Some { span with File = path; Start = span.Start - inserted.Length; End = span.End - inserted.Length; StartLine = span.StartLine - lines; StartColumn = column }
    // In a package of no files and no host, which a manifest's types need neither: a module outside one would run under
    // the console host, whose own manifest would be read, and so checked, to find it.
    let package: PackageModules =
        { Package = "__manifest"
          Root = IO.Path.GetDirectoryName path
          Files = []
          Modules = Map.empty
          Host = None
          HostPackage = None
          PublicModules = []
          Dependencies = []
          Referenced = []
          Script = false
          CheckedFile = None
          HostLibrary = false
          DeclaresHost = false
          TestRoot = None
          TestHost = None }
    let result = Compiler.compileSourceIn package Linters.none path source
    result.Diagnostics
    |> List.filter Diagnostics.isError
    |> List.choose (fun diagnostic ->
        // The types are named as `nanyx/manifest` names them, not by what the made-up module imports it as.
        let diagnostic = { diagnostic with Message = diagnostic.Message.Replace(alias + ".", "") }
        let span = diagnostic.Span |> Option.bind moved
        // What the type checker says of the made-up def's type, the note it points to there, is no part of the manifest.
        let related = diagnostic.Related |> List.choose (fun (relatedSpan, message) -> moved relatedSpan |> Option.map (fun moved -> moved, message))
        match diagnostic.Span, span with
        | Some _, None -> Some { diagnostic with Span = Some value.Location; Related = related; Fixes = [] }
        | _ -> Some { diagnostic with Span = span; Related = related; Fixes = [] })

/// What `typeCheck` gave each manifest, by its path and text, which are all it depends on. A compile reads the manifests
/// of its host and of each package it reaches many times over, and the playground compiles a program each time its code
/// changes, so each manifest is compiled once a process.
let private checked = Collections.Concurrent.ConcurrentDictionary<struct (string * string), Diagnostic list>()

/// How many manifests are kept in `checked` before it is emptied: an editor reads a manifest again each time it changes.
let private kept = 256

/// A cache of `check`'s own that `withOwnCache` gives the code it runs, in place of the process's `checked`.
let private ownCache = Threading.AsyncLocal<Collections.Concurrent.ConcurrentDictionary<struct (string * string), Diagnostic list> option>()

/// Runs `action`, and what it starts, with a cache of checked manifests of its own, which no other code fills or empties:
/// for a test that compiles twice and checks the second compile checks no manifest again, which other tests' manifests,
/// filling the process's cache meanwhile, would otherwise empty (#3808).
let withOwnCache (action: unit -> 'T) : 'T =
    ownCache.Value <- Some(Collections.Concurrent.ConcurrentDictionary())
    try
        action ()
    finally
        ownCache.Value <- None

/// The manifests `check` compiled, by path, where `typeCheckedIn` asks for them.
let private typeChecks = Threading.AsyncLocal<Collections.Concurrent.ConcurrentQueue<string> option>()

/// Runs `action`, giving what it gives and the paths of the manifests it compiled to check them, in the order it did, on
/// its own thread and those it starts: for the tests that check a manifest is compiled once.
let typeCheckedIn (action: unit -> 'T) : 'T * string list =
    let paths = Collections.Concurrent.ConcurrentQueue<string>()
    typeChecks.Value <- Some paths
    try
        let result = action ()
        result, List.ofSeq paths
    finally
        typeChecks.Value <- None

/// The type errors of the manifest at `path`, whose text is `text` and which reads as `value`: each a diagnostic at
/// where the manifest writes what it is about. None when it is a `Manifest` as `nanyx/manifest` declares it.
let check (path: string) (text: string) (value: DataValue) : Diagnostic list =
    let cache = ownCache.Value |> Option.defaultValue checked
    match cache.TryGetValue(struct (path, text)) with
    | true, errors -> errors
    | false, _ ->
        typeChecks.Value |> Option.iter (fun paths -> paths.Enqueue path)
        let errors = typeCheck path text value
        if cache.Count >= kept then cache.Clear()
        cache[struct (path, text)] <- errors
        errors

/// The check `warm` makes: of a manifest of the fewest fields, at a path no package has.
let private warming =
    lazy
        (let path = IO.Path.Combine(IO.Path.GetTempPath(), "nanyx-warm", "warm.nyxp")
         let text = """(package = (name = "warm", version = "0.1.0"))"""
         match DataValue.read path text with
         | Result.Ok value -> typeCheck path text value |> ignore
         | Result.Error _ -> ())

/// Checks a manifest of the fewest fields, as `check` checks one, if this process hasn't yet: whether it did. A new
/// process spends about a second on the first check it makes, whatever it checks, loading the prelude and
/// `nanyx/manifest` and running the type checker for the first time; `nanyx test` makes it a step it times on its own,
/// rather than a part of reading the package's manifest, whose own check then takes a few milliseconds.
let warm () : bool =
    if warming.IsValueCreated then
        false
    else
        warming.Force()
        true
