/// String patterns (#3494), run: `"{name}: {age:d}"` matches a string its text and holes could have written, and binds
/// what each hole reads.
module TranspilerWasmTests.Features.Matching.RunStringPatterns

open Xunit
open TranspilerWasmTestHelpers

/// Runs `source` with its memory checked, and asserts it printed `expected`. Both are normalised to `\n`, and the
/// line break that starts `expected` is left out.
let private printsAs (expected: string) (source: string) =
    runSource (source.ReplaceLineEndings "\n") |> assertRan (expected.ReplaceLineEndings("\n").TrimStart('\n'))

[<Fact>]
let ``Run - a string pattern binds its holes, and a typed hole matches only what reads`` () =
    """
def describe = { (line: string) ->
  match line
    | "{name}: {age:d}" -> "{name} is {age + 1} next year"
    | "# {_}" -> "a comment"
    | _ -> "unrecognised"
}

println(describe("Ann: 32"))
println(describe("Bob: old"))
println(describe("# hi"))
println(describe("Ann: 032"))
"""
    |> printsAs """
Ann is 33 next year
unrecognised
a comment
unrecognised
"""

[<Fact>]
let ``Run - each hole runs to the first place the text after it is, with no backtracking`` () =
    """
def split = { (s: string) ->
  match s
    | "{key}: {value}" -> "{key} | {value}"
    | _ -> "no"
}

def age = { (s: string) ->
  match s
    | "{name}: {n:d}" -> "{n}"
    | _ -> "no"
}

println(split("a: b: 3"))
println(age("a: b: 3"))
"""
    |> printsAs """
a | b: 3
no
"""

[<Fact>]
let ``Run - the last hole runs to the text that ends the string`` () =
    """
match "data.tar.csv"
  | "{name}.csv" -> println(name)
  | _ -> println("no")

match "data.csv.bak"
  | "{name}.csv" -> println(name)
  | _ -> println("no")
"""
    |> printsAs """
data.tar
no
"""

[<Fact>]
let ``Run - a hole with a width reads that many characters when another hole is straight after it`` () =
    """
def month = { (s: string) ->
  match s
    | "{year:04d}{month:02d}" -> "{year}/{month}"
    | _ -> "no"
}

println(month("202611"))
println(month("2026x1"))
"""
    |> printsAs """
2026/11
no
"""

[<Fact>]
let ``Run - a string pattern works in an is, nested, and in a list of segments`` () =
    """
if "x=5" is "{key}={value}" then println("{key} is set to {value}")

match #some("3-4")
  | #some("{a:d}-{b:d}") -> println(a + b)
  | _ -> println("no")

def route = { (segments: list(string)) ->
  match segments
    | ["todos"] -> "all"
    | ["todos", "{id:d}"] -> "todo {id}"
    | ["reports", "{year:04d}-{month:02d}.csv"] -> "report {month}/{year}"
    | ["files", ...rest] -> "files {rest}"
    | _ -> "404"
}

println(route(["todos", "17"]))
println(route(["todos", "abc"]))
println(route(["reports", "2026-11.csv"]))
println(route(["files", "a", "b"]))
"""
    |> printsAs """
x is set to 5
7
todo 17
404
report 11/2026
files [a, b]
"""

[<Fact>]
let ``Run - a hole reads the type written for it, through FromString without a spec`` () =
    """
type Id = (n: int)

def Id.fromString: string -> #some(Id) | #invalidId = { s ->
  match int.fromString(s)
    | #some(n) -> #some(Id(n = n))
    | _ -> #invalidId
}

def read = { (s: string) ->
  match s
    | "#{(id: Id)} at {(x: float):.1f}" -> "{id.n} at {x}"
    | _ -> "no"
}

println(read("#7 at 2.5"))
println(read("#x at 2.5"))
println(read("#7 at 2.50"))
"""
    |> printsAs """
7 at 2.5
no
no
"""

[<Fact>]
let ``Run - braces escaped in a string pattern are its text`` () =
    """
match "\{a\}"
  | "\{{inner}\}" -> println(inner)
  | _ -> println("no")
"""
    |> printsAs """
a
"""

[<Fact>]
let ``Run - an int hole doesn't match a number past int's range, and the next arm is taken`` () =
    // It was read with an int that overflowed, which stopped the program (#3508).
    """
def read = { (s: string) ->
  match s
    | "{n:d}" -> "an int, {n}"
    | _ -> "not an int"
}

def readFloat = { (s: string) ->
  match s
    | "{n:e}" -> "an int, {n}"
    | _ -> "not an int"
}

println(read("99999999999999999999"))
println(read("9223372036854775808"))
println(read("-9223372036854775808"))
println(read("-9223372036854775809"))
println(readFloat("1e300"))
"""
    |> printsAs """
not an int
not an int
an int, -9223372036854775808
not an int
not an int
"""
