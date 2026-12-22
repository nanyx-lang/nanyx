module TranspilerWasmTests.Features.Arrays.BlockArrays

open Xunit
open TranspilerWasmTestHelpers

// A mutable array of numbers that can't outlive the `memory` block it is made in is one block of memory, freed when the
// block ends, and needs no region (see `CoreIrBlockArrays`). One that may be kept is what it always was: its box, its
// elements' array and the region. The tests count the blocks the allocator hands out, with memory checks on, so an array
// freed too soon, twice or not at all fails them.

/// How many blocks `f`, a function `int -> int` of a program whose module has `definitions`, allocates when it is given
/// `argument`, once its result is `expected` and nothing it made is left.
let private allocations (definitions: string) (argument: int) (expected: int) : int =
    use program = instantiateWasm (normalized $"import nanyx/collections.mutable\nimport nanyx/memory\n\n{definitions}\n") []
    let liveBefore = program.LiveBlocks
    let made, result = allocationsOf program "f" argument
    Assert.Equal(expected, result)
    Assert.Equal(liveBefore, program.LiveBlocks)
    made

/// The blocks an array that isn't kept in its `memory` block takes: its box, its elements' array and the block's region.
let private onRegion = 3

[<Fact>]
let ``Block array - an array read and written in its block is one block of memory`` () =
    let source = """
def f: int -> int = { n ->
  memory {
    def xs: MArray(int) = MArray.defaults(3)
    ignore(MArray.set(xs, 0, n))
    ignore(MArray.set(xs, 1, 100))
    (MArray.at(xs, 0) ?? 0) + (MArray.at(xs, 1) ?? 0) + MArray.length(xs)
  }
}"""
    Assert.Equal(1, allocations source 7 (7 + 100 + 3))

[<Theory>]
[<InlineData("UInt8", 200)>]
[<InlineData("Int16", -300)>]
[<InlineData("UInt32", 4000000)>]
[<InlineData("int", 5000000)>]
let ``Block array - elements of each size have the room they need`` (element: string, value: int) =
    let source = $"""
def fill: [Memory] MArray({element}), int -> () = {{ xs, i ->
  if i < MArray.length(xs) then
    ignore(MArray.set(xs, i, {value}))
    fill(xs, i + 1)
}}

def count: [Memory] MArray({element}), int, int -> int = {{ xs, i, sum ->
  if i >= MArray.length(xs) then sum
  else count(xs, i + 1, if (MArray.at(xs, i) ?? 0) == {value} then sum + 1 else sum)
}}

def f: int -> int = {{ n ->
  memory {{
    def xs: MArray({element}) = MArray.defaults(n)
    fill(xs, 0)
    count(xs, 0, 0)
  }}
}}"""
    Assert.Equal(1, allocations source 1001 1001)

[<Theory>]
[<InlineData(0)>]
[<InlineData(-5)>]
let ``Block array - a count of 0 or less makes an empty array`` (count: int) =
    let source = """
def f: int -> int = { n ->
  memory {
    def xs: MArray(int) = MArray.defaults(n)
    MArray.length(xs) + (MArray.at(xs, 0) ?? 40)
  }
}"""
    Assert.Equal(1, allocations source count 40)

[<Fact>]
let ``Block array - a function that only reads or writes its parameter leaves the array in its block`` () =
    let source = """
def total: [Memory] MArray(int), int, int -> int = { xs, i, sum ->
  if i >= MArray.length(xs) then sum else total(xs, i + 1, sum + (MArray.at(xs, i) ?? 0))
}

def filled: [Memory] MArray(int), int, int -> MArray(int) = { xs, i, x ->
  if i >= MArray.length(xs) then xs
  else
    ignore(MArray.set(xs, i, x))
    filled(xs, i + 1, x)
}

def f: int -> int = { n ->
  memory {
    def xs = filled(MArray.defaults(n), 0, 3)
    total(xs, 0, 0)
  }
}"""
    Assert.Equal(1, allocations source 10 30)

[<Fact>]
let ``Block array - one filled by a function value is in one block, and the block keeps its region`` () =
    // The function value could make a mutable object, for all the compiler knows.
    let source = """
def f: int -> int = { n ->
  memory {
    def xs = MArray.init(n, { i -> i * 2 })
    MArray.at(xs, n - 1) ?? 0
  }
}"""
    Assert.Equal(2, allocations source 10 18)

[<Fact>]
let ``Block array - an array made each time round a loop is freed each time`` () =
    let source = """
def f: int -> int = { n ->
  memory {
    mut total = 0
    for 1..n | i ->
      def part = memory {
        def xs: MArray(int) = MArray.defaults(2)
        ignore(MArray.set(xs, 0, i))
        ignore(MArray.set(xs, 1, i + 1))
        (MArray.at(xs, 0) ?? 0) + (MArray.at(xs, 1) ?? 0)
      }
      total := total + part
    total
  }
}"""
    Assert.Equal(10, allocations source 10 (55 + 65))

[<Fact>]
let ``Block array - each call of a function that calls itself has its own`` () =
    // `f` isn't inlined, so neither is its `memory` block, which is a function value called between the region's start
    // and end: the array isn't made where its block ends, so it stays as it was.
    let source = """
def f: int -> int = { n ->
  if n == 0 then 0
  else
    memory {
      def xs: MArray(int) = MArray.defaults(2)
      ignore(MArray.set(xs, 1, n))
      def rest = f(n - 1)
      rest + (MArray.at(xs, 1) ?? 0)
    }
}"""
    allocations source 10 55 |> ignore

[<Fact>]
let ``Block array - calls under way at once each have their own`` () =
    let source = """
def g: int -> int = { n ->
  def part = memory {
    def xs: MArray(int) = MArray.defaults(2)
    ignore(MArray.set(xs, 1, n))
    (if n == 0 then 0 else h(n - 1)) + (MArray.at(xs, 1) ?? 0)
  }
  part
}

def h: int -> int = { n -> g(n) }

def f: int -> int = { n -> g(n) }"""
    allocations source 10 55 |> ignore

[<Fact>]
let ``Block array - two arrays in one block are both freed`` () =
    let source = """
def f: int -> int = { n ->
  memory {
    def xs: MArray(int) = MArray.defaults(2)
    def ys: MArray(int) = MArray.defaults(3)
    ignore(MArray.set(ys, 0, n + 1))
    (if n > 100 then MArray.at(xs, 0) else MArray.at(ys, 0)) ?? 0
  }
}"""
    Assert.Equal(2, allocations source 10 11)

// What must stay as it was.

[<Fact>]
let ``Block array - one handed over as the block's result isn't kept in its block`` () =
    let source = """
def f: int -> int = { n ->
  def xs = memory {
    def m = MArray.init(n, { i -> i })
    MArray.toArray(m)
  }
  (array.at(xs, n - 1) ?? 0) + array.length(xs)
}"""
    Assert.Equal(onRegion, allocations source 10 19)

[<Fact>]
let ``Block array - one of values on the heap isn't kept in its block`` () =
    let source = """
def f: int -> int = { n ->
  memory {
    def xs = MArray.init(n, { _ -> "a" })
    MArray.length(xs)
  }
}"""
    Assert.Equal(onRegion, allocations source 10 10)

[<Fact>]
let ``Block array - one stored in an outer block's reference outlives its own block`` () =
    let source = """
def f: int -> int = { n ->
  memory { context outer ->
    def kept = MRef.new(MArray.init(1, { _ -> 0 }))
    memory {
      def xs = MArray.init(n, { i -> i * 2 })
      MRef.set(kept, xs)
    }
    memory {
      def others = MArray.init(n, { _ -> 1000 })
      ignore(MArray.set(others, 0, n))
    }
    MArray.at(MRef.get(kept), n - 1) ?? 0
  }
}"""
    Assert.True(allocations source 10 18 > onRegion)

[<Theory>]
[<InlineData("a record", "def held = (items = xs)\n    MArray.at(pick(held.items, n), 1) ?? 0")>]
[<InlineData("a list", "def held = [xs, xs]\n    list.fold(held, 0, { sum, x -> sum + (MArray.at(x, 1) ?? 0) }) // 2")>]
[<InlineData("a tag", "def held = if n > 0 then #some(xs) else #none\n    match held\n      | #some(x) -> MArray.at(pick(x, n), 1) ?? 0\n      | #none -> 0")>]
[<InlineData("a function value", "applied(n, { i -> MArray.at(xs, i) ?? 0 })")>]
[<InlineData("a cell", "mut cell = xs\n    if n > 100 then cell := MArray.init(2, { _ -> 0 })\n    MArray.at(cell, 1) ?? 0")>]
[<InlineData("one of two arrays", "def ys = MArray.init(2, { _ -> 5 })\n    def either = if n > 100 then ys else xs\n    MArray.at(either, 1) ?? 0")>]
let ``Block array - one put in something else is read there and freed once`` (_what: string, body: string) =
    let source = $"""
def pick: [Memory] MArray(int), int -> MArray(int) = {{ xs, n -> if n > 100 then MArray.init(1, {{ _ -> n }}) else xs }}

def applied: [c] int, ([c] int -> int) -> int = {{ n, read -> if n > 0 then applied(n - 1, read) else read(1) }}

def f: int -> int = {{ n ->
  memory {{
    def xs = MArray.init(3, {{ i -> i + n }})
    {body}
  }}
}}"""
    allocations source 10 11 |> ignore

[<Fact>]
let ``Block array - one passed to a function that keeps it isn't kept in its block`` () =
    let source = """
def keep: [Memory] MRef(MArray(int)), MArray(int), int -> () = { kept, xs, n ->
  if n > 0 then keep(kept, xs, n - 1) else MRef.set(kept, xs)
}

def f: int -> int = { n ->
  memory { context outer ->
    def kept = MRef.new(MArray.init(1, { _ -> 0 }))
    memory {
      def xs = MArray.init(4, { i -> i + n })
      keep(kept, xs, 3)
    }
    MArray.at(MRef.get(kept), 3) ?? 0
  }
}"""
    Assert.True(allocations source 10 13 > onRegion)

[<Fact>]
let ``Block array - functions that call each other are taken to keep it`` () =
    let source = """
def even: [Memory] MArray(int), int -> int = { xs, i ->
  if i >= MArray.length(xs) then 0 else (MArray.at(xs, i) ?? 0) + odd(xs, i + 1)
}

def odd: [Memory] MArray(int), int -> int = { xs, i ->
  if i >= MArray.length(xs) then 0 else 1 + even(xs, i + 1)
}

def f: int -> int = { n ->
  memory {
    def xs: MArray(int) = MArray.defaults(n)
    even(xs, 0)
  }
}"""
    Assert.Equal(onRegion, allocations source 6 3)
