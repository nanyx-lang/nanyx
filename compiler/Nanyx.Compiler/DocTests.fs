namespace NyxCompiler

open System
open System.Collections.Concurrent
open System.IO
open System.Text.RegularExpressions
open Parser.Program

/// Tests written in doc comments: a code block fenced ```` ```nanyx test ```` in a doc comment (`--|`) is a test of the
/// package's test build, as a `@test` def whose block is the code block would be. The test build gives each source file
/// with such blocks a module of its own, made up from them (`DocTests.ofSource`), that imports the documented module as
/// a user of it would, so an example sees only what its module exports. The made-up module is compiled from its own
/// text, held in `SharedFiles`' generated files, and the places it reports, in its diagnostics, its tests and its
/// crashes, are mapped back to the doc comments they are written in (`DocTests.originalSpan`).
module DocTests =
    /// What the made-up file's path adds to the documented file's: no file on disk has it.
    let pathSuffix = "#docs"

    /// The name of the module made up for the doc tests of the `index`th file, from 0, of the module
    /// `documentedModule`: a module split across files has one for each.
    let moduleNameOf (documentedModule: string) (index: int) =
        if index = 0 then $"{documentedModule}.__docs" else $"{documentedModule}.__docs{index + 1}"

    /// The name of the def a made-up module gives its `index`th block, from 0.
    let definitionOf (index: int) = DocTestSyntax.definition index

    /// The module a file's doc tests document, as they see it: the name they are grouped under, and the imports that
    /// bring in what it exports.
    type Documented =
        { /// The name the tests are shown under, before what each documents: `geometry`, so `geometry.double`. Empty for
          /// the standard library's prelude, whose names a program uses with no module before them.
          Shown: string
          /// The lines that import the module, as a user of it writes them.
          Imports: string list }

    module Documented =
        /// A package's module `moduleName`, imported unqualified and under the last part of its name.
        let ofModule (moduleName: string) =
            { Shown = moduleName
              Imports = [ $"import {moduleName}"; $"import {moduleName} as {moduleName.Substring(moduleName.LastIndexOf '.' + 1)}" ] }

    /// A code block fenced ```` ```nanyx test ```` in a doc comment, by its lines in the documented file, from 0.
    type Block =
        { /// The name the doc comment documents; none for the module's own doc comment, or one that documents nothing.
          Declaration: string option
          /// Its number among the blocks of what it documents, from 1, in the order they are written.
          Number: int
          /// What follows `test` on its opening fence: `@test`'s argument, as `(#io)`, or nothing.
          Argument: string
          /// The issue a ```` skip=#<issue> ```` after it names: the block is shown, not run, until the issue is fixed.
          Skip: int option
          /// The line of its opening fence, and where on it the fence starts.
          Opening: int
          OpeningColumn: int
          /// The line of its closing fence.
          Closing: int
          /// The lines between the fences.
          Code: int list }

    /// Where a line of a made-up module comes from: a line of the documented file, with how far right of the made-up
    /// line's columns that line's are, or, for a line the module makes up, none, and so a place in the documented file
    /// it stands for.
    type LineOrigin =
        | Copied of line: int * shift: int
        | MadeUp of line: int * column: int

    /// A source file's doc tests: the module made up from them, the blocks it runs, and where each of its lines comes
    /// from.
    type File =
        { /// The documented file's full path, and its text, with its line endings normalised as the parser's are.
          Documented: string
          DocumentedSource: string
          /// The module the documented file declares, as its doc tests see it.
          DocumentedModule: Documented
          /// The made-up file's path (the documented file's with `pathSuffix`), the module it declares, and its text.
          Path: string
          ModuleName: string
          Source: string
          /// Every block in the file's doc comments, those skipped included, in the order they are written. The made-up
          /// module's `definitionOf i` runs the `i`th of those not skipped.
          Blocks: Block list
          /// Where each line of the made-up text comes from.
          Origins: LineOrigin array
          /// The lines of the made-up text and of the documented file's.
          MadeUpLines: LineTable
          DocumentedLines: LineTable }

    /// The made-up files of the doc tests made so far, by path: the places they report are mapped back through them.
    let private files = ConcurrentDictionary<string, File>(StringComparer.Ordinal)

    /// An opening fence of a doc test: ```` ```nanyx test ````, with `@test`'s argument and a skip after it.
    let private openingFence = Regex(@"^```nanyx\s+test(\(.*\))?(?:\s+skip=#(\d+))?\s*$", RegexOptions.Compiled)

    /// The blocks of `docs`, the doc comments in `source`, a file's normalised text.
    let private blocksIn (source: string) (docs: FileDocComments) : Block list =
        let lines = LineTable source
        let lineText (line: int) = source.Substring(lines.Start line, lines.End line - lines.Start line)
        let numbers = Collections.Generic.Dictionary<string, int>()
        let next (declaration: string option) =
            let key = declaration |> Option.defaultValue ""
            let number = (match numbers.TryGetValue key with | true, n -> n | _ -> 0) + 1
            numbers[key] <- number
            number
        docs.Comments
        |> List.sortBy _.Span.Start
        |> List.collect (fun comment ->
            let declaration =
                match comment.Target with
                | DocumentsDeclaration span
                | DocumentsTag span -> Some (source.Substring(span.Start, span.End - span.Start))
                | DocumentsModule
                | DocumentsNothing -> None
            let first = lines.LineOf comment.Span.Start
            let last = lines.LineOf(max comment.Span.Start (comment.Span.End - 1))
            // Each opening fence after the comment's first line, with the closing fence that ends its block.
            let rec walk (line: int) (found: Block list) =
                if line > last then List.rev found
                else
                    let text = lineText line
                    let trimmed = text.Trim()
                    let opening = openingFence.Match trimmed
                    if opening.Success then
                        let closing =
                            seq { line + 1 .. last }
                            |> Seq.tryFind (fun candidate -> (lineText candidate).Trim() = "```")
                            |> Option.defaultValue (last + 1)
                        let block =
                            { Declaration = declaration
                              Number = next declaration
                              Argument = opening.Groups[1].Value
                              Skip = if opening.Groups[2].Success then Some (int opening.Groups[2].Value) else None
                              Opening = line
                              OpeningColumn = text.Length - text.TrimStart().Length
                              Closing = closing
                              Code = [ line + 1 .. min last (closing - 1) ] }
                        walk (closing + 1) (block :: found)
                    else
                        walk (line + 1) found
            walk (first + 1) [])

    /// The opening fence of each code block fenced ```` ```nanyx ```` with nothing after it in the doc comments of
    /// `source`, the text of the file at `filePath`: an example that is neither a test (```` ```nanyx test ````) nor a
    /// fragment (```` ```nanyx fragment ````), which the linter and `nanyx stdlib-docs` warn about. Each is the span of
    /// the fence's text. None for a file that doesn't parse.
    let unmarkedFences (filePath: string) (source: string) : SourceSpan list =
        let normalized = normalizeSource source
        if not (normalized.Contains "```nanyx") then [] else
        match parseModuleFileWithDocs filePath normalized with
        | Result.Error _ -> []
        | Result.Ok (_, docs) ->
            let lines = LineTable normalized
            let lineText (line: int) = normalized.Substring(lines.Start line, lines.End line - lines.Start line)
            docs.Value.Comments
            |> List.sortBy _.Span.Start
            |> List.collect (fun comment ->
                let first = lines.LineOf comment.Span.Start
                let last = lines.LineOf(max comment.Span.Start (comment.Span.End - 1))
                // Each line after the comment's first, with whether a block is open before it.
                seq { first + 1 .. last }
                |> Seq.fold (fun (inBlock, found) line ->
                    let text = lineText line
                    let trimmed = text.Trim()
                    if inBlock then (trimmed <> "```", found)
                    elif trimmed.StartsWith "```" then
                        let start = lines.Start line + (text.Length - text.TrimStart().Length)
                        (true, if trimmed = "```nanyx" then lines.Span filePath start (start + trimmed.Length) :: found else found)
                    else (false, found)) (false, [])
                |> snd
                |> List.rev)

    /// The import a line of an example is, if it is one: an example's imports, at the top of its block, are the
    /// made-up module's.
    let private isImport (text: string) = text.TrimStart().StartsWith "import "

    /// The lines that make each block of `blocks` that isn't skipped a test, `definitionOf` its position among them, of
    /// the normalised text `source`, each with where it comes from: with `lift`, the imports at the top of each block
    /// come first, as the module's, and otherwise they stay in their blocks.
    let private testLines (source: string) (blocks: Block list) (lift: bool) : (string * LineOrigin) list =
        let lines = LineTable source
        let lineText (line: int) = source.Substring(lines.Start line, lines.End line - lines.Start line)
        let run = blocks |> List.filter (fun block -> block.Skip.IsNone)
        // An example's imports are the lines at the top of its block that import, blank lines among them.
        let importsOf (block: Block) =
            if not lift then []
            else block.Code |> List.takeWhile (fun line -> String.IsNullOrWhiteSpace(lineText line) || isImport (lineText line))
        let imports =
            run
            |> List.collect importsOf
            |> List.filter (fun line -> isImport (lineText line))
            |> List.map (fun line ->
                let text = lineText line
                let indent = text.Length - text.TrimStart().Length
                text.TrimStart(), Copied(line, indent))
        let tests =
            run
            |> List.mapi (fun index block ->
                let opening = MadeUp(block.Opening, block.OpeningColumn)
                let lifted = Set.ofList (importsOf block)
                [ "", opening
                  $"@test{block.Argument}", opening
                  $"def {definitionOf index} = {{", opening ]
                @ (block.Code |> List.filter (fun line -> not (lifted.Contains line)) |> List.map (fun line -> lineText line, Copied(line, 0)))
                @ [ "}", MadeUp(block.Closing, block.OpeningColumn) ])
            |> List.concat
        imports @ tests

    /// The made-up module `madeUpModule` of the blocks `blocks` of the normalised text `source` of the module
    /// `documented`: it imports the module as `documented` says, and makes each block that isn't skipped a test (see
    /// `testLines`). Each of its lines is given with where it comes from.
    let private moduleOf (documented: Documented) (madeUpModule: string) (source: string) (blocks: Block list) : (string * LineOrigin) list =
        let first =
            blocks
            |> List.tryFind (fun block -> block.Skip.IsNone)
            |> Option.map (fun block -> MadeUp(block.Opening, block.OpeningColumn))
            |> Option.defaultValue (MadeUp(0, 0))
        let header = ($"module {madeUpModule}", first) :: (documented.Imports |> List.map (fun line -> line, first))
        header @ testLines source blocks true

    /// The made-up file at `path` of the doc tests in `source`, the text of the file at `filePath`, of the module
    /// `documented`, declaring `madeUpModule`, whose lines `linesOf` gives from the normalised text and its blocks; none if
    /// its doc comments have no ```` ```nanyx test ```` block, or it doesn't parse. The file is remembered, so that what
    /// it reports is mapped back to `filePath` (see `originalSpan`), and its text is held in `SharedFiles`' generated
    /// files, so that a build reads it as it reads any file.
    let private made
        (filePath: string)
        (path: string)
        (documented: Documented)
        (madeUpModule: string)
        (source: string)
        (linesOf: string -> Block list -> (string * LineOrigin) list)
        : File option =
        let normalized = normalizeSource source
        // Most files have no doc tests: those are not parsed again.
        if not (normalized.Contains "```nanyx test") then None else
        match parseModuleFileWithDocs filePath normalized with
        | Result.Error _ -> None
        | Result.Ok (_, docs) ->
            match blocksIn normalized docs.Value with
            | [] -> None
            | blocks ->
                let lines = linesOf normalized blocks
                let text = (lines |> List.map fst |> String.concat "\n") + "\n"
                let file =
                    { Documented = filePath
                      DocumentedSource = normalized
                      DocumentedModule = documented
                      Path = path
                      ModuleName = madeUpModule
                      Source = text
                      Blocks = blocks
                      Origins = lines |> List.map snd |> Array.ofList
                      MadeUpLines = LineTable text
                      DocumentedLines = LineTable normalized }
                files[file.Path] <- file
                SharedFiles.generate file.Path file.Source
                Some file

    /// The made-up file, declaring the module `madeUpModule` (see `moduleNameOf`), of the doc tests in `source`, the
    /// text of the file at `filePath`, of the module `documented`; none if it has none (see `made`).
    let ofSource (filePath: string) (documented: Documented) (madeUpModule: string) (source: string) : File option =
        made filePath (filePath + pathSuffix) documented madeUpModule source (moduleOf documented madeUpModule)

    /// Where the script at `filePath` is made up with its doc tests (see `ofScript`): beside it, so that what it imports
    /// by path is found from the same directory, with `#docs` after its name, as `adder#docs.nyx`, which no file is.
    let scriptPathOf (filePath: string) =
        Path.Combine(Path.GetDirectoryName filePath, Path.GetFileNameWithoutExtension filePath + pathSuffix + Path.GetExtension filePath)

    /// The script at `filePath`, whose text is `source`, made up with its doc tests after it, as tests of its own, at
    /// `scriptPathOf`; none if its doc comments have no ```` ```nanyx test ```` block, or it doesn't parse. A script has
    /// no other module to import it, so its examples see its private definitions, as its other tests do. Its tests are
    /// shown in the group `shown`, the module the script declares or its file's name. Its lines are copied as they
    /// are, so a place in them is the same place in the script.
    let ofScript (filePath: string) (shown: string) (source: string) : File option =
        let linesOf (normalized: string) (blocks: Block list) =
            let lines = LineTable normalized
            let script = [ for line in 0 .. lines.Count - 1 -> normalized.Substring(lines.Start line, lines.End line - lines.Start line), Copied(line, 0) ]
            script @ testLines normalized blocks false
        made filePath (scriptPathOf filePath) { Shown = shown; Imports = [] } "" source linesOf

    /// The made-up file of doc tests at `path`, if it is one.
    let tryFind (path: string) : File option =
        match files.TryGetValue path with
        | true, file -> Some file
        | _ -> None

    /// Whether `path` is a made-up file of doc tests.
    let isDocTestFile (path: string) = files.ContainsKey path

    /// `span`, a place in a made-up file of doc tests, as the place in the documented file it comes from: on a line of
    /// an example, the same text there; on a line the made-up module adds, its block's opening fence. Any other span is
    /// as it is.
    let originalSpan (span: SourceSpan) : SourceSpan =
        match tryFind span.File with
        | Some file when not (SourceSpan.isNone span) ->
            let madeUp = file.MadeUpLines
            let documented = file.DocumentedLines
            let origins = file.Origins
            let place (offset: int) =
                let offset = max 0 (min offset file.Source.Length)
                let line = min (madeUp.LineOf offset) (origins.Length - 1)
                let column = offset - madeUp.Start line
                let line, column =
                    match origins[line] with
                    | Copied(line, shift) -> line, column + shift
                    | MadeUp(line, column) -> line, column
                let line = max 0 (min line (documented.Count - 1))
                let column = min column (documented.End line - documented.Start line)
                documented.Start line + column
            let start = place span.Start
            let finish = max start (place span.End)
            documented.Span file.Documented start finish
        | _ -> span

    /// `diagnostic` with each place it names mapped back as `originalSpan` maps it.
    let originalDiagnostic (diagnostic: Diagnostic) : Diagnostic =
        { diagnostic with
            Span = diagnostic.Span |> Option.map originalSpan
            Related = diagnostic.Related |> List.map (fun (span, message) -> originalSpan span, message)
            Fixes =
                diagnostic.Fixes
                |> List.map (fun fix -> { fix with Edits = fix.Edits |> List.map (fun edit -> { edit with Span = originalSpan edit.Span }) })
            Import = diagnostic.Import |> Option.map originalSpan }

    /// The block of a made-up file that the test `test` runs, if it is a doc test.
    let blockOf (test: Test) : Block option =
        tryFind test.Span.File
        |> Option.bind (fun file ->
            let run = file.Blocks |> List.filter (fun block -> block.Skip.IsNone)
            run |> List.indexed |> List.tryPick (fun (index, block) -> if definitionOf index = test.Name then Some block else None))

    /// The name `example 1` of the `number`th doc test of what it documents.
    let exampleName (number: int) = $"example {number}"

    /// `test` as it is shown and run by name, if it is a doc test: in the group of the documented module and what its
    /// comment documents, as random.between, named for its number there, `example 1`, and at its block's opening
    /// fence. Any other test is as it is.
    let shown (test: Test) : Test =
        match tryFind test.Span.File, blockOf test with
        | Some file, Some block ->
            { test with
                Module =
                    match file.DocumentedModule.Shown, block.Declaration with
                    | "", Some declaration -> declaration
                    | "", None -> ModuleOrigin.preludeName
                    | shown, Some declaration -> $"{shown}.{declaration}"
                    | shown, None -> shown
                Name = exampleName block.Number
                Span = originalSpan test.Span }
        // A script's own tests, made up with its doc tests (see `ofScript`), are in its group, at their places in it.
        | Some file, None -> { test with Module = file.DocumentedModule.Shown; Span = originalSpan test.Span }
        | _ -> test
