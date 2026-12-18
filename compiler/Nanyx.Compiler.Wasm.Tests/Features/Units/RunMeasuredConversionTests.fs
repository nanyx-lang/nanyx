/// Conversions marked `@keepsDimension` at run time (#3674): a measured value converted to another storage is the same
/// number of default storage units, converted as a number is.
module TranspilerWasmTests.Features.Units.RunMeasuredConversion

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a measured value converts to another storage and back, called and piped`` () =
    let source =
        normalized """def clock: Time(float) -> string = { t ->
  "{t:g [hr:]min:s}"
}

def took: Time(int) = 15575s
def half: Time(float) = 2.5ns

println(clock(int.toFloat(took)))
println(clock(took \toFloat))
println(float.toInt(half, #round))
println(half \toInt(#floor))
println(took \toFloat \toInt(#round) == took)
"""
    runSource source |> assertRan "4:19:35\n4:19:35\n3ns\n2ns\ntrue\n"
