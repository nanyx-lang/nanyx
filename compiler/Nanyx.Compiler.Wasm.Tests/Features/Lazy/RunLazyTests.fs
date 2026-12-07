/// `Lazy(a)`: a pure value worked out the first time it is read, and kept (see "Lazy values" in the docs' work in
/// progress). Each program runs with its memory checked, inlined and not, since `Lazy.value` writes its cell in place.
module TranspilerWasmTests.Features.Lazy.RunLazy

open Xunit
open TranspilerWasmTestHelpers

/// `source` run with its memory checked, with calls inlined and not, each giving `output` and the `dbg` lines `dbg`.
let private runsBothWays (output: string) (dbg: string) (source: string) =
    let source = source.ReplaceLineEndings "\n"
    for inlineCalls in [ true; false ] do
        runSourceWithOptions true inlineCalls "" source |> assertRanWithDbg output dbg

[<Fact>]
let ``Run - a lazy value's function runs at the first read, and never again`` () =
    """
def make = { n -> Lazy.of { dbg(n * 2) } }

@entry
def main = {
  def x = make(21)
  println("made")
  println(Lazy.value(x) + Lazy.value(x))
}
"""
    |> runsBothWays "made\n84\n" "[main.nyx:2] 42\n"

[<Fact>]
let ``Run - a lazy value that is never read never runs its function, and is freed`` () =
    """
def make = { n -> Lazy.of { dbg(n * 2) } }

@entry
def main = {
  def unread = make(5)
  println("done")
}
"""
    |> runsBothWays "done\n" ""

[<Fact>]
let ``Run - a lazy value holding values on the heap frees them once read and once not`` () =
    """
def words = { prefix -> Lazy.of { ["a", "b"] \list.map { s -> prefix ++ s } } }

@entry
def main = {
  def read = words("x")
  def unread = words("y")
  println(Lazy.value(read))
  println(Lazy.value(read))
}
"""
    |> runsBothWays "[xa, xb]\n[xa, xb]\n" ""

[<Fact>]
let ``Run - Lazy.ready gives back its value`` () =
    """
@entry
def main = {
  def r = Lazy.ready(["done"])
  println(Lazy.value(r))
}
"""
    |> runsBothWays "[done]\n" ""

[<Fact>]
let ``Run - a lazy value made in a memory block can be given back from it`` () =
    """
def counted = {
  memory {
    mut total = 0
    total := total + 1
    def seen = total
    Lazy.of { ["seen {seen}"] }
  }
}

@entry
def main = {
  def x = counted()
  println(Lazy.value(x))
}
"""
    |> runsBothWays "[seen 1]\n" ""

[<Fact>]
let ``Run - a lazy value in a record field and in a top-level value is read once each`` () =
    """
type Text = (bytes: string, length: Lazy(int))

def text = { s -> Text(bytes = s, length = Lazy.of { dbg(string.length(s)) }) }

def table = Lazy.of { dbg([1, 2, 3]) }

@entry
def main = {
  def t = text("hello")
  println(Lazy.value(t.length) + Lazy.value(t.length))
  println(Lazy.value(table))
  println(Lazy.value(table))
}
"""
    |> runsBothWays "10\n[1, 2, 3]\n[1, 2, 3]\n" "[main.nyx:4] 5\n[main.nyx:6] [1, 2, 3]\n"

[<Fact>]
let ``Run - dbg writes a lazy value as it stands, without reading it`` () =
    """
@entry
def main = {
  def x = Lazy.of { [1] }
  dbg(x)
  println(Lazy.value(x))
  dbg(x)
}
"""
    |> runsBothWays "[1]\n" "[main.nyx:5] Lazy(#pending(<function () -> list(int)>))\n[main.nyx:7] Lazy(#ready([1]))\n"
