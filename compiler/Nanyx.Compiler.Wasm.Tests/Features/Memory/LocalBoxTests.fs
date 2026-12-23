module TranspilerWasmTests.Features.Memory.LocalBoxes

open Xunit
open TranspilerWasmTestHelpers

// A `mut` a lambda captures and an `MRef` are boxes, unless inlining leaves nothing to share one with: it is then a local
// (see `CoreIrLocalBoxes`). The tests count the blocks the allocator hands out, with memory checks on.

let private program =
    normalized """import nanyx/memory

context Tally = (
  tally: int -> ()
)

def each: [c] int, ([c] int -> ()) -> () = { n, f -> for 1..n | i -> f(i) }

def tallyAll: [Tally] int -> () = { n -> for 1..n | i -> tally(i) }

def captured: int -> int = { n ->
  memory {
    mut total = 0
    each(n, { i -> total := total + i })
    total
  }
}

def handled: int -> int = { n ->
  memory {
    mut total = 0
    use Tally(tally = { i -> total := total + i }) in tallyAll(n)
    total
  }
}

def referred: int -> int = { n ->
  memory {
    def total = MRef.new(0)
    for 1..n | i -> MRef.update(total, { t -> t + i })
    MRef.get(total)
  }
}

def length: list(string) -> int = {
  | [] -> 0
  | [x, ...rest] -> x.length + length(rest)
}

def texts: int -> int = { n ->
  def made = memory {
    mut last = ""
    mut all = []
    each(n, { i ->
      def before = last
      last := "{i}"
      all := [before, ...all]
    })
    [last, ...all]
  }
  length(made)
}

def kept: int -> int = { n ->
  memory {
    mut count = 0
    def step = { -> count := count + 1 }
    repeated(n, step)
    count
  }
}

def repeated: [c] int, ([c] () -> ()) -> () = { n, f ->
  if n > 0 then
    f()
    repeated(n - 1, f)
}

def functions: int -> int = { n ->
  memory {
    mut f = { x: int -> x }
    each(n, { i ->
      def before = f
      f := { x -> before(x) + i }
    })
    def made = f
    made(0)
  }
}

def boxed: int -> #some(int) | #none = { n -> #some(n) }
"""

let private checkRun (name: string) (input: int) (expected: int) =
    use program = instantiateWasm program []
    let liveBefore = program.LiveBlocks
    let allocations, result = allocationsOf program name input
    Assert.Equal(expected, result)
    Assert.Equal(liveBefore, program.LiveBlocks)
    allocations

[<Theory>]
[<InlineData("captured")>]
[<InlineData("handled")>]
[<InlineData("referred")>]
let ``A box nothing is left to share allocates nothing`` (name: string) =
    Assert.Equal(0, checkRun name 10 55)

[<Fact>]
let ``A string and a list in cells the lambda changed are given up as they are replaced`` () =
    checkRun "texts" 10 11 |> ignore

[<Fact>]
let ``A box a closure keeps is shared with it still`` () =
    Assert.NotEqual(0, checkRun "kept" 10 10)

[<Fact>]
let ``A box that holds functions stays on its region`` () =
    Assert.NotEqual(0, checkRun "functions" 4 10)

// The code after `size` is copied into each branch of its `if`, where `size` is known, and the copies make boxes of their own.
let private writtenAfterABranch =
    normalized """import nanyx/memory

def referred: int -> int = { n ->
  def size = if n > 5 then #big else #small
  memory {
    def count = MRef.new(0)
    MRef.set(count, n)
    match size
      | #big -> MRef.get(count) + 100
      | #small -> MRef.get(count)
  }
}

def captured: int -> int = { n ->
  def size = if n > 5 then #big else #small
  memory {
    mut count = 0
    def add = { i -> count := count + n * i }
    add(1)
    add(2)
    match size
      | #big -> count + 100
      | #small -> count
  }
}
"""

[<Theory>]
[<InlineData("referred", 3, 3)>]
[<InlineData("referred", 7, 107)>]
[<InlineData("captured", 3, 9)>]
[<InlineData("captured", 7, 121)>]
let ``A box made after a branch is read as what was last written to it, in each branch`` (name: string, input: int, expected: int) =
    use program = instantiateWasm writtenAfterABranch []
    Assert.Equal(expected, snd (allocationsOf program name input))
