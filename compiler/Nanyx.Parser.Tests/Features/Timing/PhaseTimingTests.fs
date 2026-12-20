module ParserTests.Features.PhaseTiming

open System
open System.Threading
open Xunit
open Nanyx

// The phases' times are the process's, so these tests take turns: xunit runs a module's tests one after another. The
// phases they time are ones nothing in the parser's tests is in, which other tests' parses, timed meanwhile, add nothing to.

/// The time `phase` has in `spent`, or none.
let private timeOf (phase: Phases.Phase) (spent: (Phases.Phase * TimeSpan) list) =
    spent |> List.tryFind (fst >> (=) phase) |> Option.map snd |> Option.defaultValue TimeSpan.Zero

let private nap = TimeSpan.FromMilliseconds 40.0
let private atLeast = TimeSpan.FromMilliseconds 30.0

[<Fact>]
let ``Nothing is timed until a command starts timing`` () =
    Assert.Equal(1, Phases.time Phases.Linting (fun () -> 1))
    Phases.start ()
    let spent = Phases.stop ()
    Assert.Equal(TimeSpan.Zero, timeOf Phases.Linting spent)
    Assert.False(Phases.isTiming ())

[<Fact>]
let ``A phase started inside another has its own time, taken off the other's`` () =
    Phases.start ()
    let clock = Diagnostics.Stopwatch.StartNew()
    Phases.time Phases.Emitting (fun () ->
        Thread.Sleep nap
        Phases.time Phases.Linting (fun () -> Thread.Sleep nap))
    let elapsed = clock.Elapsed
    let spent = Phases.stop ()
    Assert.True(timeOf Phases.Emitting spent >= atLeast)
    Assert.True(timeOf Phases.Linting spent >= atLeast)
    // Were the inner phase's time the outer's too, the two would add up to half as much again as the whole.
    Assert.True(timeOf Phases.Emitting spent + timeOf Phases.Linting spent <= elapsed + TimeSpan.FromMilliseconds 5.0)

[<Fact>]
let ``Work run on a thread with a large stack is in the phase that ran it`` () =
    Phases.start ()
    Phases.time Phases.Emitting (fun () ->
        LargeStack.run (fun () ->
            Thread.Sleep nap
            Phases.time Phases.Linting (fun () -> Thread.Sleep nap)))
    let spent = Phases.stop ()
    Assert.True(timeOf Phases.Emitting spent >= atLeast)
    Assert.True(timeOf Phases.Linting spent >= atLeast)
    Assert.True(timeOf Phases.Emitting spent < nap + nap)

[<Fact>]
let ``Threads started to work at once aren't timed: the phase that waits for them is`` () =
    Phases.start ()
    Phases.time Phases.Emitting (fun () ->
        [ for _ in 1 .. 4 -> LargeStack.start (fun () -> Phases.time Phases.Linting (fun () -> Thread.Sleep nap)) ]
        |> List.iter _.Join())
    let spent = Phases.stop ()
    Assert.True(timeOf Phases.Emitting spent >= atLeast)
    Assert.Equal(TimeSpan.Zero, timeOf Phases.Linting spent)
