/// A release build leaves out the overflow check of a `+`, `-` or `*` on ints whose operands are in ranges that can't
/// overflow it (see `CoreIrIntRanges`). The tests count the checks left in a function, then try a great many made-up
/// functions at the edges of an int, where a check left out by mistake shows as a different answer from a debug build's.
module TranspilerWasmTests.Features.Numbers.IntRanges

open System
open Xunit
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

let private release = { WasmOptions.Default with Release = true }

/// How many checked operators `wat` has, each of which calls its helper where its result doesn't fit.
let private checksIn (wat: string) =
    [ "add"; "sub"; "mul" ] |> List.sumBy (fun operation -> countOccurrences $"call $__nanyx_int_{operation}" wat)

/// How many checked operators the function `f` of `source` has, compiled with `options`.
let private checks (options: WasmOptions) (source: string) =
    transpileWatWith options (normalized source) |> functionText "f" |> checksIn

/// `body` as the body of `f`, whose parameters are the ints `n` and `m` and the array `xs`. Nothing in the module calls it.
let private f (body: string) = $"def f: int, int, Array(int) -> int = {{ n, m, xs ->\n{body}\n}}\n"

[<Theory>]
[<InlineData("below another", "  if n < m then n + 1 else 0")>]
[<InlineData("above another", "  if n > m then n - 1 else 0")>]
[<InlineData("below another, the other way round", "  if m > n then n + 1 else 0")>]
[<InlineData("not at least another", "  if n >= m then 0 else n + 1")>]
[<InlineData("not `not` below another", "  if not (n < m) then 0 else n + 1")>]
[<InlineData("in range of an array", "  if n >= 0 and n < array.length(xs) then n * 4 + 3 else 0")>]
[<InlineData("not out of range of an array", "  if n < 0 or n >= array.length(xs) then 0 else n * 4 + 3")>]
[<InlineData("a test given a name", "  def small = n < m\n  if small then n + 1 else 0")>]
[<InlineData("a length", "  array.length(xs) * 8 + 7")>]
[<InlineData("a remainder", "  n % 16 + 1")>]
[<InlineData("a quotient", "  n // 4 % 1000 * 1000")>]
[<InlineData("some bits", "  int.bitAnd(n, 255) * 256 + int.bitAnd(m, 255)")>]
[<InlineData("a shift", "  int.shiftRight(n, 1) + int.shiftRight(m, 1)")>]
[<InlineData("nothing added", "  n + 0")>]
[<InlineData("from a branch", "  def step = if n == m then 1 else 2\n  step * 3 + 1")>]
[<InlineData("from a match", "  def step = match n\n    | 1 -> 10\n    | _ -> 20\n  step - 5")>]
[<InlineData("matched by a range", "  match n\n    | 1..9 -> n * 10\n    | _ -> 0")>]
[<InlineData("not the smallest of what is left", "  if n < 0 then 0 else if n == 0 then 1 else 1 - n")>]
let ``Release - an operator whose result always fits has no check`` (_what: string, body: string) =
    Assert.NotEqual(0, checks WasmOptions.Default (f body))
    Assert.Equal(0, checks release (f body))

[<Theory>]
[<InlineData("a parameter", "  n + 1")>]
[<InlineData("at most another", "  if n <= m then n + 1 else 0")>]
[<InlineData("not below another", "  if n < m then 0 else n + 1")>]
[<InlineData("not another", "  if n != m then n + 1 else 0")>]
[<InlineData("the wrong way", "  if n < m then n - 1 else 0")>]
[<InlineData("one of two tests", "  if n < 0 or m > 3 then n + 1 else 0")>]
[<InlineData("not both of two tests", "  if n > 0 and m > 3 then 0 else n + 1")>]
[<InlineData("after the test", "  def low = if n < m then 1 else 2\n  n + low")>]
[<InlineData("a remainder by a parameter", "  n % m + n")>]
[<InlineData("two array elements", "  (xs(0) ?? 0) + (xs(1) ?? 0)")>]
[<InlineData("0 less a parameter", "  0 - n")>]
[<InlineData("all the bits", "  int.bitAnd(n, -2) + 5")>]
[<InlineData("too large for the range", "  if n >= 0 and n < array.length(xs) then n * 4294967296 else 0")>]
let ``Release - an operator that can overflow keeps its check`` (_what: string, body: string) =
    Assert.Equal(1, checks release (f body))

[<Fact>]
let ``Release - the ints a for counts through are in its range`` () =
    let source (last: string) =
        $"def f: int -> int = {{ n ->\n  memory {{\n    mut last = 0\n    for 1..{last} | i -> last := i * 8\n    last\n  }}\n}}\n"
    Assert.Equal(0, checks release (source "1000"))
    Assert.Equal(1, checks release (source "n"))

[<Fact>]
let ``Release - a cell's test says nothing of it once it changes`` () =
    let source =
        "def f: int -> int = { n ->\n  memory {\n    mut at = n\n    if at < 10 then\n      at := int.maxValue\n      at + 1\n    else 0\n  }\n}\n"
    let program = instantiateWat (transpileWatWith { checkedOptions with Release = true } (normalized source)) []
    use _ = program
    Assert.Equal(Some 0L, program.CallInt("f", 10L))
    Assert.Equal(None, program.CallInt("f", 9L))

/// Ints around those where an operator starts to overflow.
let private edges =
    [| Int64.MinValue + 1L; -4611686018427387904L; -3037000500L; -2147483649L; -2L; -1L; 0L; 1L; 2L; 3L; 7L; 64L; 255L
       2147483647L; 4294967296L; 3037000500L; 4611686018427387904L; Int64.MaxValue - 1L; Int64.MaxValue |]

/// A function of one int made up with `random`, named `name`: a few `def`s, each worked out from those before it, that
/// test ints against each other and add, subtract and multiply them on either side of the test.
let private madeUp (random: Random) (name: string) : string =
    let pick (choices: 'a array) = choices.[random.Next choices.Length]
    let literal () = if random.Next 2 = 0 then $"({random.Next(-20, 20)})" else $"({pick edges})"
    let rec whole (names: string array) (depth: int) : string =
        let part () = whole names (depth - 1)
        match (if depth = 0 then random.Next 4 else random.Next 15) with
        | 0 -> literal ()
        | 1
        | 2
        | 3 -> pick names
        | 4
        | 5
        | 6
        | 7 -> let op = pick [| "+"; "-"; "*" |] in $"({part ()} {op} {part ()})"
        | 8 -> let op, by = pick [| "%"; "//" |], pick [| 1L; 2L; 10L; 64L; -3L; Int64.MaxValue |] in $"({part ()} {op} ({by}))"
        | 9 -> let op = pick [| "bitAnd"; "bitOr"; "bitXor" |] in $"int.{op}({part ()}, {part ()})"
        | 10 -> let op, by = pick [| "shiftRight"; "shiftRightUnsigned" |], pick [| 0; 1; 8; 63; 64 |] in $"int.{op}({part ()}, {by})"
        | 11 -> $"(if {test names 1} then {part ()} else {part ()})"
        // An operator on what was just tested, near where it overflows.
        | _ ->
            let tested, by = pick names, pick [| 1L; 2L; 3L; -1L; -2L |]
            let compared, op = pick [| "<"; "<="; ">"; ">="; "=="; "!=" |], pick [| "+"; "-"; "*" |]
            let limit = if random.Next 2 = 0 then literal () else $"({pick [| Int64.MinValue + 1L; Int64.MinValue + 2L; Int64.MaxValue - 1L; Int64.MaxValue |]})"
            $"(if {tested} {compared} {limit} then {tested} {op} ({by}) else {part ()})"
    and test (names: string array) (depth: int) : string =
        match (if depth = 0 then 0 else random.Next 5) with
        | 0
        | 1 ->
            let op = pick [| "<"; "<="; ">"; ">="; "=="; "!=" |]
            let left, right = pick names, (if random.Next 3 = 0 then pick names else literal ())
            if random.Next 2 = 0 then $"{left} {op} {right}" else $"{right} {op} {left}"
        | 2 -> $"not ({test names (depth - 1)})"
        | 3 -> $"({test names (depth - 1)}) and ({test names (depth - 1)})"
        | _ -> $"({test names (depth - 1)}) or ({test names (depth - 1)})"
    let defs, names =
        ((List.empty, [| "n" |]), [ 1 .. 4 ])
        ||> List.fold (fun (defs, names) index ->
            let name = $"v{index}"
            $"  def {name}: int = {whole names 2}\n" :: defs, Array.append names [| name |])
    $"def {name}: int -> int = {{ n ->\n{defs |> List.rev |> String.concat String.Empty}  {whole names 2}\n}}\n"

[<Theory>]
[<InlineData(1)>]
[<InlineData(2)>]
[<InlineData(3)>]
[<InlineData(4)>]
let ``Release - made-up functions give what a debug build gives, and overflow where it does`` (seed: int) =
    let random = Random seed
    let names = [ for index in 1..60 -> $"made{index}" ]
    let source = names |> List.map (madeUp random) |> String.concat "\n"
    let compiled (isRelease: bool) = transpileWatWith { checkedOptions with Release = isRelease } (normalized source)
    let debugWat, releaseWat = compiled false, compiled true
    // Unless many checks are left out, and many kept, the comparison says little.
    Assert.True(checksIn releaseWat < checksIn debugWat - 40, $"{checksIn debugWat} checks in a debug build, and {checksIn releaseWat} in a release build")
    use debugBuild = instantiateWat debugWat []
    use releaseBuild = instantiateWat releaseWat []
    let results = [ for name in names do for value in Array.append [| Int64.MinValue |] edges -> name, value, debugBuild.CallInt(name, value), releaseBuild.CallInt(name, value) ]
    Assert.Empty(results |> List.filter (fun (_, _, expected, actual) -> expected <> actual))
    let stopped = results |> List.filter (fun (_, _, expected, _) -> expected.IsNone) |> List.length
    Assert.InRange(stopped, results.Length / 20, results.Length * 19 / 20)
