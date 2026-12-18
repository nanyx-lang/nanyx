/// A measured value stored as a `float` is written as the shortest text that reads back, through its unit, as the value
/// it was written from (#3299), as a plain `float` is.
module TranspilerWasmTests.Features.Units.RunFloatQuantityReadBack

open Xunit
open TranspilerWasmTestHelpers

let private units =
    """def time: Time(float) -> Time(float) = { t -> t }
"""

/// The values written, each made by arithmetic that rounds, or with no exact number of the unit it is written in: some
/// with no `float` of their largest unit that reads back as them, as an hour over 27 has none of minutes.
let private values =
    [ "time(0.1s) + time(0.2s)"
      "time(1.0ns) / 3.0"
      "time(-1.0s) / 3.0"
      "time(0.1ms) * 3.0"
      "time(1.5s)"
      "time(120.0s)"
      "time(0.30000000000000004s)"
      "time(1.0s) * 1.0e20"
      for n in 3..30 do
          for whole in [ "1.0s"; "7.0ms"; "1.0hr" ] do
              $"time({whole}) / {n}.0" ]

[<Fact>]
let ``Run - each float quantity's text reads back as the same value`` () =
    let writing = units + (values |> List.map (fun value -> $"println({value})\n") |> String.concat "")
    let written = runSource (normalized writing)
    Assert.Equal("", written.StandardError)
    let texts = written.StandardOutput.TrimEnd('\n').Split('\n') |> List.ofArray
    Assert.Equal(values.Length, texts.Length)
    let reading =
        units
        + (List.zip values texts |> List.map (fun (value, text) -> $"println(({value}) == ({text}))\n") |> String.concat "")
    runSource (normalized reading) |> assertRan (String.replicate values.Length "true\n")

[<Fact>]
let ``Run - a float quantity with no exact number of its unit is written with the digits that tell it apart`` () =
    let source = units + """println(time(0.30000000000000004s))
println(time(1.5s))
println(time(120.0s))
println(time(0.1s) + time(0.2s))
"""
    runSource (normalized source) |> assertRan "300.00000000000006ms\n1.5s\n2.0min\n300.0ms\n"
