/// `nanyx.html` (#3681): views as values, which `Html.toString` writes as HTML and `Html.map` turns the messages of.
module TranspilerWasmTests.Features.Html.RunHtml

open System.IO
open Xunit
open TranspilerWasmTestHelpers

/// What `nanyx run` prints for `body`, a script that installs `nanyx.html` and imports both of its modules.
let private printed (body: string) =
    use directory = new TempDirectory()
    let source =
        $"""::install nanyx.html

import (
  nanyx.html/attribute
  nanyx.html/html
)

{body}"""
    File.WriteAllText(Path.Combine(directory.Path, "main.nyx"), source.ReplaceLineEndings "\n")
    let outcome = nanyxIn directory.Path [ "run"; "--check-memory"; "main.nyx" ]
    Assert.True((outcome.ExitCode = 0), outcome.StandardError + outcome.StandardOutput)
    outcome.StandardOutput.ReplaceLineEndings "\n"

[<Fact>]
let ``Html.toString escapes text and property values`` () =
    let output =
        printed
            """def view: Html(()) = p([title("say \"hi\" & <go>")]) { text("1 < 2 & 3 > 2, \"quoted\"") }

println(Html.toString(view))
"""
    Assert.Equal("""<p title="say &quot;hi&quot; &amp; &lt;go&gt;">1 &lt; 2 &amp; 3 &gt; 2, "quoted"</p>""" + "\n", output)

[<Fact>]
let ``Html.toString writes a flag that is there as its name, and leaves out one that isn't`` () =
    let output =
        printed
            """def view: Html(()) = div([]) {
  input([inputType("checkbox"), checked(true), disabled(false)])
  button([disabled(true)]) { text("Go") }
}

println(Html.toString(view))
"""
    Assert.Equal("""<div><input type="checkbox" checked><button disabled>Go</button></div>""" + "\n", output)

[<Fact>]
let ``Html.toString writes the styles together, after the other properties, in order`` () =
    let output =
        printed
            """def view: Html(()) = span([style("color", "red"), class("note"), style("font-family", "\"Fira Code\"")]) { }

println(Html.toString(view))
"""
    Assert.Equal("""<span class="note" style="color: red; font-family: &quot;Fira Code&quot;"></span>""" + "\n", output)

[<Fact>]
let ``Html.toString writes a void element with no end tag and no children`` () =
    let output =
        printed
            """def view: Html(()) = div([]) {
  img([src("a.png"), alt("A")])
  br([])
  element("hr", [], [text("dropped")])
  element("article", [], [text("kept")])
}

println(Html.toString(view))
"""
    Assert.Equal("""<div><img src="a.png" alt="A"><br><hr><article>kept</article></div>""" + "\n", output)

[<Fact>]
let ``Html.toString leaves out handlers and keys`` () =
    let output =
        printed
            """type Msg = #add | #typed(string)

def view: Html(Msg) = ul([]) {
  li([key("milk"), onClick(#add)]) { text("Milk") }
  li([key("eggs")]) { input([value("x"), onInput({ t -> #typed(t) })]) }
}

println(Html.toString(view))
"""
    Assert.Equal("""<ul><li>Milk</li><li><input value="x"></li></ul>""" + "\n", output)

[<Fact>]
let ``Html.map turns the messages a view's handlers give, and keeps the rest`` () =
    let output =
        printed
            """type Msg = #add | #typed(string)

type Outer = #todo(int, Msg)

def view: Html(Msg) = div([class("todo")]) {
  button([onClick(#add)]) { text("Add") }
  input([onInput({ t -> #typed(t) })])
}

def outer: Html(Outer) = Html.map(view, { msg -> #todo(7, msg) })

def messages: Html(Outer) -> list(Outer) = { html ->
  match html
    | #text(_) -> []
    | #element(_, attributes, children) ->
      def own = attributes \filterMap { attribute ->
        match attribute
          | #onClick(message) -> #some(message)
          | #onInput(toMessage) -> #some(toMessage("milk"))
          | _ -> #skip
      }
      own ++ (children \flatMap(messages))
}

println(messages(outer))
println(Html.toString(outer) == Html.toString(view))
"""
    Assert.Equal("[#todo(7, #add), #todo(7, #typed(milk))]\ntrue\n", output)

[<Fact>]
let ``Key.fromName reads the name the browser gives a key, and Html.map turns a key handler's message`` () =
    let output =
        printed
            """import nanyx.html/key as (Key)

println([" ", "Enter", "Escape", "Tab", "Backspace", "Delete", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"] \map(Key.fromName))
println(["q", "Q", "é", "🙂", "Shift", "F5", "PageDown", ""] \map(Key.fromName))

def view: Html(#pressed(Key) | #released(Key)) = div([onKeyDown({ key -> #pressed(key) }), onKeyUp({ key -> #released(key) })]) { }

def outer: Html(#game(#pressed(Key) | #released(Key))) = Html.map(view, { msg -> #game(msg) })

match outer
  | #element(_, attributes, _) ->
    for attributes | attribute ->
      match attribute
        | #onKeyDown(toMessage) -> println(toMessage(#arrowUp))
        | #onKeyUp(toMessage) -> println(toMessage(#space))
        | _ -> ()
  | #text(_) -> ()

println(Html.toString(outer))
"""
    Assert.Equal(
        "[#space, #enter, #escape, #tab, #backspace, #delete, #arrowUp, #arrowDown, #arrowLeft, #arrowRight]\n"
        + "[#character(q), #character(Q), #character(é), #character(🙂), #other(Shift), #other(F5), #other(PageDown), #other()]\n"
        + "#game(#pressed(#arrowUp))\n#game(#released(#space))\n<div></div>\n",
        output
    )

[<Fact>]
let ``Html.toString writes a lazy part as its render makes it, and Html.map turns its messages, keeping its key`` () =
    let output =
        printed
            """type Msg = #add

def part: Html(Msg) = lazy(key = "walls-1", render = { ul([]) { li([onClick(#add)]) { text("wall") } } })

def outer: Html(#room(Msg)) = Html.map(part, { msg -> #room(msg) })

println(
  Html.toString(
    div([]) {
      part
      text("!")
    }
  )
)

match outer
  | #lazy(key, render) ->
    match render()
      | #element(_, _, [#element(_, [#onClick(message)], _)]) -> println("{key} {message}")
      | _ -> println("?")
  | _ -> println("not lazy")
"""
    Assert.Equal("<div><ul><li>wall</li></ul>!</div>\nwalls-1 #room(#add)\n", output)

[<Fact>]
let ``Html.map turns the messages of pointer handlers, and Html.toString leaves them out`` () =
    let output =
        printed
            """def pad: Html(#walk | #stop) = button([onPointerDown(#walk), onPointerUp(#stop)]) { text("go") }

def outer: Html(#pad(#walk | #stop)) = Html.map(pad, { msg -> #pad(msg) })

match outer
  | #element(_, attributes, _) ->
    for attributes | attribute ->
      match attribute
        | #onPointerDown(message) -> println(message)
        | #onPointerUp(message) -> println(message)
        | _ -> ()
  | _ -> ()

println(Html.toString(outer))
"""
    Assert.Equal("#pad(#walk)\n#pad(#stop)\n<button>go</button>\n", output)
