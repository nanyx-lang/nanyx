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
    /// Whether a function is of another unit than the one inlined into (see `Module.Units`).
    | Apart of string * bool

/// What inlining into the module's functions is given, the same for each function in a build.
type Module =
    { Functions: Dictionary<string, Function>
      Cyclic: HashSet<string>
      CalledOnce: HashSet<string>
      Placed: HashSet<string>
      Exported: HashSet<string>
      /// The unit each function is compiled in, by its name, where functions are inlined only within one: the source
      /// module of the definition it was lowered from (see Stage 4, in The compiler's architecture). A function that is
      /// of no one unit, as a specialisation is, which is the unit's that asked for it, has none, and so has every
      /// function where a build inlines across the whole program.
      Units: Dictionary<string, string>
      /// The functions small enough, and calling nothing, that a unit shows their bodies to the units that call them: a
      /// wrapper of one instruction, as `UInt32.rotateLeft` is, which is inlined wherever it is called.
      Shown: HashSet<string>
      /// Inlines into a function, if it isn't yet.
      Prepare: string -> unit }

/// Whether `callee` is of another unit than `name` (see `Module.Units`).
let private apart (m: Module) (name: string) (callee: string) =
    match m.Units.TryGetValue name, m.Units.TryGetValue callee with
    | (true, one), (true, other) -> one <> other && not (m.Shown.Contains callee)
    | _ -> false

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

    /// Whether `callee` is of another unit than the function inlined into, and so is not inlined into it.
    member _.IsApart(callee: string) = let answer = apart m name callee in note (Apart(callee, answer)) answer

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
            | Exported answer -> m.Exported.Contains name = answer
            | Apart(callee, answer) -> apart m name callee = answer)
    if not same then
        for callee in placed do
            m.Placed.Remove callee |> ignore
    same

/// Whether the module answers `reads`, what inlining into `name` read of another state of it, as it answered then (see
/// `readsSame`): for what was inlined into ahead of its turn (see `CoreIrInline.inlineCalls`).
let internal readsAgain (m: Module) (name: string) (reads: Read list) = readsSame m name reads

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

/// Whether the cache holds nothing: a process that keeps its builds has made none of this program yet.
let internal isEmpty () = entries.IsEmpty

/// Keeps `result`, what inlining into `f` gave when it read `reads`, as `inlined` keeps what it works out: for a
/// function inlined into ahead of its turn and taken in it (see `CoreIrInline.inlineCalls`).
let internal keep (f: Function) (reads: Read list) (result: Function) =
    if Enabled then entries[f.Name] <- { Lowered = snapshot f; Reads = reads; Inlined = result; Used = Volatile.Read &build }
