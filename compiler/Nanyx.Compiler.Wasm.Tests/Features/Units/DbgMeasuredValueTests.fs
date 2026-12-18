/// `dbg` writes a measured value as its `toString` does, in the units the program's module sees (see `MeasuredText`):
/// so do the debugger's locals, a test's output and live mode, which write values through the same printers.
module TranspilerWasmTests.Features.Units.DbgMeasuredValues

open Xunit
open TranspilerWasmTestHelpers

/// Asserts that `dbg` writes each of `values`, the Nanyx expressions after `definitions`, as `toString` does, `written`.
let private writtenAlike (definitions: string) (values: string list) (written: string list) =
    let source =
        definitions
        + (values |> List.map (fun value -> $"dbg({value})\n") |> String.concat "")
        + (values |> List.map (fun value -> $"println({value})\n") |> String.concat "")
    let firstDbg = (definitions.Split '\n').Length
    runSource (normalized source)
    |> assertRanWithDbg
        (written |> List.map (fun line -> line + "\n") |> String.concat "")
        (written |> List.mapi (fun index line -> $"[main.nyx:{firstDbg + index}] {line}\n") |> String.concat "")

let private units =
    """dimension Length

unit mm: Length
@baseUnit unit m: Length = 1_000mm
unit km: Length = 1_000m

dimension Speed = Length / Time

unit kmh: Speed = 1km / 1hr

def asFloat: Time(float) -> Time(float) = { t -> t }
def same: Time(a) -> Time(a) = { t -> t }

"""

[<Fact>]
let ``An int is written in the largest unit it is a whole number of, and zero in the display unit`` () =
    writtenAlike units [ "1500ms"; "120s"; "0s"; "2km"; "[1s, 2min]"; "(t = 3hr, d = 5km)" ] [ "1500ms"; "2min"; "0s"; "2km"; "[1s, 2min]"; "(d = 5km, t = 3hr)" ]

[<Fact>]
let ``A float is written in the largest unit its magnitude is at least 1 of`` () =
    writtenAlike units [ "asFloat(1.5s)"; "asFloat(16.5ms)"; "asFloat(120s)"; "asFloat(0s)" ] [ "1.5s"; "16.5ms"; "2.0min"; "0.0s" ]

[<Fact>]
let ``A derived dimension's value is written in its parts' display units, or storage units where it is no whole number of them`` () =
    writtenAlike units [ "90kmh"; "1m / 1s"; "100.0m / 9.58s"; "1500mm * 1mm"; "2000mm * 1000mm" ] [ "25.0m/s"; "1.0m/s"; "10.438413361169102m/s"; "1500mm*mm"; "2m*m" ]

// A generic function's `toString` of a `Time(a)` has only `ToString(a)`, and writes nanoseconds; `dbg` is specialised at
// the storage, and writes the unit an `int`'s `toString` chooses.
[<Fact>]
let ``A value a generic function holds is written in a unit chosen for its storage`` () =
    writtenAlike units [ "same(1500ms)"; "same(asFloat(1.5s))" ] [ "1500ms"; "1.5s" ]
