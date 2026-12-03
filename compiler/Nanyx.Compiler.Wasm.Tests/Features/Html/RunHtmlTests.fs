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
            """def view: Html(()) = p([title("say \"hi\" & <go>")], [text("1 < 2 & 3 > 2, \"quoted\"")])

println(Html.toString(view))
"""
    Assert.Equal("""<p title="say &quot;hi&quot; &amp; &lt;go&gt;">1 &lt; 2 &amp; 3 &gt; 2, "quoted"</p>""" + "\n", output)

[<Fact>]
let ``Html.toString writes a flag that is there as its name, and leaves out one that isn't`` () =
    let output =
        printed
            """def view: Html(()) = div([], [
  input([inputType("checkbox"), checked(true), disabled(false)])
  button([disabled(true)], [text("Go")])
])

println(Html.toString(view))
"""
    Assert.Equal("""<div><input type="checkbox" checked><button disabled>Go</button></div>""" + "\n", output)

[<Fact>]
let ``Html.toString writes the styles together, after the other properties, in order`` () =
    let output =
        printed
            """def view: Html(()) = span([style("color", "red"), class("note"), style("font-family", "\"Fira Code\"")], [])

println(Html.toString(view))
"""
    Assert.Equal("""<span class="note" style="color: red; font-family: &quot;Fira Code&quot;"></span>""" + "\n", output)

[<Fact>]
let ``Html.toString writes a void element with no end tag and no children`` () =
    let output =
        printed
            """def view: Html(()) = div([], [
  img([src("a.png"), alt("A")])
  br([])
  element("hr", [], [text("dropped")])
  element("article", [], [text("kept")])
])

println(Html.toString(view))
"""
    Assert.Equal("""<div><img src="a.png" alt="A"><br><hr><article>kept</article></div>""" + "\n", output)

[<Fact>]
let ``Html.toString leaves out handlers and keys`` () =
    let output =
        printed
            """type Msg = #add | #typed(string)

def view: Html(Msg) = ul([], [
  li([key("milk"), onClick(#add)], [text("Milk")])
  li([key("eggs")], [input([value("x"), onInput({ t -> #typed(t) })])])
])

println(Html.toString(view))
"""
    Assert.Equal("""<ul><li>Milk</li><li><input value="x"></li></ul>""" + "\n", output)

[<Fact>]
let ``Html.map turns the messages a view's handlers give, and keeps the rest`` () =
    let output =
        printed
            """type Msg = #add | #typed(string)

type Outer = #todo(int, Msg)

def view: Html(Msg) = div([class("todo")], [
  button([onClick(#add)], [text("Add")])
  input([onInput({ t -> #typed(t) })])
])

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
