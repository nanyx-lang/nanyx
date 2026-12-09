module TranspilerWasmTests.Features.StdLib.Intervals

open Xunit
open TranspilerWasmTestHelpers

// The prelude's `Interval(a)`: the values of an ordered type between two ends (see the Intervals and ranges page).

[<Fact>]
let ``Run - an interval contains the values between its ends, as each end says`` () =
    let source =
        normalized """def i = Interval.of(1, 10)
println("{i \Interval.contains(10)} {Interval.between(1, 10) \Interval.contains(10)} {Interval.after(3) \Interval.contains(3)}")
println("{Interval.of(5, 1) \Interval.isEmpty} {Interval.between(5, 5) \Interval.isEmpty} {Interval.of(5, 5) \Interval.isEmpty} {Interval.from(5) \Interval.isEmpty}")
println("{Interval.before(Instant.epoch) \Interval.contains(Instant.epoch \shift(-1s))} {Interval.all \Interval.contains("z")}")
"""
    runSource source |> assertRan "true false false\ntrue true false false\ntrue true\n"

[<Fact>]
let ``Run - an interval starts after a value before it and ends before a value after it`` () =
    let source =
        normalized """println("{Interval.of(5, 10) \Interval.startsAfter(4)} {Interval.of(5, 10) \Interval.startsAfter(5)} {Interval.after(5) \Interval.startsAfter(5)} {Interval.all \Interval.startsAfter(0)}")
println("{Interval.of(1, 10) \Interval.endsBefore(11)} {Interval.of(1, 10) \Interval.endsBefore(10)} {Interval.between(1, 10) \Interval.endsBefore(10)} {Interval.from(1) \Interval.endsBefore(99)}")
"""
    runSource source |> assertRan "true false true false\ntrue false true false\n"

[<Fact>]
let ``Run - intervals intersect, overlap and join as their ends say`` () =
    let source =
        normalized """def i = Interval.of(1, 10)
println("{i \Interval.intersect(Interval.of(5, 20))} {i \Interval.intersect(Interval.between(-5, 5))} {i \Interval.intersect(Interval.of(20, 30)) \Interval.isEmpty}")
println("{Interval.of(1, 5) \Interval.overlaps(Interval.between(5, 9))} {Interval.between(1, 5) \Interval.overlaps(Interval.between(5, 9))}")
println("{Interval.of(1, 3) \Interval.hull(Interval.of(7, 9))} {Interval.of(1, 3) \Interval.hull(Interval.from(2))} {Interval.of(3, 1) \Interval.hull(Interval.of(7, 9))}")
println("{i \Interval.clamp(42)} {i \Interval.clamp(-3)} {i \Interval.clamp(4)} {Interval.from(5) \Interval.clamp(99)}")
println("{Interval.after(3)} {Interval.before(3)}")
"""
    runSource source
    |> assertRan "5..10 1..<5 true\ntrue false\n1..9 1.. 7..9\n10 1 4 99\nInterval(start = #excluding(3), end = #open) Interval(start = #open, end = #excluding(3))\n"

[<Fact>]
let ``Run - an interval's indices in a run start at the first it includes and end after the last, clamped into the run`` () =
    let source =
        normalized """def shown = { i ->
  "{i \Interval.startIndexIn(10)}-{i \Interval.endIndexIn(10)}"
}

println("{shown(2..<5)} {shown(2..5)} {shown(2..)} {shown(Interval.after(2))} {shown(Interval.before(3))} {shown(Interval.all)}")
println("{shown(-5..<3)} {shown(8..20)} {shown(12..)} {shown(5..2)} {shown(Interval.after(9))} {shown(Interval.after(-3))}")
"""
    runSource source |> assertRan "2-5 2-6 2-10 3-10 0-3 0-10\n0-3 8-10 10-10 5-3 10-10 0-10\n"

[<Fact>]
let ``Run - an interval's length is its end less its start, and it shifts by a delta`` () =
    let source =
        normalized """def start = Instant.epoch
println("{Interval.of(1, 10) \Interval.length} {Interval.of(10, 1) \Interval.length} {Interval.from(1) \Interval.length}")
println("{Interval.between(start, start \shift(90min)) \Interval.length}")
println("{Interval.of(1, 3) \Interval.shift(10)} {Interval.of(0.5, 1.5) \Interval.shift(-0.5)}")
"""
    runSource source |> assertRan "#some(9) #some(0) #unbounded\n#some(90min)\n11..13 0.0..1.0\n"

[<Fact>]
let ``Run - an interval of an Enumerable type is counted through by a for loop and as a sequence`` () =
    let source =
        normalized """for Interval.of(1, 3) | n -> println(n)
def first: char = "a"
def last: char = "d"
for Interval.between(first, last) | c -> println(c)
println(Interval.between(1, 4) \Interval.toSeq \seq.toList)
println(Interval.after(1) \Interval.toSeq \seq.take(3) \seq.toList)
println(Interval.of(3, 1) \Interval.toSeq \seq.toList)
"""
    runSource source |> assertRan "1\n2\n3\na\nb\nc\n[1, 2, 3]\n[2, 3, 4]\n[]\n"

[<Fact>]
let ``Run - an interval of a tag union walks every value and stops at the last`` () =
    let source =
        normalized """type Day = protected #mon | #tue | #wed

def Day.rank: Day -> int = { d ->
  match d
    | Day(#mon) -> 0
    | Day(#tue) -> 1
    | Day(#wed) -> 2
}

def Day.toString: Day -> string = { d -> list.at(["mon", "tue", "wed"], Day.rank(d)) \orCrash("no such day") }

def Day.next: Day -> #some(Day) | #last = { d ->
  match d
    | Day(#mon) -> #some(Day(#tue))
    | Day(#tue) -> #some(Day(#wed))
    | Day(#wed) -> #last
}

def Day.compare: Day, Day -> #less | #equal | #greater = { a, b -> int.compare(Day.rank(a), Day.rank(b)) }

for Interval.from(Day(#mon)) | d -> println(d)
println(Interval.after(Day(#mon)) \Interval.toSeq \seq.toList)
println(Interval.after(Day(#wed)) \Interval.toSeq \seq.toList)
println(seq[Day(#tue)..] \seq.toList)
"""
    runSource source |> assertRan "mon\ntue\nwed\n[tue, wed]\n[]\n[tue, wed]\n"

[<Fact>]
let ``Run - an interval of bools from false is both values`` () =
    let source =
        normalized """println(Interval.from(false) \Interval.toSeq \seq.toList)
for Interval.of(false, true) | b -> println(b)
println(Interval.after(true) \Interval.toSeq \seq.toList)
"""
    runSource source |> assertRan "[false, true]\nfalse\ntrue\n[]\n"

[<Fact>]
let ``Run - an interval from the last char or int ends there without crashing`` () =
    let source =
        normalized """def last: char = "\u{10FFFF}"
for Interval.from(last) | c -> println(char.toInt(c))
println(Interval.after(last) \Interval.toSeq \seq.toList)
println(Interval.from(int.maxValue - 1) \Interval.toSeq \seq.toList)
"""
    runSource source |> assertRan "1114111\n[]\n[9223372036854775806, 9223372036854775807]\n"

[<Fact>]
let ``Run - an interval is counted through in steps from its start, without drift`` () =
    let source =
        normalized """def start = Instant.epoch
println(Interval.of(0.0, 1.0) \Interval.by(0.25) \seq.toList)
println(Interval.between(0.0, 1.0) \Interval.by(0.25) \seq.toList)
println(Interval.of(0.0, 1.0) \Interval.by(0.1) \seq.toList \list.length)
println(Interval.between(start, start \shift(60min)) \Interval.by(15min) \seq.toList \list.length)
println(Interval.after(0) \Interval.by(5) \seq.take(3) \seq.toList)
"""
    runSource source |> assertRan "[0.0, 0.25, 0.5, 0.75, 1.0]\n[0.0, 0.25, 0.5, 0.75]\n11\n4\n[5, 10, 15]\n"

[<Fact>]
let ``Run - an interval with no start can't be counted through, and a step must move forward`` () =
    for counted in [ "for Interval.before(3) | n -> println(n)"; "println(Interval.before(3.0) \\Interval.by(1.0) \\seq.toList)" ] do
        let outcome = runSource (counted + "\n")
        Assert.NotEqual(0, outcome.ExitCode)
        Assert.Contains("An interval with no start can't be counted through", outcome.StandardError)
    let outcome = runSource "println(Interval.of(0, 9) \\Interval.by(0) \\seq.toList)\n"
    Assert.Contains("Interval.by needs a step that moves forward", outcome.StandardError)

[<Fact>]
let ``Run - an interval of ints counted in steps stops at its last value without overflowing past it`` () =
    // The value after the last one would be past `int.maxValue` (#4006).
    let source =
        normalized """println((0..9) \Interval.by(4) \seq.toList)
println((0..int.maxValue) \Interval.by(int.maxValue // 2) \seq.toList)
println((int.maxValue - 10..int.maxValue) \Interval.by(4) \seq.toList \list.length)
println((0..<8) \Interval.by(4) \seq.toList)
println((0..<9) \Interval.by(4) \seq.toList)
println(Interval.between(0, int.maxValue) \Interval.by(int.maxValue) \seq.toList)
println(Interval.of(0.0, 0.3) \Interval.by(0.1) \seq.toList \list.length)
println((5..4) \Interval.by(1) \seq.toList)
"""
    runSource source
    |> assertRan "[0, 4, 8]\n[0, 4611686018427387903, 9223372036854775806]\n3\n[0, 4]\n[0, 4, 8]\n[0]\n3\n[]\n"

[<Fact>]
let ``Run - int.stepsWithin counts the steps however far apart the ends are`` () =
    let source =
        normalized """println(int.stepsWithin(-5, 3, 5))
println(int.stepsWithin(-7, 2, -1))
println(int.stepsWithin(5, 3, 4))
println(int.stepsWithin(int.minValue, int.maxValue, int.maxValue))
println(int.stepsWithin(int.minValue, 1, int.maxValue))
println(int.stepsWithin(-1, int.maxValue, int.maxValue - 1))
println(float.stepsWithin(0.0, 0.1, 1.0))
"""
    runSource source |> assertRan "3\n3\n-1\n2\n9223372036854775807\n1\n10\n"

[<Fact>]
let ``Run - a NaN step doesn't move forward, so it crashes`` () =
    let outcome = runSource "println(Interval.of(0.0, 1.0) \\Interval.by(0.0 / 0.0) \\seq.toList)\n"
    Assert.NotEqual(0, outcome.ExitCode)
    Assert.Contains("Interval.by needs a step that moves forward", outcome.StandardError)
