/// A local function that writes a context without parameters is given it by each caller, as a top-level def is, and
/// not by what is around its `def` (#4315).
module TranspilerWasmTests.Features.Contexts.LocalPlainContexts

open Xunit
open TranspilerWasmTestHelpers

/// A context, a handler of it, and functions that require it.
let private db = """context Db = (run: () -> int)

def call: ([Db] () -> int) -> int = { f -> use Db(run = { 1 }) in f() }

def ask: [Db] () -> int = { run() }

def need: [c, Db] ([c] () -> int) -> int = { f -> run() + f() }

"""

[<Fact>]
let ``Run - a local function calls a member of a context nothing around it supplies`` () =
    let source = db + """def main = {
  def body: [Db] () -> int = { run() }
  println(call(body))
  println(call { body() })
}

main()
"""
    runSource source |> assertRan "1\n1\n"

[<Fact>]
let ``Run - a local function calls functions that require a context nothing around it supplies`` () =
    let source = db + """def main = {
  def asks: [Db] () -> int = { ask() }
  def needs: [Db] () -> int = { need { 2 } }
  println(call(asks))
  println(call(needs))
}

main()
"""
    runSource source |> assertRan "1\n3\n"

[<Fact>]
let ``Run - a local function is given the instance where it is called, not the one around its def`` () =
    let source = db + """def main = {
  use Db(run = { 10 })
  def body: [Db] () -> int = { run() }
  def asks: [Db] () -> int = { ask() }
  println("{body()} {asks()}")
  println("{call(body)} {call(asks)}")
  use Db(run = { 20 })
  println("{body()} {asks()}")
}

main()
"""
    runSource source |> assertRan "10 10\n1 1\n20 20\n"

[<Fact>]
let ``Run - a recursive, a nested and a capturing local function that write a context`` () =
    let source = db + """def main = {
  def k = 3
  rec go: [Db] int -> int = { n -> if n == 0 then run() else go(n - 1) }
  def nested: [Db] () -> int = {
    def inner: [Db] () -> int = { ask() + run() + k }
    use Db(run = { run() + 100 })
    inner()
  }
  println(call { go(3) })
  println(call(nested))
  use Db(run = { 50 })
  println(go(3))
  def add: [Db] int -> int = { n -> n + k + run() }
  println([1, 2] \list.map(add))
}

main()
"""
    runSource source |> assertRan "1\n205\n50\n[54, 55]\n"

[<Fact>]
let ``Run - a local function that writes two contexts, one with parameters`` () =
    let source = db + """context Show(a) = (show: a -> string)

type Point = (x: int)

def Point.show: Point -> string = { p -> "P{p.x}" }

def main = {
  def shown: [Db, Show(b)] b -> string = { v -> "{show(v)} {run()}" }
  use Db(run = { 9 }) in println(shown(Point(x = 4)))
}

main()
"""
    runSource source |> assertRan "P4 9\n"

[<Fact>]
let ``Run - a local function that writes a private context, and a scoped one`` () =
    let source = """context Db = private (run: () -> int)

scoped context Tx = protected (exec: string -> string)

def call: ([Db] () -> int) -> int = { f -> use Db(run = { 1 }) in f() }

def transact: [c] ([c, Tx] () -> a) -> a = { f -> use Tx(exec = { s -> "ran {s}" }) in f() }

def main = {
  def body: [Db] () -> int = { run() }
  def inTx: [Tx] () -> string = { exec("a") }
  println(call(body))
  println(transact { inTx() })
}

main()
"""
    runSource source |> assertRan "1\nran a\n"
