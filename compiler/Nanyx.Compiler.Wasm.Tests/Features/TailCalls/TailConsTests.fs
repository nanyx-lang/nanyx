/// A call of itself that a function puts straight into a new cell uses no stack (see `CoreIrTailCons`).
module TranspilerWasmTests.Features.TailCalls.TailCons

open Xunit
open TranspilerWasmTestHelpers

let private program = """
type Tree = #leaf | #node(Tree, int, Tree)

type Chain = #stop | #link(string, Chain)

type Exp = #add(int, Exp) | #neg(Exp) | #lit(int)

def insert: Tree, int -> Tree = {
  | #leaf, n -> #node(#leaf, n, #leaf)
  | #node(l, v, r), n -> if n < v then #node(insert(l, n), v, r) else #node(l, v, insert(r, n))
}

def total: Tree, int -> int = {
  | #leaf, acc -> acc
  | #node(l, v, r), acc -> total(r, total(l, acc) + v)
}

def shout: Chain -> Chain = {
  | #stop -> #stop
  | #link(s, rest) -> #link("{s}!", shout(rest))
}

def chain: int, Chain -> Chain = { n, acc -> if n == 0 then acc else chain(n - 1, #link("c{n}", acc)) }

def links: Chain, int -> int = {
  | #stop, n -> n
  | #link(s, rest), n -> links(rest, n + s.length)
}

def negate: Exp -> Exp = {
  | #add(n, rest) -> #neg(#add(n, negate(rest)))
  | #neg(e) -> negate(e)
  | #lit(n) -> #lit(-n)
}

def exp: int, Exp -> Exp = { n, acc -> if n == 0 then acc else exp(n - 1, #add(n, acc)) }

def value: Exp, int, int -> int = {
  | #add(n, e), sign, acc -> value(e, sign, acc + sign * n)
  | #neg(e), sign, acc -> value(e, -sign, acc)
  | #lit(n), sign, acc -> acc + sign * n
}

def twice: list(string) -> list(string) = {
  | [] -> ["end"]
  | [x, ...rest] -> [x, "{x}{x}", ...twice(rest)]
}

def numbers: int, list(int) -> list(int) = { n, acc -> if n == 0 then acc else numbers(n - 1, [n, ...acc]) }


def kept = ["a", "b", "c"]
def big = numbers(100000, [])

println("{links(shout(chain(100000, #stop)), 0)}")
println("{value(negate(exp(100000, #lit(5))), 1, 0)}")
println("{total(list.fold(numbers(2000, []), #leaf, insert), 0)}")
println("{list.zipWith(big, big, { a, b -> a * b }) \list.sum}")
println("{big \list.map { x -> "{x}" } \twice \list.length}")
println("{big \list.filter { x -> x % 3 == 0 } \list.append(7) \list.sum}")
println(kept \list.map { x -> "{x}{x}" } \string.join(","))
println(kept \list.filter { x -> x != "b" } \string.join(","))
println(kept \list.take(2) \list.append("z") \string.join(","))
println(kept \string.join(","))
"""

let private expected =
    [ "688895"; "49995"; "2001000"; "333338333350000"; "200001"; "1666683340"; "aa,bb,cc"; "a,c"; "a,b,z"; "a,b,c" ]
    |> String.concat "\n"

[<Fact>]
let ``lists, chains and trees built by recursion are right, deep and freed, inlined or not`` () =
    let inlined, called = runSourceBothWays (normalized program)
    inlined |> assertRan (expected + "\n")
    called |> assertRan (expected + "\n")

[<Fact>]
let ``a list built by a function that waits is right, deep and freed`` () =
    let source =
        normalized
            """import nanyx/clock as (Clock)

def numbers: int, list(int) -> list(int) = { n, acc -> if n == 0 then acc else numbers(n - 1, [n, ...acc]) }

def slowly: [Async, Clock] int -> string = { n ->
  if n % 25000 == 0 then sleep(1ms)
  "{n}"
}

@entry
def main: [Async, Clock, Console] () -> () = {
  def texts = numbers(100000, []) \list.map(slowly)
  println("{list.length(texts)} {string.length(string.join(texts, ""))}")
}
"""
    runSource source |> assertRan "100000 488895\n"

[<Fact>]
let ``a debug build's probes leave the recursion a loop`` () =
    let source = normalized "println([1..100000] \\list.map { x -> x + 1 } \\list.length)\n"
    Assert.Equal(Ok "100000\n", runProbed source)

[<Fact>]
let ``a local function that builds a list calls itself in a loop`` () =
    let source =
        normalized
            """def upTo: int -> list(int) = { n ->
  rec go = { i -> if i > n then [] else [i, ...go(i + 1)] }
  go(1)
}

println(list.sum(upTo(100000)))
"""
    runSource source |> assertRan "5000050000\n"

[<Fact>]
let ``the call that fills a list is a jump, and a list held once is rewritten in place`` () =
    let source =
        normalized
            """def copy: list(int) -> list(int) = {
  | [] -> []
  | [x, ...rest] -> [x + 1, ...copy(rest)]
}

println(copy([1, 2]) \list.length)
"""
    let wat = transpileWatWith { checkedOptions with Inline = false } source
    let filling = functionText "copy$into" wat
    Assert.Contains("br $__again", filling)
    Assert.DoesNotContain("call $copy", filling)
    Assert.Contains("call $__nanyx_list_cons_at_i64", filling)
