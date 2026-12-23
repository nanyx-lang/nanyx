module TranspilerWasmTests.Features.Memory.ListBuild

open Xunit
open TranspilerWasmTestHelpers

// `list.build` puts each value it is given in a cell at the end of its list, by the address of the last cell's tail, so
// that nothing is counted for a value (see "Pushing with `Emit`" on the lazy sequences page).

let private program =
    normalized """import nanyx/memory

def sum: list(int) -> int = {
  | [] -> 0
  | [x, ...rest] -> x + sum(rest)
}

def numbers: int -> list(int) = { n -> list.init(n, { i -> i + 1 }) }

def selected: int -> int = { n -> sum(numbers(n) \list.select { x -> emit(x * 2) }) }

def lengths: list(string) -> int = {
  | [] -> 0
  | [x, ...rest] -> x.length + lengths(rest)
}

def nested: int -> int = { n ->
  def rows = list.build {
    for 1..n | i -> emit(list.build { for 1..i | j -> emit("{j}") })
  }
  lengths(rows \list.flatMap { row -> row })
}

def times: [c] int, ([c] () -> ()) -> () = { n, f ->
  if n > 0 then
    f()
    times(n - 1, f)
}

def block: [c] ([c, Emit(string)] () -> ()) -> list(string) = { body -> list.build { times(1, body) } }

def keptBlock: int -> int = { n ->
  lengths(["x", ...block { for 1..n | i -> emit("{i}") }])
}

def referred: [Memory] list(MRef(int)) -> int = {
  | [] -> 0
  | [r, ...rest] -> MRef.get(r) + referred(rest)
}

def references: int -> int = { n ->
  memory {
    def refs = list.build { for 1..n | i -> emit(MRef.new(i)) }
    for refs | r -> MRef.set(r, MRef.get(r) + 1)
    referred(refs)
  }
}

def called: list(int -> int), int -> int = {
  | [], x -> x
  | [f, ...rest], x -> called(rest, f(x))
}

def functions: int -> int = { n ->
  called(list.build { for 1..n | i -> emit({ x -> x + i }) }, 0)
}
"""

let private checkRun (name: string) (input: int) (expected: int) =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    let _, result = allocationsOf program name input
    Assert.Equal(expected, result)
    Assert.Equal(liveBefore, program.LiveBlocks)

[<Theory>]
[<InlineData("selected", 0, 0)>]
[<InlineData("selected", 1, 2)>]
[<InlineData("selected", 10, 110)>]
[<InlineData("nested", 4, 10)>]
[<InlineData("keptBlock", 4, 5)>]
[<InlineData("references", 4, 14)>]
[<InlineData("functions", 4, 10)>]
let ``A list of any type is built in order, and everything in it is freed`` (name: string, input: int, expected: int) =
    checkRun name input expected

[<Fact>]
let ``Order - the values are in the order they were emitted`` () =
    runSource """
println(list.build { emit(1); emit(2); for [3, 4] | x -> emit(x) })
println([1, 2, 3, 4] \list.select { x -> if x % 2 == 0 then emit("{x}") })
"""
    |> assertRan "[1, 2, 3, 4]\n[2, 4]\n"
