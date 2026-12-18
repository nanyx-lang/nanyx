/// How a `match`'s arms are tested (#3649, see "Matches" on the WebAssembly deep dive): an arm that always matches
/// without a test, the alternatives of an arm with one condition and the body once, and a set of literals as a range or
/// a mask. The functions are a library's, so that nothing is inlined into a caller that knows the value matched.
module TranspilerWasmTests.Features.Matching.MatchArms

open Xunit
open TranspilerWasmTestHelpers

let private library =
    normalized """import nanyx/text

def isVowel: char -> bool = { c ->
  match c
    | "a" | "e" | "i" | "o" | "u" -> true
    | _ -> false
}

def isVowelCode: int -> bool = { c ->
  match c
    | 97 | 101 | 105 | 111 | 117 -> true
    | _ -> false
}

def isVowelEach: int -> bool = { c -> c == 97 or c == 101 or c == 105 or c == 111 or c == 117 }

def isDigit: int -> bool = { c ->
  match c
    | 48 | 49 | 50 | 51 | 52 | 53 | 54 | 55 | 56 | 57 -> true
    | _ -> false
}

def name: int -> string = { n ->
  match n
    | 1 | 3 -> "odd"
    | 2 -> "two"
    | x -> "other {x}"
}

def vowelsFrom: int, int -> int = { n, count ->
  if n == 0 then count else vowelsFrom(n - 1, if isVowelCode(n % 128) then count + 1 else count)
}

def vowelsEachFrom: int, int -> int = { n, count ->
  if n == 0 then count else vowelsEachFrom(n - 1, if isVowelEach(n % 128) then count + 1 else count)
}

def vowels: int -> int = { n -> vowelsFrom(n, 0) }

def vowelsEach: int -> int = { n -> vowelsEachFrom(n, 0) }
"""

[<Fact>]
let ``The vowel match is one test and one body, and its last arm no test at all`` () =
    let body = functionText "isVowel" (transpileWat library)
    Assert.Equal(1, countOccurrences "(if" body)
    Assert.Equal(1, countOccurrences "(then\n        i32.const 1" body)
    Assert.Equal(0, countOccurrences "i32.eq" body)
    Assert.Equal(0, countOccurrences "unreachable" body)

[<Fact>]
let ``Every literal from the least to the greatest is tested as a range`` () =
    let body = functionText "isDigit" (transpileWat library)
    Assert.Equal(1, countOccurrences "i64.le_u" body)
    Assert.Equal(0, countOccurrences "i64.eq" body)

[<Fact>]
let ``Alternatives of an arm with an arm after them test each literal, and the arm that binds a name is not tested`` () =
    let body = functionText "name" (transpileWat library)
    Assert.Equal(2, countOccurrences "(if" body)
    Assert.Equal(3, countOccurrences "i64.eq" body)
    Assert.Equal(1, countOccurrences "i32.or" body)
    Assert.Equal(0, countOccurrences "unreachable" body)

[<Fact>]
let ``What the matches give is unchanged`` () =
    let source =
        library
        + normalized """
println("{isVowel("a")} {isVowel("b")} {isVowel("u")} {isVowel("A")}")
println("{isVowelCode(97)} {isVowelCode(96)} {isVowelCode(118)} {isVowelCode(-5)} {isVowelCode(160)}")
println("{isDigit(48)} {isDigit(57)} {isDigit(47)} {isDigit(58)} {isDigit(-1)}")
println("{name(1)} {name(2)} {name(3)} {name(4)}")
"""
    runSource source
    |> assertRan "true false true false\ntrue false false false false\ntrue true false false false\nodd two odd other 4\n"

[<Fact>]
let ``The vowel match as a mask is less work than testing each vowel in turn`` () =
    use program = instantiateWasm library []
    Assert.Equal(program.Call("vowelsEach", 1280), program.Call("vowels", 1280))
    Assert.True(program.Work("vowels", 1280) < program.Work("vowelsEach", 1280))
