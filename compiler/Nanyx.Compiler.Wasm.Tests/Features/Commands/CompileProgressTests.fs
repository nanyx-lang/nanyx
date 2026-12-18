module TranspilerWasmTests.Features.Commands.CompileProgress

open System
open Xunit

[<Fact>]
let ``Compile progress - a time under a second is shown in milliseconds, not as 0.0s`` () =
    Assert.Equal("<1ms", CompileProgress.Duration(TimeSpan.FromMilliseconds 0.3))
    Assert.Equal("38ms", CompileProgress.Duration(TimeSpan.FromMilliseconds 38.2))
    Assert.Equal("812ms", CompileProgress.Duration(TimeSpan.FromMilliseconds 812.0))

[<Fact>]
let ``Compile progress - from a second on, the time is shown in tenths of a second`` () =
    // 999.6ms rounds to a whole second, so it is shown as one, never as "1000ms".
    Assert.Equal("1.0s", CompileProgress.Duration(TimeSpan.FromMilliseconds 999.6))
    Assert.Equal("4.7s", CompileProgress.Duration(TimeSpan.FromSeconds 4.7))
