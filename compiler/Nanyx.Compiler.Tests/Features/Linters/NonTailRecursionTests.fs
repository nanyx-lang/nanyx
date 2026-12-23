module Nanyx.Compiler.Tests.Features.Linters.NonTailRecursion

open System
open System.IO
open Xunit
open NyxCompiler
open Parser.Program
open Nanyx.Compiler.Tests.TestSupport

// The official linter's `nonTailRecursion` rule.

/// What `default/nonTailRecursion` reports for `source`: each message with the text it is reported at.
let private nonTailIn (source: string) =
    (compileWithOfficial source).Diagnostics
    |> List.filter (fun diagnostic -> diagnostic.Code = "default/nonTailRecursion")
    |> List.map (fun diagnostic ->
        Assert.Equal(Severity.Info, diagnostic.Severity)
        diagnostic.Message, textAt source diagnostic.Span.Value)

let private nonTailMessage name why =
    $"`{name}` calls itself here, but not in tail position: {why}. Each call keeps a stack frame until it returns, so a deep enough input runs out of stack."

[<Fact>]
let ``A function that calls itself other than in tail position is reported at the call, saying why`` () =
    let source =
        normalized """def factorial: int -> int = { n -> if n <= 1 then 1 else n * factorial(n - 1) }
def length: list(int) -> int = {
  | [] -> 0
  | [_, ...tail] -> 1 + length(tail)
}
def copy: list(int) -> list(int) = {
  | [] -> []
  | [x, ...rest] -> [x, ...copy(rest) \list.append(x)]
}
def show: int -> string = { n -> if n == 0 then "" else "{show(n - 1)}." }
def steps: int -> int = { n ->
  def before = if n == 0 then 0 else steps(n - 1)
  before + 1
}
"""
    Assert.Equal<(string * string) list>(
        [ nonTailMessage "factorial" "its result is an operand of `*`", "factorial(n - 1)"
          nonTailMessage "length" "its result is an operand of `+`", "length(tail)"
          nonTailMessage "copy" "its result goes into a list", "copy(rest)"
          nonTailMessage "show" "its result is interpolated into a string", "show(n - 1)"
          nonTailMessage "steps" "its result is bound to `before`", "steps(n - 1)" ],
        nonTailIn source)

[<Fact>]
let ``A local rec function that calls itself other than in tail position is reported`` () =
    let source =
        normalized """def f: int -> int = { n ->
  rec down = { i -> if i == 0 then 0 else 1 + down(i - 1) }
  down(n)
}
"""
    Assert.Equal<(string * string) list>([ nonTailMessage "down" "its result is an operand of `+`", "down(i - 1)" ], nonTailIn source)

[<Fact>]
let ``Recursion in tail position is not reported`` () =
    // In the branches of an `if`, the arms of a `match`, the end of a block, and as a pipe.
    let source =
        normalized """def countdown: (int, int) -> int = { n, acc -> if n == 0 then acc else countdown(n - 1, acc + 1) }
def sum: (list(int), int) -> int = {
  | [], acc -> acc
  | [x, ...rest], acc -> sum(rest, acc + x)
}
def steps: (int, int) -> int = { n, acc ->
  def next = n - 1
  match n
    | 0 -> acc
    | _ -> next \steps(acc + 1)
}
def count: int -> int = { n ->
  rec loop = { i, acc -> if i == 0 then acc else loop(i - 1, acc + 1) }
  loop(n, 0)
}
"""
    Assert.Empty(nonTailIn source)

[<Fact>]
let ``A call whose result goes straight into a list or a tag is not reported, as the compiler makes it a loop`` () =
    // A tree's other subtree, whose call isn't the last thing done, is.
    let source =
        normalized """type Tree = #leaf | #node(Tree, int, Tree)
def copy: list(int) -> list(int) = {
  | [] -> []
  | [x, ...rest] -> if x > 0 then [x, x + 1, ...copy(rest)] else rest \copy
}
def insert: (Tree, int) -> Tree = {
  | #leaf, n -> #node(#leaf, n, #leaf)
  | #node(l, v, r), n -> if n < v then #node(insert(l, n), v, r) else #node(l, v, insert(r, n))
}
def double: Tree -> Tree = {
  | #leaf -> #leaf
  | #node(l, v, r) -> #node(double(l), v * 2, double(r))
}
"""
    Assert.Equal<(string * string) list>([ nonTailMessage "double" "its result is the payload of `#node`", "double(l)" ], nonTailIn source)

[<Fact>]
let ``Calls to other functions, and calls from a lambda within the function, are not reported`` () =
    // `twice` calls `inc` other than in tail position, and `again` is called from a lambda it builds, not by itself.
    let source =
        normalized """def inc: int -> int = { n -> n + 1 }
def twice: int -> int = { n -> inc(inc(n)) }
def again: list(int) -> list(int) = { xs -> xs \ list.map({ x -> list.length(again([x])) }) }
"""
    Assert.Empty(nonTailIn source)

[<Fact>]
let ``A call last in a memory block is reported, as the block frees its memory after it`` () =
    // The block runs in the function, not as a lambda of its own, and runs code when it ends (#2725).
    let source =
        normalized """def count: (int, int) -> int = { n, acc ->
  if n == 0 then acc else memory { count(n - 1, acc + 1) }
}
"""
    Assert.Equal<(string * string) list>(
        [ nonTailMessage "count" "the `memory` block frees its memory after it", "count(n - 1, acc + 1)" ],
        nonTailIn source)

[<Fact>]
let ``A call last in the body of use ... in is in tail position, and not reported`` () =
    let source =
        normalized """context Tag = (name: string)
def count: [Tag] (int, int) -> int = { n, acc ->
  if n == 0 then acc else use Tag(name = "x") in count(n - 1, acc + 1)
}
"""
    Assert.Empty(nonTailIn source)
