module Nanyx.Compiler.Tests.Features.Linters.DuplicateItems

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// Two equal constants in a set literal, or two equal constant keys in a map literal, are an error with a fix that
// removes one of them (#2760).

/// What `default/duplicateItems` reports for `source`, compiled with every linter on: each message with the text it is
/// reported at, and the text its fix gives. The module must type-check, or no linter would run.
let private reported (source: string) =
    let source = source.ReplaceLineEndings "\n"
    let result = Compiler.compileWith (everyLinter ()) source
    let otherErrors = result.Diagnostics |> List.filter (fun diagnostic -> Diagnostics.isError diagnostic && not (diagnostic.Code.StartsWith "default/"))
    Assert.True(result.TypeChecked && otherErrors.IsEmpty, sprintf "%A" result.Diagnostics)
    result.Diagnostics
    |> List.filter (fun diagnostic -> diagnostic.Code = "default/duplicateItems")
    |> List.map (fun diagnostic ->
        Assert.Equal(Severity.Error, diagnostic.Severity)
        let span = diagnostic.Span.Value
        let fix = Assert.Single diagnostic.Fixes
        let edit = Assert.Single fix.Edits
        let fixedText = source.Substring(0, edit.Span.Start) + edit.NewText + source.Substring edit.Span.End
        diagnostic.Message, source.Substring(span.Start, span.End - span.Start), fixedText.ReplaceLineEndings "\n")

let private fileFlags =
    """
type FileFlag = #read | #write | #append

def readFile: (string, options: Set(FileFlag) = []) -> string = { file, options -> file }

"""

[<Fact>]
let ``A tag written twice in a set literal is reported at the second, and its fix removes it`` () =
    let source = fileFlags + """def contents = readFile("a.txt", options = [#append, #read, #append])"""
    Assert.Equal<(string * string * string) list>(
        [ "`#append` is in this set already, and a set holds it once",
          "#append",
          (fileFlags + """def contents = readFile("a.txt", options = [#append, #read])""").ReplaceLineEndings "\n" ],
        reported source)

[<Fact>]
let ``A string and a number written twice in sets are reported`` () =
    let source =
        """
def names: Set(string) = ["ada", "bob", "ada"]

def sizes: Set(int) = [1, 2, 1]
"""
    let withoutSecondName =
        """
def names: Set(string) = ["ada", "bob"]

def sizes: Set(int) = [1, 2, 1]
"""
    let withoutSecondSize =
        """
def names: Set(string) = ["ada", "bob", "ada"]

def sizes: Set(int) = [1, 2]
"""
    Assert.Equal<(string * string * string) list>(
        [ "`\"ada\"` is in this set already, and a set holds it once", "\"ada\"", withoutSecondName.ReplaceLineEndings "\n"
          "`1` is in this set already, and a set holds it once", "1", withoutSecondSize.ReplaceLineEndings "\n" ],
        reported source)

[<Fact>]
let ``A tag with an equal constant payload is reported, and one with another payload is not`` () =
    let source = """def sizes: Set(#small(int) | #large(int)) = [#small(1), #small(2), #large(1), #small(1)]"""
    Assert.Equal<(string * string * string) list>(
        [ "`#small(1)` is in this set already, and a set holds it once",
          "#small(1)",
          """def sizes: Set(#small(int) | #large(int)) = [#small(1), #small(2), #large(1)]""" ],
        reported source)

[<Fact>]
let ``Items that aren't constants are not compared`` () =
    Assert.Empty(reported """def pair: int -> Set(int) = { x -> [x, x] }""")

[<Fact>]
let ``A list literal may repeat its items`` () =
    Assert.Empty(reported """def flags: list(#read | #write) = [#read, #read]""")

[<Fact>]
let ``A key written twice in a map literal is reported, and its fix removes the entry it replaces`` () =
    let source = """def ages: Map(string, int) = ["ada" => 36, "bob" => 40, "ada" => 37]"""
    Assert.Equal<(string * string * string) list>(
        [ "The key `\"ada\"` is in this map already: this entry replaces the one before it",
          "\"ada\"",
          """def ages: Map(string, int) = ["bob" => 40, "ada" => 37]""" ],
        reported source)

[<Fact>]
let ``A set literal written over several lines loses the line of the item its fix removes`` () =
    let source =
        """
def flags: Set(#read | #write) = [
  #read
  #write
  #read
]
"""
    let fixedText =
        """
def flags: Set(#read | #write) = [
  #read
  #write
]
"""
    Assert.Equal<(string * string * string) list>(
        [ "`#read` is in this set already, and a set holds it once", "#read", fixedText.ReplaceLineEndings "\n" ],
        reported source)

[<Fact>]
let ``Items on either side of a spread are compared`` () =
    let source = """def sizes: list(int) -> Set(int) = { more -> [1, ...more, 1] }"""
    Assert.Equal<(string * string * string) list>(
        [ "`1` is in this set already, and a set holds it once",
          "1",
          """def sizes: list(int) -> Set(int) = { more -> [1, ...more] }""" ],
        reported source)
