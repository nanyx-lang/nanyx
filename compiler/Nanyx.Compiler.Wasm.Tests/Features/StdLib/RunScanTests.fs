/// `Scan` (#3494), run: each type's `tryScan` reads back what its `tryFormat` writes by the same spec, and only that.
module TranspilerWasmTests.Features.StdLib.RunScan

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - each spec of the shared table reads back what it writes`` () =
    let literal (text: string) = "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("{", "\\{") + "\""
    // An `Instant`'s and a unit quantity's `Scan` are not written yet, and a `UInt64` reads up to the largest `int`.
    let read (typeName, value: string, _, outcome) =
        outcome = FormatSpecTable.Takes && not (List.contains typeName [ "Instant"; "Time"; "Time * Time" ]) && value <> "UInt64.maxValue"
    let rows = FormatSpecTable.rows |> List.filter read
    let source =
        "def same: a, a -> a = { x, _ -> x }\n\n"
        + "def law: [Format(a), Scan(a), Console] a, string -> () = { value, spec ->\n"
        + "  def text = format(value, spec)\n\n"
        + "  match tryScan(text, spec)\n"
        + "    | #some(back) -> println(if format(same(back, value), spec) == text then \"reads\" else \"differs: {text}\")\n"
        + "    | #badScan(bad) -> println(\"{text} at {bad.at}: {bad.expected}\")\n"
        + "}\n\n"
        + (rows |> List.map (fun (_, value, spec, _) -> $"law({value}, {literal spec})") |> String.concat "\n")
        + "\n"
    runSource source |> assertRan (rows |> List.map (fun _ -> "reads\n") |> String.concat "")

[<Fact>]
let ``Run - a float spec with no precision reads any number of digits after the point`` () =
    runSource
        """println(float.tryScan("5", "f"))
println(float.tryScan("5.5", "f"))
println(float.tryScan("5.000000", "f"))
println(float.tryScan("1,234.5", ",f"))
println(float.tryScan("0.30000000000000004", "f"))
println(float.tryScan("1.25e+03", "e"))
println(float.tryScan("1.250e+03", "e"))
println(float.tryScan("25%", "%"))
println(float.tryScan("25.0%", "%"))
println(float.tryScan("5", ".2f"))
println(int.tryScan("5", "f"))
println(int.tryScan("5.5", "f"))
println(if "5" is "{n:f}" then "{n}" else "no")
"""
    |> assertRan
        """#some(5.0)
#some(5.5)
#some(5.0)
#some(1234.5)
#some(0.30000000000000004)
#some(1250.0)
#some(1250.0)
#some(0.25)
#some(0.25)
#badScan((at = 1, expected = a value of `float` written by `.2f`, text = 5))
#some(5)
#badScan((at = 0, expected = a value of `int` written by `f`, text = 5.5))
5.0
"""

[<Fact>]
let ``Run - a spec reads only what it writes`` () =
    runSource
        """println(int.tryScan("00042", "05d"))
println(int.tryScan("7", "05d"))
println(int.tryScan("1234", ","))
println(int.tryScan("1,234", ","))
println(int.tryScan("0xff", "#x"))
println(int.tryScan("ff", "#x"))
println(int.tryScan("17", "+d"))
println(int.tryScan("+17", "+d"))
println(Int8.tryScan("300", "d"))
println(float.tryScan("3.14", ".2f"))
println(float.tryScan("3.1", ".2f"))
println(float.tryScan("25%", ".0%"))
println(string.tryScan("ab   ", "<5"))
println(string.tryScan("**ab**", "*^6"))
println(char.tryScan("é", ""))
println(bool.tryScan("  true", ">6"))
println(bool.tryScan("yes", ""))
"""
    |> assertRan
        """#some(42)
#badScan((at = 0, expected = a value of `int` written by `05d`, text = 7))
#badScan((at = 1, expected = a value of `int` written by `,`, text = 1234))
#some(1234)
#some(255)
#badScan((at = 0, expected = a value of `int` written by `#x`, text = ff))
#badScan((at = 0, expected = a value of `int` written by `+d`, text = 17))
#some(17)
#badScan((at = 0, expected = a value of `Int8` written by `d`, text = 300))
#some(3.14)
#badScan((at = 3, expected = a value of `float` written by `.2f`, text = 3.1))
#some(0.25)
#some(ab)
#some(ab)
#some(é)
#some(true)
#badScan((at = 0, expected = a value of `bool` written by ``, text = yes))
"""

[<Fact>]
let ``Run - an integer past its type's range is a bad scan, in any base, and int's minimum reads`` () =
    // Each crashed with an integer overflow, or a float out of `int`'s range (#3508).
    runSource
        """println(int.tryScan("99999999999999999999", "d"))
println(int.tryScan("9223372036854775807", "d"))
println(int.tryScan("-9223372036854775808", "d"))
println(int.tryScan("-9223372036854775809", "d"))
println(int.tryScan("ffffffffffffffff", "x"))
println(int.tryScan("-8000000000000000", "x"))
println(Int8.tryScan("99999999999999999999", "d"))
println(UInt64.tryScan("99999999999999999999", "d"))
println(int.tryScan("1e300", "e"))
"""
    |> assertRan
        """#badScan((at = 0, expected = a value of `int` written by `d`, text = 99999999999999999999))
#some(9223372036854775807)
#some(-9223372036854775808)
#badScan((at = 0, expected = a value of `int` written by `d`, text = -9223372036854775809))
#badScan((at = 0, expected = a value of `int` written by `x`, text = ffffffffffffffff))
#some(-9223372036854775808)
#badScan((at = 0, expected = a value of `Int8` written by `d`, text = 99999999999999999999))
#badScan((at = 0, expected = a value of `UInt64` written by `d`, text = 99999999999999999999))
#badScan((at = 0, expected = a value of `int` written by `e`, text = 1e300))
"""
