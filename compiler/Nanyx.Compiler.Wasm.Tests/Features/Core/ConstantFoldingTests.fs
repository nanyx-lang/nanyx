/// Constants in the core IR (#3648, see "Constants" in `docs/src/content/deep-dives/inlining.md`): a variable bound to a
/// literal is read as it, and an operator on literals, a join of string literals, text made of literals, an `if` on a
/// known `bool` and a `match` on a known literal are worked out when the program is compiled. Each test's literal comes
/// from inlining, as a function's argument, and each test counts the instructions left in the start function.
module TranspilerWasmTests.Features.Core.ConstantFolding

open Xunit
open TranspilerWasmTestHelpers

let private start (source: string) = functionText "__nanyx_start" (transpileWat (normalized source))

[<Fact>]
let ``A match on a char known from a top-level value, and a comparison of it, are worked out`` () =
    let source =
        normalized """import nanyx/text

def initial: char = "A"

def isVowel: char -> bool = { c ->
  match c
    | "a" | "e" | "i" | "o" | "u" -> true
    | _ -> false
}

println(isVowel(initial))
println(initial < "B")
"""
    let body = start source
    Assert.Equal(0, countOccurrences "i32.lt_u" body)
    Assert.Equal(0, countOccurrences "i32.const 97" body)
    Assert.Equal(0, countOccurrences "(if" body)
    runSource source |> assertRan "false\ntrue\n"

[<Fact>]
let ``A parameter given a literal is read as the literal, and its local goes`` () =
    let source =
        normalized """def twice: int -> int = { n -> n * 2 }

def show: [Console] int -> () = { n -> println(n) }

show(twice(21))
"""
    let body = start source
    // No local for `n`, nor for the literals the console's `write` gives its helpers (`fd`, `offset`).
    Assert.Equal(0, countOccurrences "local.set $n_" body)
    Assert.Equal(0, countOccurrences "local.set $fd_" body)
    Assert.Equal(0, countOccurrences "local.set $offset_" body)
    Assert.Equal(0, countOccurrences "call $__nanyx_int_mul" body)
    runSource source |> assertRan "42\n"

[<Fact>]
let ``Arithmetic and comparisons on ints given as arguments are worked out`` () =
    let source =
        normalized """def add: int, int -> int = { a, b -> a + b }

def floored: int, int -> int = { a, b -> a // b }

def small: int -> bool = { n -> n < 10 }

println(add(2, 3))
println(floored(-7, 2))
println(small(add(4, 5)))
"""
    let body = start source
    Assert.Equal(0, countOccurrences "call $__nanyx_int_add" body)
    Assert.Equal(0, countOccurrences "call $__nanyx_int_floor_div" body)
    Assert.Equal(0, countOccurrences "i64.lt_s" body)
    runSource source |> assertRan "5\n-4\ntrue\n"

[<Fact>]
let ``not and and on bools given as arguments are worked out`` () =
    let source =
        normalized """def both: bool, bool -> bool = { a, b -> a and not b }

println(both(true, false))
"""
    let body = start source
    Assert.Equal(0, countOccurrences "i32.eqz" body)
    Assert.Equal(0, countOccurrences "i32.and" body)
    runSource source |> assertRan "true\n"

[<Fact>]
let ``An if on a bool given as an argument becomes its branch`` () =
    let source =
        normalized """def pick: bool -> int = { b -> if b then 1 else 2 }

println(pick(false))
"""
    let body = start source
    Assert.Equal(0, countOccurrences "(if" body + countOccurrences "\n    if" body)
    runSource source |> assertRan "2\n"

[<Fact>]
let ``A match on an int given as an argument becomes the arm it matches, binding what the arm binds`` () =
    let source =
        normalized """def describe: int -> string = { n ->
  match n
    | 1 -> "one"
    | x -> "many {x}"
}

println(describe(1))
println(describe(7))
"""
    let wat = transpileWat source
    let body = functionText "__nanyx_start" wat
    Assert.Equal(0, countOccurrences "(if" body)
    Assert.Equal(0, countOccurrences "i64.eq" body)
    Assert.Contains("many 7\\0a", wat)
    runSource source |> assertRan "one\nmany 7\n"

[<Fact>]
let ``Two string literals joined are one literal, with no call to join them`` () =
    let source =
        normalized """def greeting = "Hello, " ++ "world"

println(greeting)
"""
    let wat = transpileWat source
    Assert.Equal(0, countOccurrences "call $__nanyx_string_concat" wat)
    Assert.Equal(1, countOccurrences "Hello, world" wat)
    Assert.Equal(0, countOccurrences "\"Hello, \"" wat)
    runSource source |> assertRan "Hello, world\n"

[<Fact>]
let ``A join and an interpolation whose operands come from inlining are one literal`` () =
    let source =
        normalized """def greet: string -> string = { name -> "Hello, " ++ name }

def count: int, bool -> string = { n, fine -> "{n} items, ok: {fine}" }

println(greet("you"))
println(count(3, true))
"""
    let wat = transpileWat source
    Assert.Equal(0, countOccurrences "call $__nanyx_string_concat" wat)
    Assert.Equal(0, countOccurrences "call $__nanyx_string_alloc" wat)
    Assert.Contains("Hello, you\\0a", wat)
    Assert.Contains("3 items, ok: true\\0a", wat)
    runSource source |> assertRan "Hello, you\n3 items, ok: true\n"

[<Theory>]
[<InlineData("add(9_223_372_036_854_775_807, 1)", "call $__nanyx_int_add")>]
[<InlineData("floored(1, 0)", "call $__nanyx_int_floor_div")>]
[<InlineData("floored(-9_223_372_036_854_775_807 - 1, -1)", "call $__nanyx_int_floor_div")>]
let ``Arithmetic on known ints that would stop the program is left to stop it when it runs`` (expression: string, call: string) =
    let source =
        normalized $"""def add: int, int -> int = {{ a, b -> a + b }}

def floored: int, int -> int = {{ a, b -> a // b }}

println("before")
println({expression})
"""
    Assert.Contains(call, start source)
    let outcome = runSource source
    Assert.Equal(1, outcome.ExitCode)
    Assert.Equal("before\n", outcome.StandardOutput)
    Assert.StartsWith("Runtime error:", outcome.StandardError)

[<Fact>]
let ``A call whose result is compared with a literal still runs, in its place`` () =
    let source =
        normalized """def noisy: [Console] int -> int = { n ->
  println("called")
  n
}

println(noisy(1) < 2)
"""
    runSource source |> assertRan "called\ntrue\n"
