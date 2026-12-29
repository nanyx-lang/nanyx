/// A cache of each function's lowering to the core IR (see `CoreIrLowerModule.lowerModule`), for a process that compiles
/// the same program again and again, as the compile server and `--watch` do: a function whose definition an edit didn't
/// touch is lowered again only when what its lowering read of the typed module has changed.
///
/// Lowering a function reads the typed module through tables that write each read down (see `LowerReads`): its
/// definition and others', the types of their nodes, the contexts they require, and so on. A module that a build doesn't
/// check again keeps its nodes' ids, so a definition it didn't touch reads the same nodes; one it did gives the same code
/// at the same places new ids, which a replay pairs with the old (see `LowerReads.replayed`). Lowering also asks for the
/// functions it calls, by the specialisation each needs, and numbers the types its `Type` values stand for; those are
/// written down in order. The cache keeps each function with what its lowering read. A later build that lowers the
/// same function asks for the same functions again, in order, as the lowering would have, and reads the rest again; if
/// every answer is the same, so is the function, and it is used. What every lowering reads of the module as a whole,
/// such as its contexts' layouts, is compared once a build, and the cache is emptied when it has changed.
module internal Transpiler.Wasm.LowerCache

open System.Collections.Concurrent
open System.Threading
open NyxCompiler
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrLowerKnown
open Transpiler.Wasm.CoreIrLowerScope
open Transpiler.Wasm.LowerReads

/// What a function's lowering depends on besides what it reads: the function asked for, at what types, how, and its name.
type Key = SpecKey * Map<int, Ty> * Lowering * string

type private Entry =
    { Reads: Read list
      Lowered: Function
      /// The last build that used the entry, which `startBuild` keeps it for.
      mutable Used: int }

let private entries = ConcurrentDictionary<Key, Entry>()

/// What every lowering read of the module as a whole in the last build (see `CoreIrLowerInput.settings`).
let mutable private settings: obj = null

/// How many functions the cache has given back, and how many it had and couldn't, for the tests.
let mutable internal Hits = 0
let mutable internal Misses = 0
let mutable private build = 0

/// Whether lowering is cached: off unless a process that compiles the same program again turns it on (see
/// `EmitCache.Enabled`).
let mutable Enabled = false

/// Starts a build whose lowering reads `current` of the module as a whole: the cache is emptied if that has changed.
let startBuild (current: obj) =
    if Enabled then
        if not (sameAnswer settings current) then entries.Clear()
        settings <- current

/// Starts a build that lowers the whole program: an entry no such build has used since the one before last is dropped.
/// A build that lowers only what an edit reaches (see `CoreIrLowerModule.Kept`) asks the cache of little, and what it
/// doesn't ask of is still the program's.
let startWhole () =
    if Enabled then
        let now = Interlocked.Increment &build
        for pair in entries do
            if pair.Value.Used < now - 2 then entries.TryRemove pair.Key |> ignore

/// The function `key` lowered to, from the cache, if it has it and `replay` reads the reads its lowering made again, in
/// order, with the same answers: the entry then keeps the reads as they read now (see `LowerReads.replayed`).
let tryReplay (key: Key) (replay: Read list -> Read list option) : Function option =
    match entries.TryGetValue key with
    | true, entry ->
        match replay entry.Reads with
        | Some reads ->
            entries[key] <- { entry with Reads = reads; Used = Volatile.Read &build }
            Interlocked.Increment &Hits |> ignore
            Some entry.Lowered
        | None ->
            Interlocked.Increment &Misses |> ignore
            None
    | _ -> None

/// `lower ()`, with the reads it makes written down and kept in the cache with the function it gives.
let recording (key: Key) (lower: unit -> Function) : Function =
    let reads = Reads()
    let lowered = Recording.During(reads, lower)
    entries[key] <- { Reads = reads.ToList(); Lowered = lowered; Used = Volatile.Read &build }
    lowered
