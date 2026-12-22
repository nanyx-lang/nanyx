namespace Nanyx.Runtime

open System
open System.Collections.Generic
open System.IO
open System.Net.Sockets
open System.Threading
open System.Threading.Tasks

/// A TCP connection that is open: its client, and the stream its reads and writes go through, which is the client's own
/// until `TcpImport`'s `secure` puts TLS over it.
///
/// While it is idle, kept by a `ConnectionPool` for the next to borrow it, it reads on its own what arrives (`Rest`), so
/// that one the other end closes is known to be closed at once. What it read then is what `Read` gives first.
type TcpConnection (client: TcpClient) =
    /// The most an idle connection may be sent: a server that sends more isn't answering what its last borrower wrote.
    static let mostWhileIdle = 65536
    let gate = obj ()
    let opened = Environment.TickCount64
    let mutable arrived: byte array = [||]
    let mutable idle = false
    let mutable ended = false
    // The read an idle connection has started, if it isn't done.
    let mutable resting: Task = null
    let mutable operations = 0
    let mutable release: (unit -> unit) option = None

    member val Stream: Stream = client.GetStream() with get, set

    /// How long ago it was opened.
    member _.Age = TimeSpan.FromMilliseconds(float (Environment.TickCount64 - opened))

    /// Runs `operation` on it, counted while it runs (see `Busy`).
    member this.Operate(operation: TcpConnection -> Task<'a>) : Task<'a> =
        task {
            Interlocked.Increment &operations |> ignore
            try
                return! operation this
            finally
                Interlocked.Decrement &operations |> ignore
        }

    /// Whether an operation the program started on it is still running, as a read does after the task that waited on it
    /// is cancelled: it would take what the next borrower should read.
    member internal _.Busy = Volatile.Read &operations > 0

    /// Up to `most` bytes of what arrives, none once the other end has closed the connection.
    member this.Read(most: int) : Task<byte array> =
        task {
            let mutable given = ValueNone
            while given.IsNone do
                let taken, pending =
                    lock gate (fun () ->
                        if arrived.Length > 0 then
                            let taken = arrived.[.. min most arrived.Length - 1]
                            arrived <- arrived.[taken.Length ..]
                            ValueSome taken, null
                        elif ended then ValueSome [||], null
                        else ValueNone, resting)
                match taken, pending with
                | ValueSome _, _ -> given <- taken
                | ValueNone, null ->
                    let buffer = Array.zeroCreate most
                    let! count = this.Stream.ReadAsync(buffer, 0, most)
                    given <- ValueSome buffer.[.. count - 1]
                | ValueNone, pending -> do! pending
            return given.Value
        }

    /// Reads once what arrives while it is idle, and again after it for as long as it is. `lost` is called when the other
    /// end closes it, or sends too much, meanwhile. Called with `gate` held, which the read's end waits for.
    member private this.ReadIdle(lost: unit -> unit) : Task =
        task {
            do! Task.Yield()
            let buffer = Array.zeroCreate 4096
            let! count =
                task {
                    try
                        return! this.Stream.ReadAsync(buffer, 0, buffer.Length)
                    with _ -> return 0
                }
            let isLost =
                lock gate (fun () ->
                    if count = 0 then ended <- true else arrived <- Array.append arrived buffer.[.. count - 1]
                    let isLost = idle && (ended || arrived.Length > mostWhileIdle)
                    resting <- if idle && not isLost then this.ReadIdle lost else null
                    isLost)
            if isLost then lost ()
        }

    /// Makes it idle, until `Wake`; `lost` is called if it can't be used again.
    member internal this.Rest(lost: unit -> unit) =
        lock gate (fun () ->
            idle <- true
            if isNull resting then resting <- this.ReadIdle lost)

    /// Ends its being idle, and gives whether it is still open.
    member internal _.Wake() =
        lock gate (fun () ->
            idle <- false
            not ended && arrived.Length <= mostWhileIdle)

    /// Has `action` called once, when the connection is closed or `EndLease` is.
    member internal _.Lease(action: unit -> unit) = lock gate (fun () -> release <- Some action)

    /// Whether it is lent by a pool.
    member internal _.Leased = lock gate (fun () -> release.IsSome)

    /// Ends what `Lease` started.
    member internal _.EndLease() =
        let ending =
            lock gate (fun () ->
                let ending = release
                release <- None
                ending)
        ending |> Option.iter (fun release -> release ())

    interface IDisposable with
        member this.Dispose() =
            this.Stream.Dispose()
            client.Dispose()
            this.EndLease()

/// How many connections a `ConnectionPool` has open, and for how long.
type PoolLimits =
    { /// The most connections open under one key, lent and idle.
      PerKey: int
      /// How long a borrower waits for one when that many are lent.
      Wait: TimeSpan
      /// How long a connection stays idle before it is closed.
      Idle: TimeSpan
      /// How long after it was opened a connection is closed, rather than kept idle.
      Age: TimeSpan }

    /// The limits `nanyx run` keeps to.
    static member Standard =
        { PerKey = 10
          Wait = TimeSpan.FromSeconds 15.0
          Idle = TimeSpan.FromMinutes 5.0
          Age = TimeSpan.FromHours 1.0 }

/// What a `ConnectionPool` gave a borrower.
[<RequireQualifiedAccess>]
type Borrowed =
    /// A connection, with what its last borrower gave back with it, or none when it has just been opened.
    | Lent of TcpConnection * kept: byte array option
    /// As many as may be were lent, for as long as a borrower waits.
    | TimedOut

/// A connection kept for the next to borrow it, what it was given back with, and when that was.
type private IdleConnection =
    { Connection: TcpConnection
      Kept: byte array
      Since: int64 }

/// The connections under one key: those idle, the last given back last, a slot for each that may be lent, and how many
/// borrowers hold a slot or wait for one.
type private PoolEntry(perKey: int) =
    member val Idle = List<IdleConnection>()
    member val Slots = new SemaphoreSlim(perKey)
    member val Users = 0 with get, set

/// Connections that outlive the instances that use them: under the HTTP host each request has an instance of its own, and
/// what the pool keeps is what lets one use a connection an earlier one opened. A connection is lent to one borrower at a
/// time, under a key the program chooses, and is given back with bytes of the program's, which the next borrower gets
/// with it: what a client must know to go on using it, such as that it has signed in. The pool knows nothing of the
/// protocol. A connection that isn't given back is closed when its borrower's instance ends (see `TcpImport.Connections`),
/// as when it crashes, which frees its slot.
type ConnectionPool(limits: PoolLimits) as this =
    let gate = obj ()
    let entries = Dictionary<string, PoolEntry>()
    let mutable disposed = false
    let period = max 20.0 (min limits.Idle.TotalMilliseconds limits.Age.TotalMilliseconds / 4.0) |> TimeSpan.FromMilliseconds
    let sweeper = new Timer((fun _ -> this.Sweep()), null, period, period)

    let close (connections: IdleConnection seq) =
        for idle in connections do
            (idle.Connection :> IDisposable).Dispose()

    let expired (idle: IdleConnection) =
        idle.Connection.Age > limits.Age || float (Environment.TickCount64 - idle.Since) > limits.Idle.TotalMilliseconds

    /// Lets go of a user of the entry of `key`, which goes once nothing uses it.
    let leave (key: string) (entry: PoolEntry) =
        lock gate (fun () ->
            entry.Users <- entry.Users - 1
            if entry.Users = 0 && entry.Idle.Count = 0 then entries.Remove key |> ignore)

    /// The connection last given back to `entry` that is still open, if there is one.
    let rec takeIdle (entry: PoolEntry) =
        let last =
            lock gate (fun () ->
                if entry.Idle.Count = 0 then None else
                let last = entry.Idle.[entry.Idle.Count - 1]
                entry.Idle.RemoveAt(entry.Idle.Count - 1)
                Some last)
        match last with
        | Some idle when idle.Connection.Wake() && not (expired idle) -> Some idle
        | Some idle ->
            close [ idle ]
            takeIdle entry
        | None -> None

    /// Lends `connection`, of the entry of `key`, until it is closed or given back.
    let lend (key: string) (entry: PoolEntry) (connection: TcpConnection) =
        connection.Lease(fun () ->
            entry.Slots.Release() |> ignore
            leave key entry)

    /// Closes the connections that have been idle, or open, for too long.
    member private _.Sweep() =
        let closing =
            lock gate (fun () ->
                [ for KeyValue(key, entry) in List.ofSeq entries do
                      yield! entry.Idle |> Seq.filter expired |> List.ofSeq
                      entry.Idle.RemoveAll expired |> ignore
                      if entry.Users = 0 && entry.Idle.Count = 0 then entries.Remove key |> ignore ])
        close closing

    /// How many connections are idle.
    member _.IdleCount = lock gate (fun () -> entries.Values |> Seq.sumBy (fun entry -> entry.Idle.Count))

    /// Lends an idle connection of `key`'s, or one `connect` opens when there is none, waiting for one to be given back
    /// when as many as may be are lent.
    member _.Borrow(key: string, connect: unit -> Task<TcpConnection>) : Task<Borrowed> =
        task {
            let entry =
                lock gate (fun () ->
                    let entry =
                        match entries.TryGetValue key with
                        | true, entry -> entry
                        | _ ->
                            let entry = PoolEntry limits.PerKey
                            entries.[key] <- entry
                            entry
                    entry.Users <- entry.Users + 1
                    entry)
            let! hasSlot = entry.Slots.WaitAsync limits.Wait
            if not hasSlot then
                leave key entry
                return Borrowed.TimedOut
            else
                match takeIdle entry with
                | Some idle ->
                    lend key entry idle.Connection
                    return Borrowed.Lent(idle.Connection, Some idle.Kept)
                | None ->
                    try
                        let! connection = connect ()
                        lend key entry connection
                        return Borrowed.Lent(connection, None)
                    with ex ->
                        entry.Slots.Release() |> ignore
                        leave key entry
                        return raise ex
        }

    /// Takes back `connection`, lent under `key`, for the next to borrow with `kept`; one that can't be lent again,
    /// since an operation is still running on it or it is too old, is closed.
    member _.GiveBack(key: string, connection: TcpConnection, kept: byte array) =
        let isKept =
            lock gate (fun () ->
                if disposed || connection.Busy || connection.Age > limits.Age then false else
                match entries.TryGetValue key with
                | true, entry when connection.Leased ->
                    let idle = { Connection = connection; Kept = kept; Since = Environment.TickCount64 }
                    entry.Idle.Add idle
                    connection.Rest(fun () ->
                        lock gate (fun () -> entry.Idle.Remove idle |> ignore)
                        close [ idle ])
                    true
                | _ -> false)
        // Its slot is freed once it is idle, so that whoever waits for the slot finds it.
        if isKept then connection.EndLease() else (connection :> IDisposable).Dispose()

    interface IDisposable with
        member _.Dispose() =
            sweeper.Dispose()
            let closing =
                lock gate (fun () ->
                    disposed <- true
                    let closing = [ for entry in entries.Values do yield! entry.Idle ]
                    for entry in entries.Values do
                        entry.Idle.Clear()
                    closing)
            close closing
