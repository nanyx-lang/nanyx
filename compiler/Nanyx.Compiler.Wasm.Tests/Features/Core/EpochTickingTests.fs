module TranspilerWasmTests.Features.Core.EpochTicking

open System
open System.Threading
open Xunit
open Nanyx.Runtime

// A run that may be stopped for running long has its engine's epoch moved on by a timer (see `ProgramStack.ticking`),
// whose ticks run on threads of the pool. The engine is disposed of when the run ends, and a tick that had begun by
// then must have ended: one that moves the epoch of an engine that is gone ends the process.

[<Fact>]
let ``No tick moves an engine's epoch once its ticking is disposed of`` () =
    for _ in 1..200 do
        use engine = ProgramStack.engine (fun config -> config.WithEpochInterruption true)
        let ticking = ProgramStack.ticking engine (TimeSpan.FromMilliseconds 1.0) (TimeSpan.FromMilliseconds 1.0)
        Thread.Sleep 3
        ticking.Dispose()
