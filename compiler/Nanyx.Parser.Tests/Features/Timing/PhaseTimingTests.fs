[<Xunit.Collection(Nanyx.TestTiming.collection)>]
module ParserTests.Features.PhaseTiming

open System
open System.Threading
open Xunit
open Nanyx

// These tests time naps, so a busy machine, as CI's Windows runner is, makes them fail on noise: they are in the Timing
// category, which the Compiler workflow leaves out and the Timing workflow runs, one at a time, after the other tests.

/// The time `phase` has in `spent`, or none.
let private timeOf (phase: Phases.Phase) (spent: (Phases.Phase * TimeSpan) list) =
    spent |> List.tryFind (fst >> (=) phase) |> Option.map snd |> Option.defaultValue TimeSpan.Zero

let private nap = TimeSpan.FromMilliseconds 40.0
let private atLeast = TimeSpan.FromMilliseconds 30.0

/// Sleeps for `nap`, and gives how long it really took, which a busy machine makes longer: a step's time is checked
/// against the naps it should and shouldn't hold as they were, not as they were asked for.
let private napped () =
    let clock = Diagnostics.Stopwatch.StartNew()
    Thread.Sleep nap
    clock.Elapsed

[<Fact; Trait(TestTiming.category, TestTiming.timing)>]
let ``Nothing is timed until a command starts timing`` () =
    Assert.Equal(1, Phases.time Phases.Linting (fun () -> 1))
    Phases.start ()
    let spent = Phases.stop ()
    Assert.Equal(TimeSpan.Zero, timeOf Phases.Linting spent)
    Assert.False(Phases.isTiming ())

[<Fact; Trait(TestTiming.category, TestTiming.timing)>]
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

[<Fact; Trait(TestTiming.category, TestTiming.timing)>]
let ``Work run on a thread with a large stack is in the phase that ran it`` () =
    Phases.start ()
    let mutable outerNap, innerNap = TimeSpan.Zero, TimeSpan.Zero
    Phases.time Phases.Emitting (fun () ->
        LargeStack.run (fun () ->
            outerNap <- napped ()
            Phases.time Phases.Linting (fun () -> innerNap <- napped ())))
    let spent = Phases.stop ()
    Assert.True(timeOf Phases.Emitting spent >= atLeast)
    Assert.True(timeOf Phases.Linting spent >= atLeast)
    Assert.True(timeOf Phases.Emitting spent < outerNap + innerNap)

[<Fact; Trait(TestTiming.category, TestTiming.timing)>]
let ``Threads started to work at once aren't timed: the phase that waits for them is`` () =
    Phases.start ()
    Phases.time Phases.Emitting (fun () ->
        [ for _ in 1 .. 4 -> LargeStack.start (fun () -> Phases.time Phases.Linting (fun () -> Thread.Sleep nap)) ]
        |> List.iter _.Join())
    let spent = Phases.stop ()
    Assert.True(timeOf Phases.Emitting spent >= atLeast)
    Assert.Equal(TimeSpan.Zero, timeOf Phases.Linting spent)

/// The time the step `name` of `phase` has in `spent`, or none.
let private stepTimeOf (phase: Phases.Phase) (name: string) (spent: (Phases.Phase * string * TimeSpan) list) =
    spent |> List.tryFind (fun (ofPhase, ofName, _) -> ofPhase = phase && ofName = name) |> Option.map (fun (_, _, time) -> time) |> Option.defaultValue TimeSpan.Zero

[<Fact; Trait(TestTiming.category, TestTiming.timing)>]
let ``A step's time is its own: a step inside it has its own, and the two are no more than the phase`` () =
    Phases.start ()
    let mutable outerNap, innerNap = TimeSpan.Zero, TimeSpan.Zero
    Phases.time Phases.Emitting (fun () ->
        Phases.step "outer" (fun () ->
            outerNap <- napped ()
            Phases.step "inner" (fun () -> innerNap <- napped ())))
    let phases = Phases.stop ()
    let steps = Phases.steps ()
    let outer, inner = stepTimeOf Phases.Emitting "outer" steps, stepTimeOf Phases.Emitting "inner" steps
    Assert.True(outer >= atLeast)
    Assert.True(inner >= atLeast)
    // Were the inner step's time the outer's too, the outer would hold both naps.
    Assert.True(outer < outerNap + innerNap)
    Assert.True(outer + inner <= timeOf Phases.Emitting phases)

[<Fact; Trait(TestTiming.category, TestTiming.timing)>]
let ``A step lasts until the next one named, and the step around them is back when they end`` () =
    Phases.start ()
    let mutable first, second, around = TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero
    Phases.time Phases.Emitting (fun () ->
        Phases.step "around" (fun () ->
            Phases.step "stages" (fun () ->
                Phases.nextStep "first stage"
                first <- napped ()
                Phases.nextStep "second stage"
                second <- napped ())
            around <- napped ()))
    Phases.stop () |> ignore
    let steps = Phases.steps ()
    // Each step holds its own nap and not the one after it, which it would were it to last too long.
    for name, own, next in [ "first stage", first, second; "second stage", second, around; "around", around, first ] do
        Assert.True(stepTimeOf Phases.Emitting name steps >= atLeast, name)
        Assert.True(stepTimeOf Phases.Emitting name steps < own + next, name)
    // The step the stages are named in has only the moment before the first is, not the first's nap.
    Assert.True(stepTimeOf Phases.Emitting "stages" steps < first)

[<Fact; Trait(TestTiming.category, TestTiming.timing)>]
let ``A phase entered inside a step takes its time from the step, and has steps of its own`` () =
    Phases.start ()
    let mutable writing, linting = TimeSpan.Zero, TimeSpan.Zero
    Phases.time Phases.Emitting (fun () ->
        Phases.step "writing" (fun () ->
            writing <- napped ()
            Phases.time Phases.Linting (fun () ->
                linting <- napped ()
                Phases.step "looking" (fun () -> Thread.Sleep nap))))
    Phases.stop () |> ignore
    let steps = Phases.steps ()
    Assert.True(stepTimeOf Phases.Emitting "writing" steps < writing + linting)
    Assert.True(stepTimeOf Phases.Linting "looking" steps >= atLeast)
    Assert.Equal(TimeSpan.Zero, stepTimeOf Phases.Emitting "looking" steps)

[<Fact; Trait(TestTiming.category, TestTiming.timing)>]
let ``Work run on a thread with a large stack is in the step that ran it, and no step is timed outside a phase`` () =
    Phases.start ()
    Phases.step "outside" (fun () -> Thread.Sleep nap)
    Phases.time Phases.Emitting (fun () ->
        Phases.step "deep" (fun () -> LargeStack.run (fun () -> Thread.Sleep nap)))
    Phases.stop () |> ignore
    let steps = Phases.steps ()
    Assert.True(stepTimeOf Phases.Emitting "deep" steps >= atLeast)
    Assert.DoesNotContain(steps, fun (_, name, _) -> name = "outside")
