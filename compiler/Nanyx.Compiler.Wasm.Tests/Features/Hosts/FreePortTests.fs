/// The ports the tests' servers listen on (#3819, #3820): `freePort` gives each once a process, and none of the system's
/// dynamic range, from which any connection may take one between `freePort` and the server's bind.
module TranspilerWasmTests.Features.Hosts.FreePort

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``freePort gives each port once, and none the system gives connections`` () =
    let ports = List.init 200 (fun _ -> freePort ())
    Assert.Equal(200, ports |> List.distinct |> List.length)
    let first, last = freePortRange
    Assert.All(ports, fun port -> Assert.InRange(port, first, last))

[<Fact>]
let ``freePort's ports are below every system's dynamic range, Linux's included`` () =
    // Linux gives connections ports from 32768 by default, and Windows and macOS from 49152 (#3985).
    let _, last = freePortRange
    Assert.InRange(last, 1024, 32767)
    // Where the system says where its range starts, it is after them.
    let linuxRange = "/proc/sys/net/ipv4/ip_local_port_range"
    if System.IO.File.Exists linuxRange then
        let start = System.Text.RegularExpressions.Regex.Match(System.IO.File.ReadAllText linuxRange, @"\d+").Value |> int
        Assert.True(last < start, $"freePort gives ports up to {last}, but this system's dynamic range starts at {start}")
