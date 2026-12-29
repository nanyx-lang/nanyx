[<Xunit.Collection(TranspilerWasmProcessState.collection)>]
module TranspilerWasmTests.Features.Commands.CollectedBetweenRuns

open System
open System.Runtime
open Xunit

// A watching command collects garbage between its runs, and has the next run allocate without a collection
// (`CollectedBetweenRuns`). The setting is the whole process's, and the tests' process allocates much else at once,
// so what is checked here is that it is asked for and given up without a failure, however the collector answers.

[<Fact>]
let ``Collected between runs - a run's end asks for the next to run uncollected, and stopping gives that up`` () =
    let collected = global.CollectedBetweenRuns()
    collected.Starting()
    let made = Array.init 1000 (fun index -> String('x', index))
    try
        collected.Ended()
        // A second run's end, with the first's region still in progress or ended by what else allocates.
        collected.Starting()
        collected.Ended()
    finally
        collected.End()
    Assert.NotEqual(GCLatencyMode.NoGCRegion, GCSettings.LatencyMode)
    // Ending again, with nothing asked for, does nothing.
    collected.End()
    Assert.Equal(1000, made.Length)