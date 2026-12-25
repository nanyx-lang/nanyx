/// The ids a package's checked file is written with (#3832): `CheckedPackages.startIds` moves the syntax-node and
/// symbol counters past every id given so far while other compilations in the process take ids from them, and no id
/// may be given twice.
module Nanyx.Compiler.Tests.Features.Packages.CheckedPackageIds

open System.Collections.Concurrent
open System.Threading
open Xunit
open NyxCompiler

/// The ids `take` gives `perThread` times on each of three threads, while another thread starts a checked file's ids
/// over and over, as a build that writes one does: those given more than once.
let private givenTwice (take: unit -> int64) =
    let perThread = 300_000
    let seen = ConcurrentDictionary<int64, int>()
    let mutable stop = false
    let starter = Thread(fun () -> while not (Volatile.Read &stop) do CheckedPackages.startIds () |> ignore)
    starter.Start()
    let takers = [ for _ in 1..3 -> Thread(fun () -> for _ in 1..perThread do seen.AddOrUpdate(take (), 1, fun _ count -> count + 1) |> ignore) ]
    for taker in takers do taker.Start()
    for taker in takers do taker.Join()
    Volatile.Write(&stop, true)
    starter.Join()
    seen |> Seq.filter (fun pair -> pair.Value > 1) |> Seq.map _.Key |> Seq.sort |> Seq.truncate 5 |> List.ofSeq

[<Fact>]
let ``Starting a checked file's ids gives no syntax-node id twice while other threads take them`` () =
    Assert.Equal<int64 list>([], givenTwice Parser.Program.NodeId.next)

[<Fact>]
let ``Starting a checked file's ids gives no symbol id twice while other threads take them`` () =
    Assert.Equal<int64 list>([], givenTwice SymbolId.nextNumber)
