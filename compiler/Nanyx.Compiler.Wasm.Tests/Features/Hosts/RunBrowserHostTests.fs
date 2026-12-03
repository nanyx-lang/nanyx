/// The browser host, `nanyx.browser.host` (#3682): `nanyx build` writes the module and the runner, and the host's `run`
/// loops, giving the page each view and calling `update` with the message of each handler the page says fired. The
/// loop is run here against a page of the test's own, which gives the module the host's imports, `nanyx:browser`, as the
/// runner's worker does.
module TranspilerWasmTests.Features.Hosts.RunBrowserHost

open System
open System.IO
open System.Text
open Xunit
open Wasmtime
open NyxCompiler
open TranspilerWasmTestHelpers

/// `main` built under the browser host by `nanyx build`, as the package `app` in `directory`: the directory it wrote.
let private build (directory: TempDirectory) (main: string) =
    directory.Write
        "app/app.nyxp"
        $"""(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]), host = (package = "nanyx.browser.host", from = #version("{Toolchain.version}")))
"""
    directory.Write "app/src/main.nyx" main
    let built = nanyxIn (Path.Combine(directory.Path, "app")) [ "build" ]
    Assert.True((0 = built.ExitCode), built.StandardOutput + built.StandardError)
    Path.Combine(directory.Path, "app", "out")

/// Runs the module `app.wasm` in `out`, as the runner's worker does, with a page that gives it `events` in turn, each the
/// number of the handler that fired and the event's text, and ends the program when they run out. Gives the views the
/// program rendered, as the JSON the page reads: one before the first event, and one after each.
let private runWith (events: (int * string) list) (out: string) =
    Nanyx.Runtime.ProgramStack.run <| fun () ->
        use engine = Nanyx.Runtime.ProgramStack.engine id
        use program = Module.FromFile(engine, Path.Combine(out, "app.wasm"))
        use linker = new Linker(engine)
        use store = new Store(engine)
        store.SetWasiConfiguration(WasiConfiguration())
        linker.DefineWasi()
        let views = ResizeArray<string>()
        let mutable pending = events
        let mutable text = ""
        let browser = "nanyx:browser"
        linker.DefineFunction(
            browser,
            "render",
            CallerAction<int, int>(fun caller address length ->
                views.Add(Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 address, length))))
        )
        linker.DefineFunction(
            browser,
            "nextEvent",
            Func<int>(fun () ->
                match pending with
                | (number, eventText) :: rest ->
                    pending <- rest
                    text <- eventText
                    number
                | [] -> raise (InvalidOperationException "The page has no more events"))
        )
        linker.DefineFunction(browser, "eventTextLength", Func<int>(fun () -> Encoding.UTF8.GetByteCount text))
        linker.DefineFunction(
            browser,
            "takeEventText",
            CallerAction<int>(fun caller address ->
                let bytes = Encoding.UTF8.GetBytes text
                bytes.CopyTo((caller.GetMemory "memory").GetSpan(int64 address, bytes.Length)))
        )
        linker.DefineFunction(browser, "randomBits", Func<int64>(fun () -> 4L))
        linker.DefineFunction(browser, "now", Func<int64>(fun () -> 0L))
        linker.DefineFunction(browser, "ticks", Func<int64>(fun () -> 0L))
        linker.DefineFunction(browser, "sleep", Action<int>(ignore))
        let start = linker.Instantiate(store, program).GetAction "__nanyx_start"
        let ended = Assert.ThrowsAny<WasmtimeException>(fun () -> start.Invoke())
        Assert.Empty(pending)
        Assert.Contains("The page has no more events", ended.ToString())
        List.ofSeq views

let private counter =
    """module main

type Msg = #increment | #decrement

def update: int, Msg -> int = { count, msg ->
  match msg
    | #increment -> count + 1
    | #decrement -> count - 1
}

def view: int -> Html(Msg) = { count ->
  div([], [
    button([onClick(#decrement)], [text("-")])
    text("{count}")
    button([onClick(#increment)], [text("+")])
  ])
}

@entry
def main = (init = 0, update = update, view = view)
"""

/// The counter's view of `count`, as the page reads it.
let private counterView (count: int) =
    $"""["div",[],[],"",null,[],[["button",[],[],"",null,[["click",0]],["-"]],"{count}",["button",[],[],"",null,[["click",1]],["+"]]]]"""

[<Fact>]
let ``nanyx build writes the module with its start exported, and the runner, which reads program.json for its name`` () =
    use directory = new TempDirectory()
    let out = build directory counter
    for file in [ "app.wasm"; "index.html"; "nanyx-page.js"; "nanyx-worker.js" ] do
        Assert.True(File.Exists(Path.Combine(out, file)), file)
    Assert.Equal("""{"module":"app.wasm"}""" + "\n", File.ReadAllText(Path.Combine(out, "program.json")))
    use engine = new Engine()
    use program = Module.FromFile(engine, Path.Combine(out, "app.wasm"))
    Assert.Contains("__nanyx_start", program.Exports |> Seq.map _.Name)

[<Fact>]
let ``The host gives the page the first view, then a view after each message, and redraws for a handler it doesn't have`` () =
    use directory = new TempDirectory()
    let views = build directory counter |> runWith [ 1, ""; 1, ""; 0, ""; 7, "" ]
    Assert.Equal<string list>([ counterView 0; counterView 1; counterView 2; counterView 1; counterView 1 ], views)

[<Fact>]
let ``An input's text comes to its handler, and a view's properties, flags, styles and key are given to the page, escaped`` () =
    use directory = new TempDirectory()
    let main =
        """module main

def view: string -> Html(#typed(string)) = { name ->
  div([], [
    input([value(name), onInput({ text -> #typed(text) })])
    p([key("greeting"), class("big"), style("color", "red"), style("margin", "0"), disabled(true), checked(false)], [
      text("Hello, {name}")
    ])
  ])
}

def update: string, #typed(string) -> string = { _, msg ->
  match msg
    | #typed(text) -> text
}

@entry
def main = (init = "", update = update, view = view)
"""
    let views = build directory main |> runWith [ 0, "Ada \"the\" \\ first" ]
    let viewOf (name: string) =
        $"""["div",[],[],"",null,[],[["input",[["value","{name}"]],[],"",null,[["input",0]],[]],["p",[["class","big"]],["disabled"],"color: red; margin: 0","greeting",[],["Hello, {name}"]]]]"""
    Assert.Equal<string list>([ viewOf ""; viewOf """Ada \"the\" \\ first""" ], views)
