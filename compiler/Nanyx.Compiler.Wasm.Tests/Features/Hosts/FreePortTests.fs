/// The ports the tests' servers listen on (#3819, #3820): `freePort` gives each once a process, and none of the system's
/// dynamic range, from which any connection may take one between `freePort` and the server's bind.
module TranspilerWasmTests.Features.Hosts.FreePort

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``freePort gives each port once, and none the system gives connections`` () =
    let ports = List.init 200 (fun _ -> freePort ())
    Assert.Equal(200, ports |> List.distinct |> List.length)
    Assert.All(ports, fun port -> Assert.InRange(port, 1024, 49151))
