/// A cache of what inlining makes of each function (see `CoreIrInline`), for a process that compiles the same program
/// again and again, as the compile server and `--watch` do: a function an edit didn't touch is inlined into again only
/// when what its inlining read of the module has changed.
///
/// Inlining into a function reads the function, as it was lowered, and asks the module about others as it goes: a callee
/// as it is by then (inlined into first, which it asks for), the number of parameters and the result of a function a
/// closure is over, whether a function is in a cycle, is called once in the module or has been inlined somewhere already,
/// and it marks the functions it inlines as inlined. The cache keeps each function's result with what it read, in order.
/// A later build that lowers the same function, places and all, reads the module again in the same order, inlining into
/// the same callees first and marking the same functions, as inlining would have up to there; if every answer is the
/// same, so is the result, and it is used. A callee the cache gave back is the same object it was, so comparing it costs
/// nothing.
module internal Transpiler.Wasm.InlineCache

open System.Collections.Concurrent
open System.Collections.Generic
open System.Threading
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.FunctionSnapshots

/// What inlining into a function read of the module, with the answer, or did to it.
type Read =
    /// It asked for a function to be inlined into before it looks at a call to it.
    | Prepared of string
    | Callee of string * Snapshot option
    /// The number of parameters and the result of a function, which is all the simplifier reads of one.
    | Shape of string * (int * IrType) option
    | Cyclic of string * bool
    | CalledOnce of string * bool
    | Placed of string * bool
    /// It inlined a function, which is then placed.
    | Place of string
    | Exported of bool

/// What inlining into the module's functions is given, the same for each function in a build.
type Module =
    { Functions: Dictionary<string, Function>
      Cyclic: Set<string>
      CalledOnce: Set<string>
      Placed: HashSet<string>
      Exported: Set<string>
      /// Inlines into a function, if it isn't yet.
      Prepare: string -> unit }

/// The module as inlining into `name` reads it, with each read written down in `record`, if given.
type Reads private (m: Module, name: string, record: ResizeArray<Read> option) =
    let note read answer =
        record |> Option.iter (fun reads -> reads.Add read)
        answer

    new(m: Module, name: string) = Reads(m, name, None)

    member _.Prepare(callee: string) =
        record |> Option.iter (fun reads -> reads.Add(Prepared callee))
        m.Prepare callee

    member _.Callee(callee: string) =
        let found = match m.Functions.TryGetValue callee with | true, f -> Some f | _ -> None
        note (Callee(callee, found |> Option.map snapshot)) found

    member _.Shape(callee: string) =
        let found = match m.Functions.TryGetValue callee with | true, f -> Some(f.Params.Length, f.Result) | _ -> None
        note (Shape(callee, found)) found

    member _.IsCyclic(callee: string) = let answer = m.Cyclic.Contains callee in note (Cyclic(callee, answer)) answer
    member _.IsCalledOnce(callee: string) = let answer = m.CalledOnce.Contains callee in note (CalledOnce(callee, answer)) answer
    member _.IsPlaced(callee: string) = let answer = m.Placed.Contains callee in note (Placed(callee, answer)) answer

    member _.Place(callee: string) =
        record |> Option.iter (fun reads -> reads.Add(Place callee))
        m.Placed.Add callee |> ignore

    member _.IsExported = let answer = m.Exported.Contains name in note (Exported answer) answer

    static member Recording(m: Module, name: string, record: ResizeArray<Read>) = Reads(m, name, Some record)

/// Reads the module again as the reads written down did, in order, and says whether every answer is the one they had.
/// A read whose answer differs stops the replay. The functions it asked to be inlined into first stay so, since inlining
/// asks for them first anyway, but those it placed are unplaced: inlining asks whether a function is placed before it
/// places it.
let private readsSame (m: Module) (name: string) (reads: Read list) =
    let found callee = match m.Functions.TryGetValue callee with | true, f -> Some f | _ -> None
    let placed = ResizeArray<string>()
    let same =
        reads
        |> List.forall (fun read ->
            match read with
            | Prepared callee -> m.Prepare callee; true
            | Callee(callee, None) -> (found callee).IsNone
            | Callee(callee, Some snapshot) -> found callee |> Option.exists (isOf snapshot)
            | Shape(callee, shape) -> (found callee |> Option.map (fun f -> f.Params.Length, f.Result)) = shape
            | Cyclic(callee, answer) -> m.Cyclic.Contains callee = answer
            | CalledOnce(callee, answer) -> m.CalledOnce.Contains callee = answer
            | Placed(callee, answer) -> m.Placed.Contains callee = answer
            | Place callee ->
                if m.Placed.Add callee then placed.Add callee
                true
            | Exported answer -> m.Exported.Contains name = answer)
    if not same then
        for callee in placed do
            m.Placed.Remove callee |> ignore
    same

type private Entry =
    { Lowered: Snapshot
      Reads: Read list
      Inlined: Function
      /// The last build that used the entry, which `startBuild` keeps it for.
      mutable Used: int }

let private entries = ConcurrentDictionary<string, Entry>()

/// How many functions the cache has given back, for the tests.
let mutable internal Hits = 0
let mutable private build = 0

/// Whether inlining is cached: off unless a process that compiles the same program again turns it on (see
/// `EmitCache.Enabled`).
let mutable Enabled = false

/// Starts a build: an entry no build has used since the one before last is dropped.
let startBuild () =
    if Enabled then
        let current = Interlocked.Increment &build
        for pair in entries do
            if pair.Value.Used < current - 2 then entries.TryRemove pair.Key |> ignore

/// `f` inlined into by `inline'`, which reads the module through the `Reads` it is given, from the cache where it has
/// `f` and the module answers its reads as it did, and kept there otherwise.
let inlined (m: Module) (f: Function) (inline': Reads -> Function) : Function =
    if not Enabled then inline' (Reads(m, f.Name))
    else
        let current = Volatile.Read &build
        match entries.TryGetValue f.Name with
        | true, entry when isOf entry.Lowered f && readsSame m f.Name entry.Reads ->
            entry.Used <- current
            Interlocked.Increment &Hits |> ignore
            entry.Inlined
        | _ ->
            let reads = ResizeArray<Read>()
            let result = inline' (Reads.Recording(m, f.Name, reads))
            entries[f.Name] <- { Lowered = snapshot f; Reads = List.ofSeq reads; Inlined = result; Used = current }
            result
