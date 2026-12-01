namespace Nanyx.Runtime

open System
open System.Collections.Generic
open System.Net.Sockets
open System.Text
open System.Threading.Tasks
open Wasmtime

/// The runtime's own import for TCP connections, `nanyx:tcp`, on which the console and HTTP hosts implement `Tcp`
/// (`nanyx/tcp`) under `nanyx run`, since WASI preview 1 has no networking. Connecting, writing and reading are
/// operations, each started at once and given a handle, which signal the store's `AsyncImport.Waits` when they are done,
/// so that the program's other tasks run while one is pending:
///
/// - `connect(host, length, port) -> i32` starts connecting to `port` on the host named in the `length` bytes at `host`;
/// - `write(connection, bytes, length) -> i32` starts writing the `length` bytes at `bytes` to the connection;
/// - `read(connection, max) -> i32` starts reading up to `max` bytes of what arrives on the connection;
/// - `poll(operation, kind) -> i32` gives -1 while the operation is pending; once it is done, it keeps its answer, writes
///   what kind of answer it is at `kind` (see `Answer`), gives its length in bytes, and is done with the handle. A
///   connection's answer is its number, an `i32`; a write's is empty; a read's is the bytes it read, none once the other
///   end has closed the connection. A failure's is a message saying why;
/// - `forget(operation)` is done with an operation without its answer, as a cancelled task is;
/// - `close(connection)` closes the connection;
/// - `receive(destination)` copies the kept answer to `destination`, where the program has made room for it.
module TcpImport =
    /// The import module's name.
    [<Literal>]
    let moduleName = "nanyx:tcp"

    /// What kind of answer `poll` kept, as it writes it for the program: the operation was done, the connection couldn't
    /// be made, or another failure, with a message saying why.
    type Answer =
        | Done = 0
        | ConnectionFailed = 1
        | Failed = 2

    /// The most a read takes at once, whatever the program asks for.
    let private largestRead = 1 <<< 20

    /// The connections of one store, by their numbers, which it closes when it is disposed: the program's instance is
    /// done with them. A connection is added once it is made, away from the program's thread, and one made after they are
    /// disposed is closed at once.
    type Connections() =
        let open' = Dictionary<int, TcpClient>()
        let mutable last = 0
        let mutable disposed = false

        member internal _.Add(client: TcpClient) =
            lock open' (fun () ->
                last <- last + 1
                if disposed then client.Dispose() else open'.[last] <- client
                last)

        member internal _.TryFind(number: int) =
            lock open' (fun () ->
                match open'.TryGetValue number with
                | true, client -> Some client
                | _ -> None)

        member internal _.Close(number: int) =
            lock open' (fun () ->
                match open'.TryGetValue number with
                | true, client ->
                    open'.Remove number |> ignore
                    client.Dispose()
                | _ -> ())

        interface IDisposable with
            member _.Dispose() =
                lock open' (fun () ->
                    disposed <- true
                    for client in open'.Values do
                        client.Dispose()
                    open'.Clear())

    /// `message` as an answer of `kind`.
    let private failure (kind: Answer) (message: string) = kind, Encoding.UTF8.GetBytes message

    /// Defines `connect`, `write`, `read`, `poll`, `forget`, `close` and `receive` on `linker`, for one store: its
    /// connections are `connections`, the operations pending and the answer kept are its own, and an operation that is
    /// done signals `waits`.
    let define (linker: Linker) (waits: AsyncImport.Waits) (connections: Connections) =
        let kept = ref [||]
        let pending = Dictionary<int, Task<Answer * byte array>>()
        let mutable lastHandle = 0
        let start (operation: Task<Answer * byte array>) =
            operation.ContinueWith(fun (_: Task<Answer * byte array>) -> waits.Signal()) |> ignore
            lastHandle <- lastHandle + 1
            pending.[lastHandle] <- operation
            lastHandle
        // Runs `operation` on the connection numbered `number`, or fails at once when there is none.
        let onConnection (number: int) (operation: NetworkStream -> Task<Answer * byte array>) =
            match connections.TryFind number with
            | Some client ->
                task {
                    try
                        return! operation (client.GetStream())
                    with ex ->
                        return failure Answer.Failed ex.Message
                }
            | None -> Task.FromResult(failure Answer.Failed "the connection is closed")
            |> start
        linker.DefineFunction(
            moduleName,
            "connect",
            CallerFunc<int, int, int, int>(fun caller host length port ->
                let host = Encoding.UTF8.GetString((caller.GetMemory "memory").GetSpan(int64 host, length))
                task {
                    let client = new TcpClient()
                    try
                        do! client.ConnectAsync(host, port)
                        client.NoDelay <- true
                        return Answer.Done, BitConverter.GetBytes(connections.Add client)
                    with ex ->
                        client.Dispose()
                        return failure Answer.ConnectionFailed ex.Message
                }
                |> start))
        linker.DefineFunction(
            moduleName,
            "write",
            CallerFunc<int, int, int, int>(fun caller connection bytes length ->
                let bytes = (caller.GetMemory "memory").GetSpan(int64 bytes, length).ToArray()
                onConnection connection (fun stream ->
                    task {
                        do! stream.WriteAsync(bytes, 0, bytes.Length)
                        return Answer.Done, [||]
                    })))
        linker.DefineFunction(
            moduleName,
            "read",
            Func<int, int, int>(fun connection most ->
                let buffer = Array.zeroCreate (most |> max 1 |> min largestRead)
                onConnection connection (fun stream ->
                    task {
                        let! count = stream.ReadAsync(buffer, 0, buffer.Length)
                        return Answer.Done, buffer.[.. count - 1]
                    })))
        linker.DefineFunction(
            moduleName,
            "poll",
            CallerFunc<int, int, int>(fun caller handle kind ->
                match pending.TryGetValue handle with
                | true, operation when operation.IsCompleted ->
                    pending.Remove handle |> ignore
                    let answerKind, answer = operation.Result
                    kept.Value <- answer
                    (caller.GetMemory "memory").WriteInt32(int64 kind, int answerKind)
                    answer.Length
                | _ -> -1))
        linker.DefineFunction(moduleName, "forget", Action<int>(fun handle -> pending.Remove handle |> ignore))
        linker.DefineFunction(moduleName, "close", Action<int>(fun connection -> connections.Close connection))
        linker.DefineFunction(
            moduleName,
            "receive",
            CallerAction<int>(fun caller destination ->
                kept.Value.AsSpan().CopyTo((caller.GetMemory "memory").GetSpan(int64 destination, kept.Value.Length))
                kept.Value <- [||]))
