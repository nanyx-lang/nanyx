/// The examples in doc comments: the code of a block fenced ```nanyx in a doc comment is formatted as a file is,
/// indented as its fence is, and a block that doesn't parse is left as it is (see `DocExamples`).
module Nanyx.Formatter.Tests.DocExampleTests

open Xunit
open Nanyx.Formatter
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``The code of a test block in a doc comment is formatted as a file is`` () =
    formatsTo
        """--| Doubles `n`.

  ```nanyx test
  def none: list(int) = []
  assert(list.map([1, 2], { x -> double(x) }) == [2, 4])
  ```
def double = { n -> n * 2 }"""
        """--| Doubles `n`.

  ```nanyx test
  def none:list(int)=[]
  assert(list.map([1,2],{ x->double(x) }) == [2, 4])
  ```
def double = { n -> n * 2 }"""

[<Fact>]
let ``A fragment and a plain block are formatted, and one that doesn't parse is left as it is`` () =
    formatsTo
        """--| Doubles `n`.

  ```nanyx fragment
  double(1, 2)
  ```

  ```nanyx
  double([1, 2])
  ```

  ```nanyx fragment
  double(1 +
  ```
def double = { n -> n * 2 }"""
        """--| Doubles `n`.

  ```nanyx fragment
  double(1,2)
  ```

  ```nanyx
  double([1,2])
  ```

  ```nanyx fragment
  double(1 +
  ```
def double = { n -> n * 2 }"""

[<Fact>]
let ``An example keeps its fence's indent, in a doc comment of a field`` () =
    formatsTo
        """type Point = (
  --| Across.

    ```nanyx test
    assert(Point(x = 1, y = 2).x == 1)
    ```
  x: int
  y: int
)"""
        """type Point = (
  --| Across.

    ```nanyx test
    assert(Point(x=1, y=2).x == 1)
    ```
  x: int
  y: int
)"""

[<Fact>]
let ``Formatting a file with an example to format is safe: its comments are compared with their examples formatted`` () =
    let source = "--| One.\n\n  ```nanyx test\n  assert([one,2] == [1, 2])\n  ```\ndef one = 1\n"
    match FormatCommand.formatText Formatter.Options.defaults "one.nyx" source with
    | FormatCommand.Formatted text -> Assert.Contains("  assert([one, 2] == [1, 2])\n", text)
    | other -> failwith $"Expected it formatted, got %A{other}"
