/// The attributes a host names in its manifest's `entries`, in place of `@entry`, and what is wrong with a program's defs
/// marked with them (#4339).
module Nanyx.Compiler.Tests.Features.Hosts.HostEntries

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The files of a host, `acme.loop.host`, whose manifest declares `entries`, and whose `run` takes `parameter`.
let private hostWith (entries: string) (parameter: string) =
    [ "host/acme.loop.host.nyxp",
      $"package = (name = \"acme.loop.host\", version = \"0.1.0\", host = (root = \"loop.host\", prelude = \"loop.prelude\"{entries}))\n"
      "host/loop.host.nyx",
      $"export module loop.host\n\nimport nanyx/host\nimport loop.log as (Log)\n\nexport type App(m) = {parameter}\n\n"
      + "export def run: [HostRuntime] App(m) -> () = { app -> () }\n"
      "host/loop.prelude.nyx", "export module loop.prelude\n\nexport loop.log (Log)\n"
      "host/loop.log.nyx", "export module loop.log\n\nexport context Log = (line: string -> ())\n" ]

/// The host the tests run under: a model, an update of it and a view of it, and perhaps what is done as it ends.
let private host =
    hostWith
        ", entries = (model = #one, update = #one, view = #one, finish = #optional)"
        "(model: m, update: ([Log] m -> m), view: (m -> string), finish?: ([Log] () -> ()))"

/// An app under the host, whose source files are `files`.
let private appOf (host: (string * string) list) (files: (string * string) list) =
    new TempPackage(
        host
        @ [ "app/app.nyxp", "(package = (name = \"app\", version = \"0.1.0\", sources = [\"src/*.nyx\"]), host = (package = \"acme.loop.host\", from = #path(\"../host\")))\n" ]
        @ (files |> List.map (fun (name, text) -> $"app/src/{name}", text)))

let private found (package: TempPackage) = okOf (Package.findIn (SeededPackages.user ()) (package.Path "app"))

/// The full path of the file at `relative` in `package`, as the compiler gives it: with one kind of slash on Windows too.
let private pathIn (package: TempPackage) (relative: string) = Path.GetFullPath(package.Path relative)

/// Each diagnostic of the build of an app whose source files are `files`: its code, the line it is at, as `file: text`,
/// and its message.
let private reportedUnder (host: (string * string) list) (files: (string * string) list) =
    use package = appOf host files
    (Package.build (found package)).Diagnostics
    |> List.map (fun diagnostic ->
        let span = spanOf diagnostic
        diagnostic.Code, $"{Path.GetFileName span.File}: {textAt (File.ReadAllText span.File) span}", diagnostic.Message)

let private reported files = reportedUnder host files

/// A model whose type its module keeps to itself, and an update with no type, which logs.
let private state = "state.nyx", "module state\n\ntype State = private (count: int)\n\n@model\ndef start: State = (count = 1)\n"

let private step = "step.nyx", "module step\n\n@update\ndef step = { state ->\n  line(\"step\")\n  state\n}\n"

let private draw = "draw.nyx", "module draw\n\n@view\ndef draw = { state -> \"drawn\" }\n"

[<Fact>]
let ``Parts in different modules, none exported, are a program, built from a root of the compiler's making`` () =
    use package = appOf host [ state; step; draw ]
    let app = found package
    let build = Package.build app
    Assert.Empty(build.Diagnostics)
    Assert.Equal(Some(pathIn package "app/__entry.nyx"), app.Entry)
    Assert.True((Package.entryResult build).Value.Typed.IsSome)

[<Fact>]
let ``Parts in one module are a program`` () =
    Assert.Empty(reported [ "main.nyx", "module main\n\n@model\ndef start = 1\n\n@view\ndef draw = { count -> \"{count}\" }\n\n@update\ndef step = { count -> count + 1 }\n" ])

[<Fact>]
let ``A part in a module block is the block's def, whatever else has its name`` () =
    let host = hostWith ", entries = (model = #one, view = #one)" "(model: m, view: (m -> string))"
    let blockDraw = "draw.nyx", "module draw\n\ndef draw = 1\n\nmodule inner =\n  @view\n  def draw = { state -> \"drawn\" }\n"
    Assert.Empty(reportedUnder host [ state; blockDraw ])

[<Fact>]
let ``An edit that moves a part's attribute leaves the other modules' checks to be reused`` () =
    use package = appOf host [ state; step; draw ]
    let checks = System.Collections.Concurrent.ConcurrentQueue<string>()
    let listener =
        { new CompileListener with
            member _.FileStarted _ = ()
            member _.ModuleStarted key = checks.Enqueue(Path.GetFileName key)
            member _.ModuleFinished(_, _) = ()
            member _.ModuleReused _ = () }
    let checked () =
        checks.Clear()
        Assert.Empty((Package.buildReporting listener (found package)).Diagnostics)
        checks |> Seq.filter (fun name -> List.contains name [ "state.nyx"; "step.nyx"; "draw.nyx" ]) |> Seq.sort |> List.ofSeq
    Assert.Equal<string list>([ "draw.nyx"; "state.nyx"; "step.nyx" ], checked ())
    let path = package.Path "app/src/state.nyx"
    File.WriteAllText(path, (File.ReadAllText path).Replace("@model", "-- Where the app starts.\n@model"))
    Assert.Equal<string list>([ "state.nyx" ], checked ())

[<Fact>]
let ``A file of the package named as the root would be isn't hidden by it`` () =
    use package = appOf host [ state; step; draw ]
    File.WriteAllText(package.Path "app/__entry.nyx", "module mine\n")
    let app = found package
    Assert.Equal(Some(pathIn package "app/__entry2.nyx"), app.Entry)
    Assert.Empty((Package.build app).Diagnostics)

[<Fact>]
let ``A program's own host has no entries`` () =
    let text = "package = (name = \"app\", version = \"0.1.0\")\nhost = (package = \"nanyx.cli.host\", entries = (model = #one))\n"
    match Manifest.check "app.nyxp" text with
    | Result.Error [ error ] ->
        Assert.Equal("entries", textAt text (spanOf error))
        Assert.Contains("entries", error.Message + error.Title)
    | other -> failwith $"Expected one error, got %A{other}"

[<Fact>]
let ``A package that marks nothing has no program, and no error`` () =
    use package = appOf host [ "a.nyx", "module a\n\nexport def one = 1\n" ]
    let build = Package.build (found package)
    Assert.Empty(build.Diagnostics)
    Assert.Equal(None, Package.entryResult build)

[<Fact>]
let ``A part missing is an error where the manifest names the host`` () =
    let code, at, message = Assert.Single(reported [ step; draw ])
    Assert.Equal(DiagnosticCodes.MissingEntryPoint.Code, code)
    Assert.Equal("app.nyxp: (package = \"acme.loop.host\", from = #path(\"../host\"))", at)
    Assert.Equal("The host 'acme.loop.host' runs the defs marked `@model`, `@update` and `@view` together, but none is marked with `@model`", message)

[<Fact>]
let ``A file that doesn't parse isn't said to miss its part`` () =
    let codes = reported [ state; step; "draw.nyx", "module draw\n\n@view\ndef draw = {\n" ] |> List.map (fun (code, _, _) -> code)
    Assert.Equal<string list>([ DiagnosticCodes.SyntaxError.Code ], List.distinct codes)

/// The one problem with reading an app whose source files are `files`.
let private problemWith (files: (string * string) list) =
    use package = appOf host files
    Assert.Single(errorsOf (Package.findIn (SeededPackages.user ()) (package.Path "app")))

[<Fact>]
let ``A second def with one attribute is an error at it, in another file or the same one`` () =
    let other = "other.nyx", "module other\n\n@view\ndef other = { state -> \"\" }\n"
    let message = problemWith [ state; step; draw; other ]
    Assert.Contains("other.nyx:3:1: error NYX0043: A program has one `@view`, but 'src/draw.nyx' and 'src/other.nyx' both mark a def with it: keep one of them", message)
    let twice = "draw.nyx", "module draw\n\n@view\ndef draw = { state -> \"\" }\n\n@view\ndef again = { state -> \"\" }\n"
    Assert.Contains("draw.nyx:6:1: error NYX0043: A program has one `@view`, but 'src/draw.nyx' marks 2 defs with it: keep one of them", problemWith [ state; step; twice ])

[<Fact>]
let ``An attribute the host doesn't have is unknown, and the error lists the host's`` () =
    let code, at, message =
        reported [ state; step; draw; "main.nyx", "module main\n\n@entry\ndef main = { -> () }\n" ]
        |> List.filter (fun (_, at, _) -> at.StartsWith "main.nyx")
        |> Assert.Single
    Assert.Equal(DiagnosticCodes.UnknownAttribute.Code, code)
    Assert.Equal("main.nyx: @entry", at)
    Assert.StartsWith("A definition can have '@model', '@update', '@view', '@finish', '@test'", message)

[<Fact>]
let ``An attribute with an argument is an error at the argument`` () =
    // It is the only error: the root's import of the part, which no source wrote, isn't reported.
    let code, at, _ = Assert.Single(reported [ state; step; "draw.nyx", "module draw\n\n@view(1)\ndef draw = { state -> \"\" }\n" ])
    Assert.Equal(DiagnosticCodes.UnexpectedAttributeArgument.Code, code)
    Assert.Equal("draw.nyx: 1", at)

[<Fact>]
let ``A part that doesn't fit the host is an error at its attribute, with the type the other parts give it`` () =
    use package = appOf host [ state; step; "draw.nyx", "module draw\n\n@view\ndef draw: string -> string = { text -> text }\n" ]
    let build = Package.build (found package)
    let diagnostic = Assert.Single(build.Diagnostics)
    Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, diagnostic.Code)
    Assert.Equal(Some "draw", diagnostic.Subject)
    Assert.Equal((pathIn package "app/src/draw.nyx", 2), ((spanOf diagnostic).File, (spanOf diagnostic).StartLine))
    Assert.Equal("It doesn't fit the def marked `@model`, which the host 'acme.loop.host/loop.host' runs it with\n  expected: State -> string\n  found:    string -> string", diagnostic.Message)
    let at, label = Assert.Single(diagnostic.Related)
    Assert.Equal((pathIn package "app/src/state.nyx", 4, "`@model` is here"), (at.File, at.StartLine, label))
    // There is no program to run, so the error isn't left to run time.
    Assert.False(build.ErrorsDeferred)

/// A host whose `run` takes an update and a view of one type of message.
let private messagesHost = hostWith ", entries = (update = #one, view = #one)" "(update: ([Log] (string, m) -> string), view: (string -> list(m)))"

[<Fact>]
let ``Parts that disagree on a type the host gives them in common are told so, and where the other is`` () =
    let step = "step.nyx", "module step\n\n@update\ndef step = { (text, message) ->\n  match message\n    | #clear -> \"\"\n    | #keep -> text\n}\n"
    let view (messages: string) = "draw.nyx", $"module draw\n\n@view\ndef draw = {{ text -> [{messages}] }}\n"
    Assert.Empty(reportedUnder messagesHost [ step; view "#clear, #keep" ])
    let code, at, message = Assert.Single(reportedUnder messagesHost [ step; view "#clera" ])
    Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, code)
    Assert.Equal("draw.nyx: @view", at)
    Assert.StartsWith("It doesn't fit the def marked `@update`, which the host 'acme.loop.host/loop.host' runs it with\n", message)

[<Fact>]
let ``Two types of one name are told apart`` () =
    let step = "step.nyx", "module step\n\ntype Msg = #clear | #keep\n\n@update\ndef step: string, Msg -> string = { text, message -> text }\n"
    let view = "draw.nyx", "module draw\n\ntype Msg = #clear | #close\n\n@view\ndef draw: string -> list(Msg) = { text -> [#clear] }\n"
    let _, _, message = Assert.Single(reportedUnder messagesHost [ step; view ])
    Assert.EndsWith("\n  the two 'Msg' are different types: the one expected is `#clear | #keep`, and the one found is `#clear | #close`", message)
    let nominal (name: string, text: string) = name, text.Replace("type Msg = #clear | #keep", "export type Msg = private (int)").Replace("type Msg = #clear | #close", "export type Msg = private (int)").Replace("[#clear]", "[]")
    let _, _, message = Assert.Single(reportedUnder messagesHost [ nominal step; nominal view ])
    Assert.EndsWith("\n  the two 'Msg' are different types: the one expected is defined in 'step.nyx', and the one found is defined in 'draw.nyx'", message)

[<Fact>]
let ``A part that requires a context the host doesn't give it is an error at its attribute, which names the context`` () =
    let code, at, message = Assert.Single(reported [ state; step; "draw.nyx", "module draw\n\n@view\ndef draw = { state ->\n  line(\"draw\")\n  \"\"\n}\n" ])
    Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, code)
    Assert.Equal("draw.nyx: @view", at)
    Assert.EndsWith("it doesn't provide 'Log'", message)

[<Fact>]
let ``An optional part is checked where it is marked`` () =
    let finish (value: string) = "finish.nyx", $"module finish\n\n@finish\ndef finish = {value}\n"
    Assert.Empty(reported [ state; step; draw; finish "{ -> line(\"done\") }" ])
    let _, at, _ = Assert.Single(reported [ state; step; draw; finish "{ (x: string) -> () }" ])
    Assert.Equal("finish.nyx: @finish", at)

[<Fact>]
let ``A host whose run takes other fields than its entries is an error at the first part`` () =
    let host = hostWith ", entries = (model = #one, view = #one)" "(model: m, draw: (m -> string))"
    let code, at, message = Assert.Single(reportedUnder host [ state; draw ])
    Assert.Equal(DiagnosticCodes.EntryDoesNotFitHost.Code, code)
    Assert.Equal("state.nyx: @model", at)
    Assert.StartsWith("With the defs marked `@model` and `@view`, it doesn't fit the host", message)

[<Fact>]
let ``A host with one attribute of its own is passed its def as it is`` () =
    let host = hostWith ", entries = (handler = #one)" "(m -> string)"
    use package = appOf host [ "main.nyx", "module main\n\n@handler\ndef main = { (count: int) -> \"{count}\" }\n" ]
    let app = found package
    Assert.Empty((Package.build app).Diagnostics)
    Assert.Equal(Some(pathIn package "app/src/main.nyx"), app.Entry)

[<Fact>]
let ``In a test build the attributes mark nothing`` () =
    let tested = "draw.nyx", "module draw\n\n@view\ndef draw = { (count: int) -> \"{count}\" }\n\n@test\ndef `draws` = { assert(draw(1) == \"1\") }\n"
    // A missing part and one that wouldn't fit are the program's, not its tests'.
    use package = appOf host [ state; tested ]
    let build = okOf (Package.testBuild (SeededPackages.user ()) false (found package))
    Assert.Empty(build.Diagnostics)
    Assert.Equal<(string * int) list>([ "draw", 1 ], Package.testModules build)

/// The compile an editor makes of `text`, unsaved, as the app's file `name`.
let private typedAs (package: TempPackage) (name: string) (text: string) =
    let path = pathIn package $"app/src/{name}"
    Package.compileSourceWith (SeededPackages.user ()) Linters.none path (text: string)

[<Fact>]
let ``An editor says of the file it compiles that a part in it doesn't fit those in the other files`` () =
    use package = appOf host [ state; step; draw ]
    let text = "module draw\n\n@view\ndef draw = { state: int -> \"drawn\" }\n"
    let diagnostic = Assert.Single((typedAs package "draw.nyx" text).Diagnostics)
    Assert.Equal((DiagnosticCodes.EntryDoesNotFitHost.Code, "@view"), (diagnostic.Code, textAt text (spanOf diagnostic)))
    Assert.StartsWith("It doesn't fit the def marked `@model`, which", diagnostic.Message)
    // The files whose parts it is at odds with say nothing of it: each says what is wrong with its own.
    File.WriteAllText(pathIn package "app/src/draw.nyx", text)
    Assert.Empty((typedAs package "state.nyx" (snd state)).Diagnostics)

[<Fact>]
let ``An editor says that a file marks a def with an attribute another file's has`` () =
    use package = appOf host [ state; step; draw; "other.nyx", "module other\n" ]
    let text = "module other\n\n@view\ndef drawn = { state -> \"\" }\n"
    let diagnostic = Assert.Single((typedAs package "other.nyx" text).Diagnostics)
    Assert.Equal((DiagnosticCodes.SeveralEntryPoints.Code, "@view"), (diagnostic.Code, textAt text (spanOf diagnostic)))

[<Fact>]
let ``An editor says in the manifest that a part is missing`` () =
    use package = appOf host [ state; step ]
    let path = pathIn package "app/app.nyxp"
    let diagnostic = Assert.Single((Package.compileManifestFrom (SeededPackages.user ()) path (File.ReadAllText path)).Diagnostics)
    Assert.Equal(DiagnosticCodes.MissingEntryPoint.Code, diagnostic.Code)
    Assert.StartsWith("The host 'acme.loop.host' runs the defs marked", diagnostic.Message)

[<Fact>]
let ``A file's parts are its entry point for live mode, with the contexts they require`` () =
    use package = appOf host [ state; step; draw ]
    let entry (name: string, text: string) = (typedAs package name text).Typed |> Option.bind LiveMode.entryOf |> Option.map _.Contexts
    Assert.Equal(Some [ "Log" ], entry step)
    Assert.Equal(Some [], entry draw)
    Assert.Equal(None, entry ("other.nyx", "module other\n\nexport def one = 1\n"))

[<Fact>]
let ``A def that is a part isn't unused`` () =
    use package = appOf host [ state; step; draw ]
    let unused (name: string, text: string) =
        let path = pathIn package $"app/src/{name}"
        let modules = (okOf (Package.modulesFor (SeededPackages.user ()) path)).Value
        (Compiler.compileSourceIn modules (everyLinter ()) path text).Diagnostics
        |> List.filter (fun diagnostic -> diagnostic.Code = "default/unusedPrivateDefinitions")
        |> List.map (spanOf >> textAt text)
    Assert.Empty(List.collect unused [ state; step; draw ])
    Assert.Equal<string list>([ "spare" ], unused ("draw.nyx", snd draw + "\ndef spare = 1\n"))

/// The compile of a script under the host, whose text is `text` after its `::host`: each diagnostic's code, the text it is
/// at and its message, and whether it has an entry point.
let private script (text: string) =
    use package = appOf host [ "a.nyx", "module a\n" ]
    let path = package.Path "script.nyx"
    let text = "::host acme.loop.host ./host\n\n" + text
    File.WriteAllText(path, text)
    let result = Script.compileFileIn (SeededPackages.user ()) path
    let entry = result.Typed |> Option.bind LiveMode.entryOf
    result.Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, textAt text (spanOf diagnostic), diagnostic.Message), entry

[<Fact>]
let ``A script passes its parts to the host itself`` () =
    let parts = "@model\ndef start = 1\n\n@update\ndef step = { count ->\n  line(\"step\")\n  count + 1\n}\n\n@view\ndef draw = { count -> \"{count}\" }\n"
    let diagnostics, entry = script parts
    Assert.Empty diagnostics
    Assert.Equal(Some [ "Log" ], entry |> Option.map _.Contexts)
    let diagnostics, entry = script (parts + "\n@finish\ndef finish = { -> line(\"done\") }\n")
    Assert.Empty diagnostics
    Assert.True entry.IsSome

[<Fact>]
let ``What is wrong with a script's parts is said at their attributes`` () =
    let at (text: string) = script text |> fst |> List.map (fun (code, at, _) -> code, at)
    let start, step, draw = "@model\ndef start = 1\n", "@update\ndef step = { count -> count + 1 }\n", "@view\ndef draw = { count -> \"{count}\" }\n"
    Assert.Equal<(string * string) list>([ DiagnosticCodes.MissingEntryPoint.Code, "@update" ], at (step + draw))
    Assert.Equal<(string * string) list>([ DiagnosticCodes.SeveralEntryPoints.Code, "@view" ], at (start + step + draw + draw.Replace("draw", "again")))
    Assert.Equal<(string * string) list>([ DiagnosticCodes.EntryDoesNotFitHost.Code, "@view" ], at (start + step + "@view\ndef draw = { text -> text ++ \"\" }\n"))
    // Of the parts at odds, the one that is at odds with the most of the others is the one that doesn't fit.
    let text = "@model\ndef start = \"\"\n"
    Assert.Equal<(string * string) list>([ DiagnosticCodes.EntryDoesNotFitHost.Code, "@model" ], at (text + step + "@view\ndef draw: int -> string = { count -> \"{count}\" }\n"))
    Assert.Equal<(string * string) list>([ DiagnosticCodes.EntryDoesNotFitHost.Code, "@update" ], at (text + step + draw))

/// The one problem with the manifest of a host whose `entries` is `entries`: its message, and the text it is at.
let private entriesProblem (entries: string) =
    let text = $"package = (name = \"acme.loop.host\", version = \"0.1.0\", host = (root = \"loop.host\", entries = {entries}))\n"
    match Manifest.check "acme.loop.host.nyxp" text with
    | Result.Error [ error ] ->
        Assert.Equal(DiagnosticCodes.InvalidManifestValue.Code, error.Code)
        textAt text (spanOf error), error.Message
    | other -> failwith $"Expected one error, got %A{other}"

[<Theory>]
[<InlineData("test")>]
[<InlineData("component")>]
[<InlineData("import")>]
[<InlineData("allow")>]
let ``A host can't name an attribute the compiler has a meaning for`` (name: string) =
    let at, message = entriesProblem $"({name} = #one)"
    Assert.Equal(name, at)
    Assert.StartsWith($"A host can't name `@{name}` among its `entries`", message)

[<Fact>]
let ``Each of a host's entries is #one or #optional, and one of them is #one`` () =
    let at, message = entriesProblem "(model = #many)"
    Assert.Equal("#many", at)
    Assert.StartsWith("How many defs `@model` marks must be `#one`, one def, or `#optional`, one that may be left out", message)
    Assert.StartsWith("A host's `entries` must have an attribute that is `#one`", entriesProblem "(model = #optional)" |> snd)
    Assert.StartsWith("A host's `entries` must be a record of the attributes", entriesProblem "[\"model\"]" |> snd)

[<Fact>]
let ``A host names its attributes in order, and has @entry when it names none`` () =
    let entriesOf (entries: string) =
        let text = $"package = (name = \"acme.loop.host\", version = \"0.1.0\", host = (root = \"loop.host\"{entries}))\n"
        (okOf (Manifest.check "acme.loop.host.nyxp" text)).Declares.Value.Entries |> List.map (fun entry -> entry.Name, entry.Optional)
    Assert.Equal<(string * bool) list>([ "entry", false ], entriesOf "")
    Assert.Equal<(string * bool) list>([ "view", false; "model", true ], entriesOf ", entries = (view = #one, model = #optional)")
