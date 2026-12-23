namespace NyxCompiler

open System.IO
open Parser.Program

/// A def a source file marks with an attribute that may be its package's host's (see `Host.Entries`), which the file
/// alone doesn't say: the attribute, without its `@`, the name of the def, and where the attribute is.
type MarkedDef =
    { Attribute: string
      Name: string
      Span: SourceSpan }

/// A part of a program: the module that declares it, the def its attribute marks, and where the root's text gives it to
/// the record it passes, from the first character of its field to the one after its last.
type ModulePart = { Module: string; Def: MarkedDef; Field: int * int }

/// What the check of a module may depend on of the root of a program made of parts (see `EntryRoot`): its path, and the
/// attributes of the parts it passes to the host. Where the parts are marked is left out, since a check kept for a
/// package is reused only while the package is the same, and any edit above an attribute moves it.
type EntryRootFile = { Path: string; Attributes: string list }

/// The root the compiler makes up for a program made of parts: a file of the package, at `Path`, which no file on disk
/// is, that imports each part from the module it is in and passes them to the host.
type EntryRoot =
    { Path: string
      Parts: ModulePart list }

/// The entry points of a package, found among the defs its source files mark. A host with one attribute is passed the def
/// it marks by the module that declares it (see `Attributes.applyAttributes`). The parts of a program under a host with
/// several can be in different modules, so a root made up for the build passes them, as a test build's and a library
/// component's root do.
module EntryRoots =
    /// A source file of a package, as its entry points are looked for in it: the module it declares, if it declares one,
    /// and the defs it marks.
    type MarkedFile =
        { File: string
          Module: string option
          Marked: MarkedDef list }

    /// Whether the attribute `name` may mark an entry point, as far as a file alone says: `@entry`, or any other the
    /// compiler has no meaning of its own for, which its package's host may name.
    let mayMark (name: string) = not (List.contains name Attributes.ownAttributes)

    /// The defs `module'`, a file's syntax, marks with an attribute that `mayMark` an entry point: each
    /// before the def, perhaps with other attributes between.
    let marked (module': Module) : MarkedDef list =
        let rec from (items: TopLevelItem list) (waiting: MarkedDef list) (found: MarkedDef list) =
            match items with
            | [] -> List.rev found
            | item :: rest ->
                match item.Kind with
                | Attribute(name, _) when mayMark name ->
                    from rest ({ Attribute = name; Name = ""; Span = item.Span } :: waiting) found
                | Attribute _ -> from rest waiting found
                | Def (ValueDef(_, name, _, _)) -> from rest [] ((waiting |> List.map (fun mark -> { mark with Name = name })) @ found)
                | _ -> from rest [] found
        from module' [] []

    /// The files among `files` with the defs in them that `attribute` marks, each with its file.
    let private markedWith (attribute: string) (files: MarkedFile list) : (MarkedFile * MarkedDef) list =
        files |> List.collect (fun file -> file.Marked |> List.filter (fun mark -> mark.Attribute = attribute) |> List.map (fun mark -> file, mark))

    /// An error for each of the attributes of `host` that marks more than one def among `files`, at the second, which
    /// names the files as `display` shows them.
    let repeated (display: string -> string) (host: Host option) (files: MarkedFile list) : Diagnostic list =
        Hosts.entriesOf host
        |> List.choose (fun attribute ->
            match markedWith attribute.Name files with
            | (_, first) :: (_, second) :: _ as several ->
                let where =
                    match several |> List.map (fun (file, _) -> $"'{display file.File}'") |> List.distinct with
                    | [ only ] -> $"{only} marks {several.Length} defs with it"
                    | [ _; _ ] as both -> $"{Diagnostics.listed both} both mark a def with it"
                    | all -> $"{Diagnostics.listed all} each mark a def with it"
                Diagnostics.at DiagnosticCodes.SeveralEntryPoints second.Span $"A program has one `@{attribute.Name}`, but {where}: keep one of them"
                |> Diagnostics.about $"@{attribute.Name}"
                |> Diagnostics.withRelated first.Span $"'{first.Name}' is marked here"
                |> Some
            | _ -> None)

    /// The error for a program under `host` that marks some of its parts among `files` but not each that is `#one`, at
    /// `span`, where its manifest names the host: none for a package that marks none, which has nothing to run.
    let missing (span: SourceSpan) (host: Host) (files: MarkedFile list) : Diagnostic option =
        let has (attribute: EntryAttribute) = not (markedWith attribute.Name files).IsEmpty
        match host.Entries |> List.filter (fun attribute -> not attribute.Optional && not (has attribute)) with
        | _ :: _ as missing when List.exists has host.Entries ->
            let shown (attributes: EntryAttribute list) = attributes |> List.map (fun attribute -> $"`@{attribute.Name}`")
            let needed = host.Entries |> List.filter (_.Optional >> not) |> shown |> Diagnostics.listed
            let message = $"The host '{host.Package}' runs the defs marked {needed} together, but none is marked with {missing |> shown |> Diagnostics.listedOr}"
            let error =
                if SourceSpan.isNone span then Diagnostics.general DiagnosticCodes.MissingEntryPoint message
                else Diagnostics.at DiagnosticCodes.MissingEntryPoint span message
            Some(error |> Diagnostics.about $"@{missing.Head.Name}")
        | _ -> None

    /// What keeps the parts `module'`, the script `file`'s syntax, marks from being a program under `host`, which takes
    /// parts: those `repeated` and `missing` find in it alone, a missing one at the first there is.
    let problemsOfScript (host: Host) (file: string) (module': Module) : Diagnostic list =
        match marked module' with
        | [] -> []
        | first :: _ as marked ->
            let files = [ { File = file; Module = None; Marked = marked } ]
            repeated Path.GetFileName (Some host) files @ Option.toList (missing first.Span host files)

    /// The path a program's root is compiled as, in `directory`, its package's: `__entry.nyx`, or, where there is a file
    /// of that name, whose text the root's would hide, `__entry2.nyx`, and so on.
    let private rootPath (directory: string) =
        Seq.initInfinite (fun index -> Path.Combine(directory, (if index = 0 then "__entry.nyx" else $"__entry{index + 1}.nyx")))
        |> Seq.find (File.Exists >> not)

    /// The name of the def, in the root, that is the record of the program's parts.
    let private recordName = "__program"

    /// The source of the root that passes `parts` to the host, and the parts with their places in it: a module that
    /// imports each part from its module, by its `Attributes.partName`, and marks the record of them
    /// `@entry`. The field of an `#optional` attribute is left out if nothing is marked with it, as the field
    /// `subscriptions?: ...` of a type may be, and is otherwise given as the option it is.
    let private rootSource (host: Host) (parts: ModulePart list) =
        let imports =
            parts
            |> List.groupBy _.Module
            |> List.map (fun (moduleName, parts) ->
                let names = parts |> List.map (fun part -> Attributes.partName part.Def.Attribute) |> String.concat ", "
                $"import {moduleName} as ({names})\n")
            |> String.concat ""
        let field (attribute: EntryAttribute) =
            match parts |> List.exists (fun part -> part.Def.Attribute = attribute.Name), attribute.Optional with
            | true, false -> Some $"{attribute.Name} = {Attributes.partName attribute.Name}"
            | true, true -> Some $"{attribute.Name}? = #some({Attributes.partName attribute.Name})"
            | false, _ -> None
        let start = $"module __entry\n\n{imports}\n@{Attributes.entryAttribute}\ndef {recordName} = ("
        let source, placed =
            host.Entries
            |> List.fold (fun (source: string, placed) attribute ->
                match field attribute with
                | Some written ->
                    let source = if List.isEmpty placed then source else source + ", "
                    source + written, (attribute.Name, (source.Length, source.Length + written.Length)) :: placed
                | None -> source, placed) (start, [])
        let places = Map.ofList placed
        source + ")\n", parts |> List.map (fun part -> { part with Field = places[part.Def.Attribute] })

    /// The root of the program the package in `directory` is under `host`, which takes its parts, from what its source
    /// files, `files`, mark, with its source made up at its path (see `SharedFiles.generate`): none if a part is missing,
    /// which `missing` reports, or is in a file that declares no module, which the file's own check does.
    let make (directory: string) (host: Host) (files: MarkedFile list) : EntryRoot option =
        let parts =
            host.Entries
            |> List.collect (fun attribute ->
                markedWith attribute.Name files
                |> List.choose (fun (file, mark) ->
                    file.Module |> Option.map (fun moduleName -> { Module = moduleName; Def = mark; Field = (0, 0) })))
        let isHere (attribute: EntryAttribute) = parts |> List.exists (fun part -> part.Def.Attribute = attribute.Name)
        if host.TakesParts && not parts.IsEmpty && host.Entries |> List.forall (fun attribute -> attribute.Optional || isHere attribute) then
            let path = rootPath directory
            let source, parts = rootSource host parts
            SharedFiles.generate path source
            Some { Path = path; Parts = parts }
        else
            None

    /// `host` as the root made up for a program under it sees it: the record of the parts is marked `@entry`, and passed
    /// as it is.
    let hostOfRoot (host: Host) = { host with Entries = Hosts.defaultEntries }

    /// The diagnostics of the compile of `root`, each error said where the program's own code can mend it, and nothing else:
    /// an error in the root's own text, which nobody wrote, is said of the part whose field it is in, or else of the first,
    /// at its attribute, and points to the other parts it is about at theirs.
    let placed (root: EntryRoot) (diagnostics: Diagnostic list) : Diagnostic list =
        let isRoot (span: SourceSpan) = span.File = root.Path
        let partIn (span: SourceSpan) = root.Parts |> List.tryFind (fun part -> fst part.Field <= span.Start && span.End <= snd part.Field)
        let partAt (span: SourceSpan option) = span |> Option.bind partIn |> Option.defaultValue root.Parts.Head
        // What an error points to in the root's text is a part too, or nothing the program wrote.
        let related (diagnostic: Diagnostic) =
            diagnostic.Related
            |> List.choose (fun (span, message) ->
                if isRoot span then partIn span |> Option.map (fun part -> part.Def.Span, message) else Some(span, message))
        let isRoots (diagnostic: Diagnostic) = diagnostic.Span |> Option.forall isRoot
        diagnostics
        |> List.choose (fun diagnostic ->
            if not (isRoots diagnostic) then Some { diagnostic with Import = diagnostic.Import |> Option.filter (isRoot >> not) }
            elif Diagnostics.isError diagnostic then
                let part = (partAt diagnostic.Span).Def
                Some { diagnostic with Span = Some part.Span; Subject = Some part.Name; Related = related diagnostic; Fixes = [] }
            else None)
