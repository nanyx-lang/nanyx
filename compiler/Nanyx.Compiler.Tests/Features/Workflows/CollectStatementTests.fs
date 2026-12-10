module Nanyx.Compiler.Tests.Features.CollectStatements

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A context's member marked `@customKeywordType(#collect)`, as the prelude's `Emit`'s `emit` is, collects the
// statements of a lambda given its context whose value isn't `()` (#4081): `list.build { 1; 2 }` is `[1, 2]`.

[<Fact>]
let ``A builder's block collects its statements, the last one too`` () =
    let source =
        normalized """def xs = list.build {
  1
  2
}

def s = string.build {
  "a"
  "b"
}
"""
    let typed = compileClean source
    Assert.Equal("list(int)", typeIn typed "xs")
    Assert.Equal("string", typeIn typed "s")

[<Fact>]
let ``A statement of type () is not collected, and an emit beside collected statements is one`` () =
    let source =
        normalized """def xs: [Console] () -> list(string) = { () ->
  list.build {
    println("first")
    "a"
    emit("b")
  }
}
"""
    Assert.Equal("() -> list(string)", asciiTypeIn (compileClean source) "xs")

[<Fact>]
let ``The statements of a loop's body and of an if's and a match's branches are collected`` () =
    let source =
        normalized """def xs: bool, int -> list(string) = { show, n ->
  list.build {
    for ["a", "b"] | x -> x
    if show then "shown"
    match n
      | 0 -> "zero"
      | _ -> "other"
  }
}
"""
    Assert.Equal("bool, int -> list(string)", asciiTypeIn (compileClean source) "xs")

[<Fact>]
let ``A lambda given a builder's function collects what it is given for`` () =
    let source = normalized "def odd = [1, 2, 3] \\list.select { x -> if x % 2 == 1 then x * 10 }\n"
    Assert.Equal("list(int)", typeIn (compileClean source) "odd")

[<Fact>]
let ``A statement of a type variable the signature writes is collected`` () =
    let source = normalized "def twice: a -> list(a) = { x ->\n  list.build {\n    x\n    x\n  }\n}\n"
    Assert.Equal("a -> list(a)", typeIn (compileClean source) "twice")

[<Fact>]
let ``A lambda in a builder's block whose type requires no Emit is not collected`` () =
    let source =
        normalized """def xs = list.build {
  def f = { n ->
    n + 1
    "not collected"
  }
  f(1)
}
"""
    Assert.Equal("list(string)", typeIn (compileClean source) "xs")

[<Fact>]
let ``A collected statement of the wrong type is a mismatch at the statement`` () =
    let source = normalized "def s = string.build {\n  \"a\"\n  1.5\n}\n"
    let code, _, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Equal("1.5", text)

[<Fact>]
let ``A statement whose type nothing has settled is NYX0340 at the statement`` () =
    let source =
        normalized """def run = { f ->
  list.build {
    1
    f()
  }
}
"""
    let code, message, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.UncollectableStatement.Code, code)
    Assert.Equal("f()", text)
    Assert.Equal(
        "This block collects each statement whose value is not `()` with 'emit', but nothing says yet what this one's type is: write `emit(...)` to collect it, or give it a type",
        message
    )

[<Fact>]
let ``Another context's member of the same name doesn't collect`` () =
    let source =
        normalized """context Sink(a) = (emit: a -> ())

def run: [c] ([c, Sink(int)] () -> ()) -> () = { block ->
  use Sink(int)(emit = { _ -> () }) in block()
}

def main: () -> () = { () ->
  run({
    emit(1)
    ()
  })
}
"""
    compileClean source |> ignore
    let collected = Compiler.compile (source.Replace("emit(1)\n    ()", "1"))
    Assert.Contains(collected.Diagnostics, fun diagnostic -> diagnostic.Code = DiagnosticCodes.TypeMismatch.Code)

[<Fact>]
let ``A context of one's own collects through its #collect member`` () =
    let source =
        normalized """context Lines = (
  @customKeywordType(#collect)
  line: string -> ()
)

def lines: [c] ([c, Lines] () -> ()) -> list(string) = { block ->
  list.build {
    use Lines(line = { l -> emit(l) }) in block()
  }
}

def two = lines({
  "a"
  "b"
})
"""
    Assert.Equal("list(string)", typeIn (compileClean source) "two")

[<Theory>]
[<InlineData("int")>]
[<InlineData("int -> int")>]
[<InlineData("(int, int) -> ()")>]
[<InlineData("() -> ()")>]
let ``A #collect member whose type isn't a -> () is NYX0046 at the attribute`` (memberType: string) =
    let source = $"context C = (\n  @customKeywordType(#collect)\n  add: {memberType}\n)"
    let diagnostic = (Compiler.compile source).Diagnostics |> List.exactlyOne
    Assert.Equal(DiagnosticCodes.KeywordMemberType.Code, diagnostic.Code)
    Assert.Equal(
        "'add' is a `#collect` keyword, which is given each statement it collects and gives `()` in its place, so its type must be of the form `a -> ()`",
        diagnostic.Message
    )
    Assert.Equal(16, diagnostic.Span.Value.Start)

[<Fact>]
let ``A def whose signature requires Emit collects its body, and so does one that calls it`` () =
    let source =
        normalized """def banner: [Emit(string)] () -> () = { () ->
  "title"
  "hint"
}

def page: [Emit(string)] () -> () = { () ->
  banner()
  "footer"
}

def items = list.build { page() }
"""
    Assert.Equal("list(string)", typeIn (compileClean source) "items")

[<Fact>]
let ``A def whose signature requires no #collect context doesn't collect its body`` () =
    let code, _, text = onlyDiagnostic (normalized "def f: [Console] () -> () = { () ->\n  println(\"x\")\n  1\n}\n")
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.EndsWith("\n  1", text)
