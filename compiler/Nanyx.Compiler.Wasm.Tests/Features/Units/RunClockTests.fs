/// A `Time` written as a clock by a spec whose type is `t` (#3790): `[d.][h:]m:ss`, with `0` and a width choosing
/// leading zeros and hours, a precision for the seconds' fraction, and read back by a string pattern and `scan`.
module TranspilerWasmTests.Features.Units.RunClock

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - t, 0t, 08t and 8t write each time as the table in the docs has it`` () =
    runSource
        """def row: Time(int) -> string = { d -> "{d:t}|{d:0t}|{d:08t}|{d:8t}|" }

for [5s, 330s, 6330s, 90061s] | d -> println(row(d))
"""
    |> assertRan
        "0:05|00:05|00:00:05|    0:05|\n5:30|05:30|00:05:30|    5:30|\n1:45:30|01:45:30|01:45:30| 1:45:30|\n1.01:01:01|1.01:01:01|1.01:01:01|1.01:01:01|\n"

[<Fact>]
let ``Run - a precision is the seconds' digits after the point, and with none the clock has as many as it needs`` () =
    runSource
        """def asFloat: Time(float) -> Time(float) = { t -> t }

println("{330s:.1t} {330s:.3t} {50us:t} {1500ms:t} {asFloat(1.25s):t} {asFloat(90.0s):t}")
"""
    |> assertRan "5:30.0 5:30.000 0:00.00005 0:01.5 0:01.25 1:30\n"

[<Fact>]
let ``Run - a time is rounded before it is taken apart, and a negative one has one minus in front`` () =
    runSource
        """println("{119960ms:.0t} {3599.96s:.1t} {-330s:t} {-5s:0t} {-5s:9t}|")
"""
    |> assertRan "2:00 1:00:00.0 -5:30 -00:05     -0:05|\n"

[<Fact>]
let ``Run - a string pattern and scan read back what t writes, and only that`` () =
    runSource
        """def read: string -> string = {
  | "took {d:t} in all" -> "{d}"
  | _ -> "no"
}

def padded: string -> string = {
  | "[{d:08t}]" -> "{d}"
  | _ -> "no"
}

println(read("took 1:45:30 in all"))
println(read("took 1.01:01:01 in all"))
println(read("took 05:30 in all"))
println(padded("[00:05:30]"))
println(padded("[5:30]"))
println(scan("    0:05", "{d:8t}"))
println(scan("0:00.00005", "{d:t}"))
println(scan("5:30.0", "{d:.1t}"))
match scan("5:3", "{d:t}")
  | #badScan(bad) -> println("bad at {bad.at}: {bad.expected}")
  | _ -> println("read")
"""
    |> assertRan
        "6330s\n90061s\nno\n330s\nno\n#some(d = 5s)\n#some(d = 50us)\n#some(d = 330s)\nbad at 2: a value of `Time` written by `t`\n"

/// A program's own `Length`, with a mile, so that a `Time / Length` is a pace.
let private length =
    """dimension Length
@storageUnit unit mm: Length
@baseUnit unit m: Length = 1000mm
unit km: Length = 1000m
unit mi: Length = 1_609_344mm
dimension Pace = Time / Length
"""

[<Fact>]
let ``Run - t writes a pace as the time per one of the unit after the slash, or of the denominator's display unit`` () =
    runSource (
        length
        + """
def x = 390s / 1mi
println("{x:t /mi} {x:.0t /km} {x:.3t} {x:t /km} {x:.1t /mi} {x:0t /mi}|{x:8t /mi}|{x:08t /mi}|")
"""
    )
    |> assertRan "6:30/mi 4:02/km 0:00.242/m 4:02.334764973/km 6:30.0/mi 06:30/mi|    6:30/mi|00:06:30/mi|\n"

[<Fact>]
let ``Run - a string pattern and scan read a pace back by the unit its spec names`` () =
    runSource (
        length
        + """
def pace: string -> string = {
  | "at {(x: Pace(float)):t /mi}" -> "{x:.0t /km}"
  | _ -> "no"
}

println(pace("at 6:30/mi"))
println(pace("at 6:30/km"))
"""
    )
    |> assertRan "4:02/km\nno\n"