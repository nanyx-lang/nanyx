/// A cache of each function's lowering to the core IR (see `CoreIrLowerModule.lowerModule`), for a process that compiles
/// the same program again and again, as the compile server and `--watch` do: a function whose definition an edit didn't
/// touch is lowered again only when what its lowering read of the typed module has changed.
///
/// Lowering a function reads the typed module through tables that write each read down (see `LowerReads`): its
/// definition and others', the types of their nodes, the contexts they require, and so on. A module that a build doesn't
/// check again keeps its definitions, the same objects, whose nodes have the ids they had, so a function of it reads
/// the same nodes; one it did check again gives new ones, and its functions are lowered again, whatever the edit (see
/// `LowerReads.replayed`). Lowering also asks for the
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

/// A function as it was lowered, kept with what its lowering read.
type Entry =
    { mutable Reads: Read list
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

/// Starts a build whose lowering reads `current` of the module as a whole: the cache is emptied if that has changed, and
/// an entry no build has used since the one before last is dropped.
let startBuild (current: obj) =
    if Enabled then
        let now = Interlocked.Increment &build
        if not (sameAnswer settings current) then entries.Clear()
        settings <- current
        for pair in entries do
            if pair.Value.Used < now - 2 then entries.TryRemove pair.Key |> ignore

/// Has this build use `entry`, without replaying it: a build that takes a function as it stood (see
/// `CoreIrLowerModule.Kept`) still has it, and lowers it from here once an edit reaches it.
let used (entry: Entry) = entry.Used <- Volatile.Read &build

/// What `key` lowered to, from the cache, if it has it and `replay` reads the reads its lowering made again, in order,
/// with the same answers: the entry then keeps the reads as they read now (see `LowerReads.replayed`).
let tryReplay (key: Key) (replay: Read list -> Read list option) : Entry option =
    match entries.TryGetValue key with
    | true, entry ->
        match replay entry.Reads with
        | Some reads ->
            entry.Reads <- reads
            used entry
            Interlocked.Increment &Hits |> ignore
            Some entry
        | None ->
            Interlocked.Increment &Misses |> ignore
            None
    | _ -> None

/// Whether the cache has a lowering of `key`, which may or may not read now as it read then.
let has (key: Key) = entries.ContainsKey key

/// `lower ()`, with the reads it makes written down and kept in the cache with the function it gives: the object the
/// cache had, where it lowered to the function it was, at the places it was. A module checked again is lowered again, whatever the edit,
/// and the passes after lowering keep what they made of a function by the object (see `FunctionMemo`), so they go
/// over the functions an edit changed and no other of its module.
let recording (key: Key) (lower: unit -> Function) : Entry =
    let reads = Reads()
    let lowered =
        let lowered = Recording.During(reads, lower)
        match entries.TryGetValue key with
        | true, was when was.Lowered = lowered && FunctionSnapshots.placesOf was.Lowered = FunctionSnapshots.placesOf lowered -> was.Lowered
        | _ -> lowered
    let entry = { Reads = reads.ToList(); Lowered = lowered; Used = Volatile.Read &build }
    entries[key] <- entry
    entry