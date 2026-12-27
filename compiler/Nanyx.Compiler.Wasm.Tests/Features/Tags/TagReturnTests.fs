/// A function that gives a tag with a payload has a second version, which returns the tag's code and leaves the payload
/// in a global, for a call whose result a match takes apart at once (#2312, see "Returning a tag without its cell" in
/// docs/src/content/deep-dives/memory-management.md): such a call allocates no cell for the tag. Every other use of the
/// function calls the function itself, which builds the cell from what its second version gives.
module TranspilerWasmTests.Features.Tags.TagReturn

open Xunit
open TranspilerWasmTestHelpers

/// `halves(n)` sums half of each even number from `n` down, through `half`, which calls itself so that it is not inlined.
let private halving =
    normalized """def half: int -> #some(int) | #none = { n ->
  if n < 0 then half(0 - n) else if n % 2 == 0 then #some(n // 2) else #none
}

def halvesFrom: int, int -> int = { n, acc ->
  if n == 0
    then acc
    else match half(n)
      | #some(h) -> halvesFrom(n - 1, acc + h)
      | #none -> halvesFrom(n - 1, acc)
}

def halves: int -> int = { n -> halvesFrom(n, 0) }
"""

[<Fact>]
let ``A call whose result a match takes apart at once allocates no cell for the tag`` () =
    use program = instantiateWasm halving []
    let atThousand, sum = allocationsOf program "halves" 1000
    let atTwoThousand, _ = allocationsOf program "halves" 2000
    Assert.Equal(125250, sum)
    Assert.Equal(0, atTwoThousand - atThousand)

[<Fact>]
let ``The second version calls itself with a tail call, and leaves the payload where the caller takes it`` () =
    let wat = transpileWat halving
    let second = functionText "half$parts" wat
    Assert.Contains("br $__again", second)
    Assert.Contains("call $__nanyx_return_set_i64", second)
    Assert.DoesNotContain("tag_box", second)
    Assert.Contains("call $__nanyx_return_take_i64", functionText "halvesFrom" wat)
    // A development build keeps `half` as it is written beside its second version; a release build makes it a wrapper.
    Assert.DoesNotContain("call $script/main:half$parts", functionText "half" wat)
    Assert.Contains("call $script/main:half$parts", functionText "half" (transpileWatWith { Transpiler.Wasm.Backend.WasmOptions.Default with Release = true } halving))

[<Fact>]
let ``A map lookup that finds its key allocates nothing for the #some it gives`` () =
    let source =
        normalized """def keys: Map(int, string) = seq[0..99] \seq.fold(Map.empty, { m, k -> Map.insert(m, k, "v{k}") })

def lookedUp: int, int -> int = { n, acc ->
  if n == 0
    then acc
    else match Map.get(keys, n % 100)
      | #some(v) -> lookedUp(n - 1, acc + string.length(v))
      | _ -> lookedUp(n - 1, acc)
}

def lookups: int -> int = { n -> lookedUp(n, 0) }
"""
    use program = instantiateWasm source []
    program.Call("lookups", 1) |> ignore
    let atThousand, length = allocationsOf program "lookups" 1000
    let atTwoThousand, _ = allocationsOf program "lookups" 2000
    Assert.Equal(2900, length)
    Assert.Equal(0, atTwoThousand - atThousand)

[<Fact>]
let ``A result that is kept, passed on, or matched as a whole is the tag itself`` () =
    runSource (
        halving
        + normalized """
def kept = half(4)
println(kept)
println([1, 2, 3, 4] \list.map(half))
match half(6)
  | #some(3) -> println("three")
  | other -> println(other)
match half(7)
  | #some(3) -> println("three")
  | other -> println(other)
println(halves(10))
"""
    )
    |> assertRan "#some(2)\n[#none, #some(1), #none, #some(2)]\nthree\n#none\n15\n"

[<Fact>]
let ``Tags with payloads of several types each leave theirs in a slot of its own, and nothing is left alive`` () =
    let source =
        normalized """def read: int -> #number(int) | #text(string) | #ratio(float) | #nothing = { n ->
  if n < 0 then read(0 - n)
  else if n % 4 == 0 then #number(n)
  else if n % 4 == 1 then #text("t{n}")
  else if n % 4 == 2 then #ratio(1.5)
  else #nothing
}

def described: int, string -> string = { n, acc ->
  if n == 0 then acc else
    match read(n)
      | #number(x) -> described(n - 1, acc ++ "n{x} ")
      | #text(t) -> described(n - 1, acc ++ t ++ " ")
      | #ratio(_) -> described(n - 1, acc ++ "r ")
      | _ -> described(n - 1, acc ++ "- ")
}

println(described(5, ""))
"""
    let outcome = runWithMemoryReport source
    Assert.Equal("t5 n4 - r t1 \n", outcome.StandardOutput)
    Assert.Equal(0L, reportedMemory "live at exit" outcome)
    let wat = transpileWat source
    Assert.Contains("call $__nanyx_return_set_i32", functionText "read$parts" wat)
    Assert.Contains("call $__nanyx_return_set_f64", functionText "read$parts" wat)

[<Fact>]
let ``A wildcard that may match a tag with a payload takes the tag itself`` () =
    let source =
        normalized """def pick: int -> #small(int) | #large(string) = { n ->
  if n < 0 then pick(0 - n) else if n < 10 then #small(n) else #large("big {n}")
}

def picked: int -> string = { n ->
  match pick(n)
    | #small(x) -> "small {x}"
    | _ -> "other"
}

println(picked(3))
println(picked(30))
"""
    let outcome = runWithMemoryReport source
    Assert.Equal("small 3\nother\n", outcome.StandardOutput)
    Assert.Equal(0L, reportedMemory "live at exit" outcome)
    // No call takes the tag apart as its parts, so `pick` has no second version.
    Assert.DoesNotContain("(func $script/main:pick$parts ", transpileWat source)

/// `go(n)` calls itself through a function value `bounce` is given, in tail position all the way round. Its result is
/// what a match takes apart at once, as `half`'s is.
let private bouncing =
    normalized """def bounce: int, int, list(int -> #some(int) | #none) -> #some(int) | #none = { n, spins, ks ->
  if spins > 0 then bounce(n, spins - 1, ks)
  else match ks
    | [k, ..._] -> k(n)
    | [] -> #none
}

def go: int -> #some(int) | #none = { n ->
  if n == 0 then #some(42) else bounce(n - 1, 1, [go])
}

def shown: int -> string = { n ->
  match go(n)
    | #some(x) -> "matched {x}"
    | #none -> "none"
}

println(shown(1000000))
"""

[<Fact>]
let ``A loop through a function value whose result a match takes apart at once uses no stack`` () =
    runSource bouncing |> assertRan "matched 42\n"

[<Fact>]
let ``A function that tail-calls a function value has no second version, nor has one that tail-calls that`` () =
    let wat = transpileWat bouncing
    Assert.Contains("return_call_indirect", functionText "bounce" wat)
    Assert.Contains("return_call $script/main:bounce", functionText "go" wat)
    Assert.DoesNotContain("(func $script/main:bounce$parts ", wat)
    Assert.DoesNotContain("(func $script/main:go$parts ", wat)
