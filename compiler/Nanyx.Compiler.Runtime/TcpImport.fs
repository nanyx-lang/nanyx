namespace Nanyx.Runtime

open System
open System.Collections.Generic
open System.Net.Security
open System.Net.Sockets
open System.Security.Cryptography.X509Certificates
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
/// - `secure(connection, name, length, trust, authority, authorityLength) -> i32` starts securing the connection with
///   TLS, as the server named in the `length` bytes at `name`, checking its certificate as `trust` says (see `Trust`),
///   against the certificates in the PEM text of `authorityLength` bytes at `authority` when it is `Authority`. Reads
///   and writes on the connection afterwards go through TLS;
/// - `borrow(key, keyLength, host, hostLength, port) -> i32` starts borrowing a connection from the run's or the server's
///   pool (see `ConnectionPool`), under the key written in the `keyLength` bytes at `key`: an idle one, or one it opens to
///   `port` on the host;
/// - `giveBack(connection, kept, length)` gives a borrowed connection back to the pool, with the `length` bytes at `kept`
///   for its next borrower. The connection is closed to this program;
/// - `poll(operation, kind) -> i32` gives -1 while the operation is pending; once it is done, it keeps its answer, writes
///   what kind of answer it is at `kind` (see `Answer`), gives its length in bytes, and is done with the handle. A
///   connection's answer is its number, an `i32`; a borrow's is its number, then a byte that is 1 for one that was
///   idle and 0 for one just opened, then what it was given back with; a write's is empty; a read's is the bytes it read, none once the other
///   end has closed the connection. A failure's is a message saying why;
/// - `forget(operation)` is done with an operation without its answer, as a cancelled task is;
/// - `close(connection)` closes the connection;
/// - `receive(destination)` copies the kept answer to `destination`, where the program has made room for it.
module TcpImport =
    /// The import module's name.
    [<Literal>]
    let moduleName = "nanyx:tcp"

    /// What kind of answer `poll` kept, as it writes it for the program: the operation was done, the connection couldn't
    /// be made, or another failure, with a message saying why; or as many connections as may be were borrowed for as long as
    /// a borrow waits.
    type Answer =
        | Done = 0
        | ConnectionFailed = 1
        | Failed = 2
        | TimedOut = 3

    /// How `secure` checks the server's certificate, as the program writes it: against the system's trusted roots,
    /// against the certificate authorities the program gives, or not at all, encrypting only.
    type Trust =
        | System = 0
        | Authority = 1
        | Unchecked = 2

    /// The most a read takes at once, whatever the program asks for.
    let private largestRead = 1 <<< 20

    /// The connections of one store, by their numbers, which it closes when it is disposed: the program's instance is
    /// done with them. Those it borrows come from `pool`, which outlives it when it is a server's. A connection is added once it is made, away from the program's thread, and one made after they are
    /// disposed is closed at once.
    type Connections(pool: ConnectionPool) =
        let open' = Dictionary<int, TcpConnection>()
        // The key each borrowed connection was borrowed under.
        let keys = Dictionary<int, string>()
        let mutable last = 0
        let mutable disposed = false

        /// The pool its connections are borrowed from.
        member internal _.Pool = pool

        member internal _.Add(connection: TcpConnection, key: string option) =
            lock open' (fun () ->
                last <- last + 1
                if disposed then (connection :> IDisposable).Dispose() else
                    open'.[last] <- connection
                    key |> Option.iter (fun key -> keys.[last] <- key)
                last)

        member internal _.TryFind(number: int) =
            lock open' (fun () ->
                match open'.TryGetValue number with
                | true, connection -> Some connection
                | _ -> None)

        member internal _.Close(number: int) =
            lock open' (fun () ->
                match open'.TryGetValue number with
                | true, connection ->
                    open'.Remove number |> ignore
                    keys.Remove number |> ignore
                    (connection :> IDisposable).Dispose()
                | _ -> ())

        /// Gives the connection `number` back to the pool with `kept`, or closes it when it wasn't borrowed.
        member internal this.GiveBack(number: int, kept: byte array) =
            let borrowed =
                lock open' (fun () ->
                    match open'.TryGetValue number, keys.TryGetValue number with
                    | (true, connection), (true, key) ->
                        open'.Remove number |> ignore
                        keys.Remove number |> ignore
                        Some(key, connection)
                    | _ -> None)
            match borrowed with
            | Some(key, connection) -> pool.GiveBack(key, connection, kept)
            | None -> this.Close number

        interface IDisposable with
            member _.Dispose() =
                lock open' (fun () ->
                    disposed <- true
                    for connection in open'.Values do
                        (connection :> IDisposable).Dispose()
                    open'.Clear())

    /// Opens a connection to `port` on `host`.
    let private connectTo (host: string) (port: int) : Task<TcpConnection> =
        task {
            let client = new TcpClient()
            try
                do! client.ConnectAsync(host, port)
                client.NoDelay <- true
                return new TcpConnection(client)
            with ex ->
                client.Dispose()
                return raise ex
        }

    /// `message` as an answer of `kind`.
    let private failure (kind: Answer) (message: string) = kind, Encoding.UTF8.GetBytes message

    /// The options that secure a connection as the server `name`, checking its certificate as `trust` says, against the
    /// certificates in `authority`, PEM text, when it is `Authority`.
    let private clientOptions (name: string) (trust: Trust) (authority: string) =
        let options = SslClientAuthenticationOptions(TargetHost = name)
        match trust with
        | Trust.Unchecked -> options.RemoteCertificateValidationCallback <- fun _ _ _ _ -> true
        | Trust.Authority ->
            let roots = X509Certificate2Collection()
            roots.ImportFromPem authority
            if roots.Count = 0 then invalidArg (nameof authority) "no certificate authority was given"
            options.CertificateChainPolicy <- X509ChainPolicy(TrustMode = X509ChainTrustMode.CustomRootTrust)
            options.CertificateChainPolicy.CustomTrustStore.AddRange roots
        | _ -> ()
        options

    /// Defines `connect`, `borrow`, `giveBack`, `write`, `read`, `secure`, `poll`, `forget`, `close` and `receive` on `linker`, for one store: its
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
        let onConnection (number: int) (operation: TcpConnection -> Task<Answer * byte array>) =
            match connections.TryFind number with
            | Some connection ->
                task {
                    try
                        return! connection.Operate operation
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
                    try
                        let! connection = connectTo host port
                        return Answer.Done, BitConverter.GetBytes(connections.Add(connection, None))
                    with ex ->
                        return failure Answer.ConnectionFailed ex.Message
                }
                |> start))
        linker.DefineFunction(
            moduleName,
            "borrow",
            CallerFunc<int, int, int, int, int, int>(fun caller key keyLength host hostLength port ->
                let memory = caller.GetMemory "memory"
                let key = Encoding.UTF8.GetString(memory.GetSpan(int64 key, keyLength))
                let host = Encoding.UTF8.GetString(memory.GetSpan(int64 host, hostLength))
                task {
                    try
                        match! connections.Pool.Borrow(key, fun () -> connectTo host port) with
                        | Borrowed.Lent(connection, kept) ->
                            let number = BitConverter.GetBytes(connections.Add(connection, Some key))
                            return Answer.Done, Array.concat [ number; [| (if kept.IsSome then 1uy else 0uy) |]; defaultArg kept [||] ]
                        | Borrowed.TimedOut -> return Answer.TimedOut, [||]
                    with ex ->
                        return failure Answer.ConnectionFailed ex.Message
                }
                |> start))
        linker.DefineFunction(
            moduleName,
            "giveBack",
            CallerAction<int, int, int>(fun caller connection kept length ->
                connections.GiveBack(connection, (caller.GetMemory "memory").GetSpan(int64 kept, length).ToArray())))
        linker.DefineFunction(
            moduleName,
            "write",
            CallerFunc<int, int, int, int>(fun caller connection bytes length ->
                let bytes = (caller.GetMemory "memory").GetSpan(int64 bytes, length).ToArray()
                onConnection connection (fun connection ->
                    task {
                        do! connection.Stream.WriteAsync(bytes, 0, bytes.Length)
                        do! connection.Stream.FlushAsync()
                        return Answer.Done, [||]
                    })))
        linker.DefineFunction(
            moduleName,
            "read",
            Func<int, int, int>(fun connection most ->
                onConnection connection (fun connection ->
                    task {
                        let! bytes = connection.Read(most |> max 1 |> min largestRead)
                        return Answer.Done, bytes
                    })))
        linker.DefineFunction(
            moduleName,
            "secure",
            CallerFunc<int, int, int, int, int, int, int>(fun caller connection name length trust authority authorityLength ->
                let memory = caller.GetMemory "memory"
                let name = Encoding.UTF8.GetString(memory.GetSpan(int64 name, length))
                let authority = Encoding.UTF8.GetString(memory.GetSpan(int64 authority, authorityLength))
                onConnection connection (fun connection ->
                    task {
                        let secured = new SslStream(connection.Stream, false)
                        try
                            do! secured.AuthenticateAsClientAsync(clientOptions name (enum<Trust> trust) authority)
                            connection.Stream <- secured
                            return Answer.Done, [||]
                        with ex ->
                            secured.Dispose()
                            return failure Answer.Failed ex.Message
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
