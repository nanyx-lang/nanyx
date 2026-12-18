/// A `for` loop over an `Interval(int)` value, counted through with its bounds as a range written in place is (#3627,
/// see the compiler's `Loops.inferFor`), rather than its lambda called through `Iterable` for each value.
module TranspilerWasmTests.Features.Loops.RunIntervalLoops

open Xunit
open TranspilerWasmTestHelpers

let private program =
    normalized """def counted: Interval(int) -> int = { iv ->
  memory {
    mut total = 0
    for iv | i -> total := total + i
    total
  }
}

def byLoop: Interval(int) -> int = { iv ->
  memory {
    mut total = 0
    Interval.loop(
      iv
      { i ->
        total := total + i
        #continue
      }
    )
    total
  }
}

def inPlace: int -> int = { n ->
  memory {
    mut total = 0
    for 0..<n | i -> total := total + i
    total
  }
}

def viaInterval: int -> int = { n -> counted(0..<n) }

def viaClosure: int -> int = { n -> byLoop(0..<n) }
"""

[<Fact>]
let ``A loop over an interval value is as much work as one over the range written in place, and less than a closure per value`` () =
    use program = instantiateWasm program []
    Assert.Equal(program.Call("inPlace", 1000), program.Call("viaInterval", 1000))
    Assert.Equal(program.Call("viaClosure", 1000), program.Call("viaInterval", 1000))
    let inPlace, interval, closure = program.Work("inPlace", 1000), program.Work("viaInterval", 1000), program.Work("viaClosure", 1000)
    // Reading the bounds costs a little, once, and counting up to a last value it includes a little each time round, as
    // a range in place written with `..` does.
    Assert.True(float interval < 1.15 * float inPlace, $"the interval took {interval} fuel, the range in place {inPlace}")
    Assert.True(2UL * interval < closure, $"the interval took {interval} fuel, a closure per value {closure}")

[<Theory>]
[<InlineData("0..<5", "0 1 2 3 4 ")>]
[<InlineData("3..5", "3 4 5 ")>]
[<InlineData("(int.maxValue - 2)..", "9223372036854775805 9223372036854775806 9223372036854775807 ")>]
[<InlineData("5..<5", "")>]
[<InlineData("5..3", "")>]
[<InlineData("Interval(start = #excluding(int.maxValue), end = #open)", "")>]
[<InlineData("Interval(start = #excluding(1), end = #excluding(4))", "2 3 ")>]
[<InlineData("Interval(start = #including(int.minValue), end = #excluding(int.minValue))", "")>]
[<InlineData("Interval(start = #excluding(int.maxValue - 1), end = #including(int.maxValue))", "9223372036854775807 ")>]
let ``A loop over an interval value counts the values Interval.loop gives`` (interval: string, printed: string) =
    let source =
        normalized $"""def show: Interval(int) -> string = {{ iv ->
  memory {{
    mut text = ""
    for iv | i -> text := text ++ "{{i}} "
    text
  }}
}}

println(show({interval}) ++ "|")
"""
    runSource source |> assertRan $"{printed}|\n"

[<Fact>]
let ``A loop over an interval with no start crashes, as Interval.loop does`` () =
    let source =
        normalized """def show: [Console] Interval(int) -> () = { iv -> for iv | i -> println(i) }

show(Interval(start = #open, end = #including(3)))
"""
    let outcome = runSource source
    Assert.NotEqual(0, outcome.ExitCode)
    Assert.Contains("An interval with no start can't be counted through: give it a start", outcome.StandardError)
