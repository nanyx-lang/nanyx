/// A server whose port is taken says so and stops, on every system (#3985).
module TranspilerWasmTests.Features.Hosts.PortTaken

open System.Net
open System.Net.Sockets
open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``nanyx run of a server whose port is taken says it can't be served there`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    // Held on every address, IPv4's and IPv6's where the system has IPv6, as whatever took it might.
    use taken =
        if Socket.OSSupportsIPv6 then
            let socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp, DualMode = true)
            socket.Bind(IPEndPoint(IPAddress.IPv6Any, port))
            socket
        else
            let socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
            socket.Bind(IPEndPoint(IPAddress.Any, port))
            socket
    taken.Listen()
    writeHttpHostPackage directory.Path port "module main\n\n@entry\ndef main: Request -> Response = { _ -> Response.text(200, \"one\") }\n"
    let outcome = nanyxIn directory.Path [ "run" ]
    Assert.Equal(1, outcome.ExitCode)
    Assert.Contains($"can't be served on port {port}", outcome.StandardError)

[<Fact>]
let ``A server lets go of its listener though its port was taken once it stopped`` () =
    // On Linux, disposing of a stopped listener binds its port again, which threw when something had taken it, as an
    // outgoing connection may: the server then failed as it stopped, after answering (#3985).
    let port = freePort ()
    match Nanyx.Runtime.SiteServer.listen port with
    | Error reason -> Assert.Fail reason
    | Ok(listener, _) ->
        listener.Stop()
        use taken = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        taken.Bind(IPEndPoint(IPAddress.Loopback, port))
        taken.Listen()
        Nanyx.Runtime.SiteServer.close listener
