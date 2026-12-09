module TranspilerWasmTests.Features.Numbers.RunSizedFromString

open Xunit
open TranspilerWasmTestHelpers

/// A program that prints what `<typeName>.fromString` reads from each of `inputs`, the number or the type's tag.
let private readsProgram (typeName: string) (inputs: string list) =
    let lines =
        inputs
        |> List.map (fun input -> $"""  println(show({typeName}.fromString("{input}")))""")
        |> String.concat "\n"

    let source =
        """
def show = {
  | #some(n) -> "{n}"
  | #invalidTYPE -> "#invalidTYPE"
}

@entry
def main = {
LINES
}
"""
    source.ReplaceLineEndings("\n").Replace("TYPE", typeName).Replace("LINES", lines)

let private expected (lines: string list) = (lines |> String.concat "\n") + "\n"

[<Theory>]
[<InlineData("Int8", "-128", "127", "-129", "128")>]
[<InlineData("Int16", "-32768", "32767", "-32769", "32768")>]
[<InlineData("Int32", "-2147483648", "2147483647", "-2147483649", "2147483648")>]
[<InlineData("UInt8", "0", "255", "-1", "256")>]
[<InlineData("UInt16", "0", "65535", "-1", "65536")>]
[<InlineData("UInt32", "0", "4294967295", "-1", "4294967296")>]
[<InlineData("UInt64", "0", "18446744073709551615", "-1", "18446744073709551616")>]
let ``Run - a sized integer reads its range back from toString and nothing past it``
    (typeName: string, smallest: string, largest: string, belowSmallest: string, aboveLargest: string)
    =
    let tag = $"#invalid{typeName}"

    readsProgram typeName [ smallest; largest; belowSmallest; aboveLargest; ""; "-"; "abc"; "+7"; "1 " ]
    |> runSource
    |> assertRan (expected [ smallest; largest; tag; tag; tag; tag; tag; "7"; tag ])

[<Theory>]
[<InlineData("UInt8")>]
[<InlineData("UInt16")>]
[<InlineData("UInt32")>]
[<InlineData("UInt64")>]
let ``Run - an unsigned integer does not read a leading minus`` (typeName: string) =
    let tag = $"#invalid{typeName}"

    readsProgram typeName [ "-1"; "-0"; "0" ]
    |> runSource
    |> assertRan (expected [ tag; tag; "0" ])

[<Fact>]
let ``Run - Float32 reads what float reads, to the nearest Float32`` () =
    readsProgram "Float32" [ "1.5"; "-0.25"; "1e2"; "1e39"; ""; "-"; "abc" ]
    |> runSource
    |> assertRan (expected [ "1.5"; "-0.25"; "100.0"; "Infinity"; "#invalidFloat32"; "#invalidFloat32"; "#invalidFloat32" ])

[<Fact>]
let ``Run - the sized types read through FromString`` () =
    let source =
        """
def readAll: [FromString(a)] list(string) -> list(#some(a) | failure) = { texts ->
  list.map(texts, { text -> fromString(text) })
}

def showI32 = {
  | #some(n) -> "{n}"
  | #invalidInt32 -> "#invalidInt32"
}

def showU8 = {
  | #some(n) -> "{n}"
  | #invalidUInt8 -> "#invalidUInt8"
}

@entry
def main = {
  def i32s: list(#some(Int32) | #invalidInt32) = readAll(["-5", "x"])
  def u8s: list(#some(UInt8) | #invalidUInt8) = readAll(["200", "300"])
  println(list.map(i32s, showI32) \list.fold("", { acc, s -> acc ++ s ++ " " }))
  println(list.map(u8s, showU8) \list.fold("", { acc, s -> acc ++ s ++ " " }))
}
"""
    runSource (source.ReplaceLineEndings "\n")
    |> assertRan "-5 #invalidInt32 \n200 #invalidUInt8 \n"
