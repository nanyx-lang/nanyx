/// `scan` (#3495), run: a string read by a template into a record of its holes, or the `BadScan` that says where it
/// stops matching.
module TranspilerWasmTests.Features.Strings.RunScanFunction

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - scan reads a string into a record of its holes`` () =
    runSource
        """match "Ann: 32" \scan("{name}: {age:d}")
  | #some(person) -> println("{person.name} is {person.age}")
  | #badScan(bad) -> println("at {bad.at}: {bad.expected}")

println(scan("x=5", "{_}={(n: int)}"))
println(scan("# hi", "# {_}"))
"""
    |> assertRan "Ann is 32\n#some(n = 5)\n#some()\n"

[<Fact>]
let ``Run - scan says where the text stops matching the template`` () =
    runSource
        """def show = { (result: #some(a) | #badScan(BadScan)) ->
  match result
    | #some(_) -> println("read")
    | #badScan(bad) -> println("{bad.at}: {bad.expected}")
}

show(scan("Bob: old", "{name}: {age:d}"))
show(scan("Bob 7", "{name}: {age:d}"))
show(scan("Bob: 7!", "{name}: {age:d}."))
show(scan("x=q", "{_}={(n: int)}"))
show(scan("#2026", "${n:d}"))
show(scan("2026-11-0x", "{y:04d}-{m:02d}-{d:02d}"))
show(scan("20261", "{y:04d}{m:02d}"))
show(scan("202", "{y:04d}{m:02d}"))
"""
    |> assertRan
        """5: a value of `int` written by `d`
0: text with `: ` after it
7: `.` to end the text
2: a value of `int`
0: `$`
8: a value of `int` written by `02d`
4: a value of `int` written by `02d`
3: 4 characters for a hole
"""

[<Fact>]
let ``Run - the list's scan still folds`` () =
    runSource "println([1, 2, 3] \\scan(0) { + })\n" |> assertRan "[0, 1, 3, 6]\n"
