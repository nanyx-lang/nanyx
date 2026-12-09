module TranspilerWasmTests.Features.StdLib.RunStringJoin

open Xunit
open TranspilerWasmTestHelpers

// `string.join` takes any `Iterable` collection of strings, collects it into a list and copies each piece into its
// result once (`__nanyx_string_join`), and `concat` is built on it (#1291); `uppercase` and `lowercase` make their
// result in one allocation (`__nanyx_string_shift_bytes`, #1467). `runSource` checks the memory, so these also show
// that the helpers free nothing they borrow.

[<Fact>]
let ``Run - string join puts the separator between each pair, empty pieces included`` () =
    let source =
        normalized """import nanyx/string

@entry
def main = {
  println("[{string.join([], ",")}]")
  println("[{string.join(["a"], ",")}]")
  println("[{string.join(["", "a", "", "b", ""], ",")}]")
  println("[{string.join(["one", "two", "three"], ", ")}]")
  println("[{string.concat(["x", "", "yz"])}]")
  println("[{string.replace("a-b--c", pattern = "-", replacement = "+")}]")
}
"""
    runSource source |> assertRan "[]\n[a]\n[,a,,b,]\n[one, two, three]\n[xyz]\n[a+b++c]\n"

[<Fact>]
let ``Run - string join and concat take a list, an array, a sequence, a set and a stack`` () =
    let source =
        normalized """import nanyx/string
import nanyx/collections

@entry
def main = {
  println("[{string.join(["a", "b"], ",")}]")
  println("[{string.join(Array["c", "d"], ",")}]")
  println("[{string.join(seq.fromList(["e", "f"]), ",")}]")
  println("[{string.join(Set.fromList(["g"]), ",")}]")
  println("[{string.join(Stack["h", "i"], ",")}]")
  println("[{string.concat(Array["j", "", "k"])}]")
  println("[{string.join(Array[], ",")}]")
}
"""
    runSource source |> assertRan "[a,b]\n[c,d]\n[e,f]\n[g]\n[h,i]\n[jk]\n[]\n"

[<Fact>]
let ``Joining a list collects it once and copies each piece once`` () =
    // Through `Iterable`, joining a list of 1,000 pieces did 475 work a piece, where the list-only helper alone did 53
    // (#3523, which #3519 and #3520 are for). This holds the cost where it is, and the allocations to a cell or two a piece.
    let source =
        normalized """import nanyx/string

def pieces: int, list(string) -> list(string) = { n, acc ->
  if n == 0 then acc else pieces(n - 1, ["item", ...acc])
}

def build: int -> int = { n -> list.length(pieces(n, [])) }

def joined: int -> int = { n -> string.length(string.join(pieces(n, []), ",")) }
"""
    use program = instantiateWasm source []
    let n = 1000
    let work = program.Work("joined", n) - program.Work("build", n)
    let allocations, length = allocationsOf program "joined" n
    Assert.Equal(5 * n - 1, length)
    Assert.True(work < 600UL * uint64 n, $"Joining {n} pieces did {work} work")
    Assert.True(allocations <= 3 * n, $"Joining {n} pieces made {allocations} allocations")

[<Fact>]
let ``Run - uppercase, lowercase and reverse change a string's bytes or characters in order`` () =
    let source =
        normalized """import nanyx/string

@entry
def main = {
  println("[{string.uppercase("Hello, wörld 123")}]")
  println("[{string.lowercase("Hello, WÖRLD 123")}]")
  println("[{string.uppercase("")}] [{string.reverse("")}]")
  println("[{string.reverse("héllo")}]")
}
"""
    runSource source |> assertRan "[HELLO, WöRLD 123]\n[hello, wÖrld 123]\n[] []\n[olléh]\n"

[<Fact>]
let ``Run - string join of 100,000 pieces gives every byte of them`` () =
    // Joining with `++` copied the result so far for each piece, and ran out of memory at 20,000 of these.
    let source =
        normalized """import nanyx/string

def lines: int, list(string) -> list(string) = { n, acc ->
  if n == 0 then acc else lines(n - 1, ["item {n % 10}", ...acc])
}

@entry
def main = {
  def joined = string.join(lines(100000, []), "\n")
  println(string.length(joined))
  println(string.length(string.uppercase(joined)))
  println(string.take(string.uppercase(joined), 13))
}
"""
    runSource source |> assertRan "699999\n699999\nITEM 1\nITEM 2\n"

[<Fact>]
let ``Changing case makes one allocation, whatever the length`` () =
    let source =
        normalized """import nanyx/string

def made: int -> int = { n -> string.length(string.repeat("abcdefghij", n)) }

def upper: int -> int = { n -> string.length(string.uppercase(string.repeat("abcdefghij", n))) }

def lower: int -> int = { n -> string.length(string.lowercase(string.repeat("ABCDEFGHIJ", n))) }
"""
    use program = instantiateWasm source []
    for n in [ 10; 10000 ] do
        let made, length = allocationsOf program "made" n
        let upper, upperLength = allocationsOf program "upper" n
        let lower, lowerLength = allocationsOf program "lower" n
        Assert.Equal(10 * n, length)
        Assert.Equal(length, upperLength)
        Assert.Equal(length, lowerLength)
        Assert.Equal(made + 1, upper)
        Assert.Equal(made + 1, lower)