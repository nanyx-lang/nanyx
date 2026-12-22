/// Connections that outlive the request that opened them: `tcp.borrow` and `tcp.giveBack`, on the runtime's
/// `ConnectionPool` (see docs/src/content/deep-dives/hosts.md).
module TranspilerWasmTests.Features.Hosts.ConnectionPool

open System
open System.IO
open System.Net
open System.Net.Sockets
open System.Threading
open System.Threading.Tasks
open Nanyx.Runtime
open Xunit
open TranspilerWasmTestHelpers

/// A server on a port of its own that answers each line with the number of its connection, from 1, and the line, and
/// closes the connection once it is sent `bye`.
type private NumberingServer() =
    let listener = new TcpListener(IPAddress.Loopback, 0)
    do listener.Start()
    let mutable accepted = 0
    let mutable closed = 0
    let serve (number: int) (client: TcpClient) =
        try
            use client = client
            use reader = new StreamReader(client.GetStream())
            use writer = new StreamWriter(client.GetStream(), AutoFlush = true)
            let rec answering () =
                match reader.ReadLine() with
                | null -> ()
                | "silence" -> answering ()
                | line ->
                    writer.Write $"{number}: {line}\n"
                    if line <> "bye" then answering ()
            answering ()
        with _ -> ()
        Interlocked.Increment &closed |> ignore
    let accepting =
        Thread(
            (fun () ->
                try
                    while true do
                        let client = listener.AcceptTcpClient()
                        let number = Interlocked.Increment &accepted
                        Thread((fun () -> serve number client), IsBackground = true).Start()
                with _ -> ()),
            IsBackground = true)
    do accepting.Start()

    member _.Port = (listener.LocalEndpoint :?> IPEndPoint).Port
    /// How many of its connections have ended.
    member _.Closed = Volatile.Read &closed

    interface IDisposable with
        member _.Dispose() = listener.Stop()

/// Waits, for up to ten seconds, until `holds` does.
let private eventually (what: string) (holds: unit -> bool) =
    Assert.True(SpinWait.SpinUntil(holds, TimeSpan.FromSeconds 10.0), what)

let private limits = { PoolLimits.Standard with PerKey = 2; Wait = TimeSpan.FromMilliseconds 100.0 }

/// A function that opens a connection to `server`.
let private connectTo (server: NumberingServer) () =
    task {
        let client = new TcpClient()
        do! client.ConnectAsync(IPAddress.Loopback, server.Port)
        return new TcpConnection(client)
    }

let private await (task: Task<'a>) = task.WaitAsync(TimeSpan.FromSeconds 10.0).GetAwaiter().GetResult()

/// The connection a borrow under `key` gives, and what it was kept with.
let private borrowed (pool: ConnectionPool) (server: NumberingServer) (key: string) =
    match await (pool.Borrow(key, connectTo server)) with
    | Borrowed.Lent(connection, kept) -> connection, kept
    | Borrowed.TimedOut -> failwith "The borrow timed out."

let private write (connection: TcpConnection) (line: string) =
    connection.Stream.Write(Text.Encoding.UTF8.GetBytes(line + "\n"))

/// The next line `connection` gives.
let private line (connection: TcpConnection) =
    let rec reading (kept: string) =
        if kept.EndsWith '\n' then kept.TrimEnd() else
        match await (connection.Read 1) with
        | [||] -> kept + "(closed)"
        | more -> reading (kept + Text.Encoding.UTF8.GetString more)
    reading ""

let private ask (connection: TcpConnection) (text: string) =
    write connection text
    line connection

let private close (connection: TcpConnection) = (connection :> IDisposable).Dispose()

[<Fact>]
let ``A connection given back is lent to the next under its key, with what it was given back with`` () =
    use server = new NumberingServer()
    use pool = new ConnectionPool(limits)
    let first, kept = borrowed pool server "a"
    Assert.Equal(None, kept)
    Assert.Equal("1: hi", ask first "hi")
    pool.GiveBack("a", first, [| 7uy |])
    let other, otherKept = borrowed pool server "b"
    Assert.Equal(None, otherKept)
    Assert.Equal("2: hi", ask other "hi")
    let again, kept = borrowed pool server "a"
    Assert.Equal<byte array option>(Some [| 7uy |], kept)
    Assert.Equal("1: again", ask again "again")

[<Fact>]
let ``What arrives while a connection is idle is what its next borrower reads first`` () =
    use server = new NumberingServer()
    use pool = new ConnectionPool(limits)
    let first, _ = borrowed pool server "a"
    write first "one"
    write first "two"
    pool.GiveBack("a", first, [||])
    Thread.Sleep 50
    let again, _ = borrowed pool server "a"
    Assert.Equal("1: one", line again)
    Assert.Equal("1: two", line again)
    Assert.Equal("1: three", ask again "three")

[<Fact>]
let ``An idle connection the server closes is dropped, though it answered first`` () =
    use server = new NumberingServer()
    use pool = new ConnectionPool(limits)
    let first, _ = borrowed pool server "a"
    write first "bye"
    pool.GiveBack("a", first, [||])
    eventually "The closed connection was still idle." (fun () -> pool.IdleCount = 0)
    let next, kept = borrowed pool server "a"
    Assert.Equal(None, kept)
    Assert.Equal("2: hi", ask next "hi")

[<Fact>]
let ``A connection with a read still running isn't kept`` () =
    use server = new NumberingServer()
    use pool = new ConnectionPool(limits)
    let first, _ = borrowed pool server "a"
    write first "silence"
    // As a cancelled task's read is: nothing waits for it, and it would take the next borrower's reply.
    let forgotten = first.Operate(fun connection -> connection.Read 10)
    pool.GiveBack("a", first, [||])
    Assert.Equal(0, pool.IdleCount)
    eventually "The connection wasn't closed." (fun () -> server.Closed = 1 && forgotten.IsCompleted)

[<Fact>]
let ``A borrower past the limit waits for a connection, and times out when none is given back or closed`` () =
    use server = new NumberingServer()
    use pool = new ConnectionPool({ limits with Wait = TimeSpan.FromSeconds 5.0 })
    let first, _ = borrowed pool server "a"
    let second, _ = borrowed pool server "a"
    let third = pool.Borrow("a", connectTo server)
    Assert.False third.IsCompleted
    pool.GiveBack("a", first, [| 1uy |])
    match await third with
    | Borrowed.Lent(connection, kept) ->
        Assert.Same(first, connection)
        Assert.Equal<byte array option>(Some [| 1uy |], kept)
    | Borrowed.TimedOut -> failwith "The borrow timed out, though a connection was given back."
    let fourth = pool.Borrow("a", connectTo server)
    close second
    match await fourth with
    | Borrowed.Lent(_, kept) -> Assert.Equal(None, kept)
    | Borrowed.TimedOut -> failwith "The borrow timed out, though a connection was closed."
    use strict = new ConnectionPool(limits)
    let lent = [ borrowed strict server "a"; borrowed strict server "a" ]
    Assert.Equal(Borrowed.TimedOut, await (strict.Borrow("a", connectTo server)))
    for connection, _ in lent do close connection

[<Fact>]
let ``A connection that can't be opened frees its place`` () =
    use server = new NumberingServer()
    use pool = new ConnectionPool({ limits with PerKey = 1 })
    let refused () : Task<TcpConnection> = Task.FromException<TcpConnection>(IOException "refused")
    for _ in 1..3 do
        Assert.Throws<IOException>(fun () -> await (pool.Borrow("a", refused)) |> ignore) |> ignore
    Assert.Equal("1: hi", ask (fst (borrowed pool server "a")) "hi")

[<Fact>]
let ``A connection idle for too long is closed, and an old one isn't kept`` () =
    use server = new NumberingServer()
    use pool = new ConnectionPool({ limits with Idle = TimeSpan.FromMilliseconds 60.0 })
    let first, _ = borrowed pool server "a"
    pool.GiveBack("a", first, [||])
    eventually "The idle connection wasn't closed." (fun () -> server.Closed = 1 && pool.IdleCount = 0)
    use old = new ConnectionPool({ limits with Age = TimeSpan.Zero })
    let second, _ = borrowed old server "a"
    Thread.Sleep 50
    old.GiveBack("a", second, [||])
    Assert.Equal(0, old.IdleCount)

[<Fact>]
let ``Many borrowers at once each have a connection to themselves`` () =
    use server = new NumberingServer()
    use pool = new ConnectionPool({ limits with PerKey = 4; Wait = TimeSpan.FromSeconds 30.0 })
    let borrower (number: int) =
        task {
            for turn in 1..25 do
                match! pool.Borrow("a", connectTo server) with
                | Borrowed.TimedOut -> failwith "The borrow timed out."
                | Borrowed.Lent(connection, _) ->
                    let sent = $"{number}/{turn}"
                    write connection sent
                    let mutable reply = ""
                    while not (reply.EndsWith '\n') do
                        let! more = connection.Read 5
                        if more.Length = 0 then failwith "The connection was closed."
                        reply <- reply + Text.Encoding.UTF8.GetString more
                    Assert.EndsWith($": {sent}\n", reply)
                    pool.GiveBack("a", connection, [||])
        }
    Task.WhenAll([ for number in 1..16 -> borrower number :> Task ]).WaitAsync(TimeSpan.FromSeconds 30.0).GetAwaiter().GetResult()
    Assert.InRange(pool.IdleCount, 1, 4)

/// A handler that borrows a connection to the server on `port`, writes its request's path on it, and answers with
/// what it was kept with and the reply. `/crash` crashes with the connection lent.
let private borrowing (port: int) =
    $"""module main

import nanyx/tcp as tcp & (Connection)

def lineFrom: [Async, Tcp] Connection, Array(UInt8) -> string = {{ connection, kept ->
  def text = string.fromUtf8(kept) ?? "?"

  if string.contains(text, "\n") then string.trimEnd(text) else
    match tcp.read(connection, 100)
      | #some(more) ->
        if array.isEmpty(more) then "closed" else lineFrom(connection, Array[...kept, ...more])
      | e -> "{{e}}"
}}

@entry
def main: [Async, Tcp] Request -> Response = {{ request ->
  match tcp.borrow("server", "localhost", {port})
    | #some(connection, found) ->
      def path = Request.path(request)
      ignore(tcp.write(connection, string.toUtf8("{{path}}\n")))
      if path == "/crash" then crash("lent")
      def reply = lineFrom(connection, Array[])
      tcp.giveBack(connection, string.toUtf8(path))

      def before = match found
        | #some(bytes) -> string.fromUtf8(bytes) ?? "?"
        | #none -> "new"

      Response.text(200, "{{before}}, {{reply}}, then {{lineFrom(connection, Array[])}}")
    | e -> Response.text(500, "{{e}}")
}}
"""

[<Fact>]
let ``A request uses the connection an earlier one gave back, but not one that crashed, and its trace replays`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    let traced =
        use server = new NumberingServer()
        writeHttpHostPackage directory.Path port (borrowing server.Port)
        servingWith [] [] directory.Path port (fun client ->
            let get (path: string) = client.GetAsync(path).GetAwaiter().GetResult().Content.ReadAsStringAsync().GetAwaiter().GetResult()
            // `servingWith` has asked for `/` already.
            Assert.Equal("/, 1: /one, then #other(the connection is closed)", get "/one")
            Assert.Equal("/one, 1: /two, then #other(the connection is closed)", get "/two")
            Assert.Equal("Internal Server Error", get "/crash")
            Assert.Equal("new, 2: /three, then #other(the connection is closed)", get "/three"))
        |> ignore
        Recording.TraceStore.list directory.Path None
        |> List.find (fun trace -> trace.Header.Start = Recording.Request("GET", "/two"))
    let replayed = nanyxIn directory.Path [ "traces"; "replay"; traced.Path ]
    Assert.True(replayed.ExitCode = 0, replayed.StandardError + replayed.StandardOutput)
    Assert.Contains("/one, 1: /two", replayed.StandardOutput)

[<Fact>]
let ``tcp.fake keeps the connections given back to it`` () =
    use directory = new TempDirectory()
    let source =
        """import nanyx/tcp as tcp

tcp.fake({ bytes -> bytes }) {
  for ["a", "b", "a"] | key ->
    match tcp.borrow(key, "anywhere", 1)
      | #some(connection, found) ->
        println("{connection.id} {found}")
        tcp.giveBack(connection, Array[1])
      | e -> println(e)
}
"""
    File.WriteAllText(Path.Combine(directory.Path, "main.nyx"), source)
    nanyxIn directory.Path [ "run"; "main.nyx" ]
    |> assertPrinted "1 #none\n2 #none\n1 #some([1])\n"
