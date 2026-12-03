/// `LargeStack`, which runs the checker and the backend on a thread with a large stack: what that thread raises is
/// raised again on the caller's, with the stack it was thrown with (#3701).
module ParserTests.Features.LargeStack

open System
open Xunit

/// Throws, from a function the trace can name: never inlined, as a Release build would otherwise do, leaving it out.
[<System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)>]
let private failsDeepInTheWork () : int = raise (InvalidOperationException "the work failed")

[<Fact>]
let ``What the work raises is raised again, with the stack it was thrown with`` () =
    let raised = Assert.Throws<InvalidOperationException>(fun () -> Nanyx.LargeStack.runWithStack (1024 * 1024) failsDeepInTheWork |> ignore)
    Assert.Equal("the work failed", raised.Message)
    Assert.Contains(nameof failsDeepInTheWork, raised.StackTrace)
