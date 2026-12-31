/// A cache of each function's emitted text (see `CoreIrEmit.emitFunction`), for a process that compiles the same program
/// again and again, as the compile server and `--watch` do: a function an edit didn't touch is emitted again only when
/// what its emit asked of the module has changed.
///
/// An emit reads the function, the module's settings (`EmitContext`'s flags and its state machines), and asks the module
/// questions: a tag's number, a function's table slot, a record layout's number, a call's signature, a file's shown name,
/// and so on, some of which number something the first time they are asked. The cache keeps each function's text with
/// the questions its emit asked, in order, and their answers. A later emit of the same function, with the same places and
/// settings, asks the module the same questions again, in the same order, so that what they number is numbered as the
/// emit would have; if every answer is the same, the text is too, and it is used. Static data is named by token (see
/// `DataAddresses`), so data moving elsewhere in the program changes no answer.
module internal Transpiler.Wasm.EmitCache

open System.Collections.Concurrent
open System.Threading
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrEmit
open Transpiler.Wasm.FunctionSnapshots

/// A question an emit asked the module (see `EmitContext`), with its answer.
type private Asked =
    | TagId of string * int
    | StaticClosure of string * int
    | RecordLayoutId of string list
    | FunctionSlot of string * int
    | IndirectCall of (string list * string)
    | Signature of string * (IrType list * IrType) option
    | ShownFile of string * string
    | TakesOver of string * int * bool
    | ProbeId of int
    | BorrowedIn of Set<int>

/// What an emit of a function depends on besides the questions it asks: the function, the places its code was made from,
/// in the order the walk meets them, and the module's settings. Finding a key is cheap: it is hashed by the function's
/// name and parameters alone, not its whole body, which a build's few versions of a function tell apart; the same
/// function, which a cache upstream gives back, is the same without a walk; and its places are found only when a
/// function equal to another needs them.
[<Struct; CustomEquality; NoComparison>]
type private Key =
    { Function: Function
      Places: Lazy<Where list>
      Settings: bool * bool * bool * bool * bool * Set<string> }

    override this.Equals(other) =
        match other with
        | :? Key as other ->
            this.Settings = other.Settings
            && (obj.ReferenceEquals(this.Function, other.Function)
                || (this.Function = other.Function && this.Places.Value = other.Places.Value))
        | _ -> false

    override this.GetHashCode() = hash (this.Function.Name, this.Function.Params.Length)

type private Entry =
    { Asked: Asked list
      Emitted: Emitted
      /// The last build that used the entry, which `startBuild` keeps it for.
      mutable Used: int }

let private entries = ConcurrentDictionary<Key, Entry>()

/// The entry of each function emitted with no export, by the function itself, with the settings it was emitted with: a
/// function the passes before gave back is the same object (see `FunctionMemo`), which is found here without hashing
/// its key into `entries`, whose other versions of a function of the same name it would be compared with, body and all.
let private byFunction = System.Runtime.CompilerServices.ConditionalWeakTable<Function, Key * Entry>()

/// The same for a function emitted with an export, as each test is, by the function and the export's name. Its key holds
/// a copy of the function under another name, a new object at each build, so that without this an exported function
/// an edit didn't touch was found in `entries` by comparing its whole body with the copy kept there.
let private byExported =
    System.Runtime.CompilerServices.ConditionalWeakTable<Function, ConcurrentDictionary<string, Key * Entry>>()

/// How many emits the cache has answered, for the tests.
let mutable internal Hits = 0
let mutable private build = 0

/// Whether emits are cached: off unless a process that compiles the same program again turns it on, so that a process
/// that compiles many programs once each, as the tests do, keeps nothing.
let mutable Enabled = false

/// Starts a build: an entry no build has used since the one before last is dropped, so the cache holds only what the
/// program still has.
let startBuild () =
    if Enabled then
        let current = Interlocked.Increment &build
        for pair in entries do
            if pair.Value.Used < current - 2 then entries.TryRemove pair.Key |> ignore

let private keyOf (context: EmitContext) (func: Function) : Key =
    { Function = func
      Places = lazy (FunctionSnapshots.placesOf func)
      Settings = (context.CheckMemory, context.DbgToRuntime, context.YieldAtEveryWait, context.FrameDrops, context.ShownFile.IsSome, context.StateMachines) }

/// `context`, with each question it is asked written down in `asked`, newest first.
let private recording (context: EmitContext) (asked: ResizeArray<Asked>) : EmitContext =
    let note value answer =
        asked.Add value
        answer
    { context with
        TagId = fun name -> let id = context.TagId name in note (TagId(name, id)) id
        StaticClosure = fun name arity -> note (StaticClosure(name, arity)) (context.StaticClosure name arity)
        RecordLayoutId = fun fields -> note (RecordLayoutId fields) (context.RecordLayoutId fields)
        FunctionSlot = fun name arity -> note (FunctionSlot(name, arity)) (context.FunctionSlot name arity)
        IndirectCall = fun signature -> context.IndirectCall signature; asked.Add(IndirectCall signature)
        Signature = fun name -> let found = context.Signature name in note (Signature(name, found)) found
        ShownFile = context.ShownFile |> Option.map (fun shown -> fun file -> let name = shown file in note (ShownFile(file, name)) name)
        TakesOver = fun name index -> let takes = context.TakesOver name index in note (TakesOver(name, index, takes)) takes
        ProbeId = fun () -> let id = context.ProbeId () in note (ProbeId id) id
        BorrowedIn = fun func -> let borrowed = context.BorrowedIn func in note (BorrowedIn borrowed) borrowed }

/// Asks `context` the questions an emit asked, in order, as the emit would ask them, and says whether every answer is
/// the one it had then. `func` is the function emitted, which `BorrowedIn` is asked of.
let private answersSame (context: EmitContext) (func: Function) (asked: Asked list) : bool =
    asked
    |> List.forall (fun question ->
        match question with
        | TagId(name, id) -> context.TagId name = id
        | StaticClosure(name, arity) -> context.StaticClosure name arity |> ignore; true
        // Named by token in the text, whatever number each has: asked so that it is numbered as the emit would.
        | RecordLayoutId fields -> context.RecordLayoutId fields |> ignore; true
        | FunctionSlot(name, arity) -> context.FunctionSlot name arity |> ignore; true
        | IndirectCall signature -> context.IndirectCall signature; true
        | Signature(name, found) -> context.Signature name = found
        | ShownFile(file, name) -> context.ShownFile |> Option.exists (fun shown -> shown file = name)
        | TakesOver(name, index, takes) -> context.TakesOver name index = takes
        | ProbeId id -> context.ProbeId () = id
        | BorrowedIn borrowed -> context.BorrowedIn func = borrowed)

/// `CoreIrEmit.emitFunction`, from the cache where it has the function and the module answers its questions as it did
/// (see the module's comment), and kept there otherwise. An emit whose text is thrown away, untidied, isn't cached.
let emitFunction (context: EmitContext) (func: Function) (exportName: string option) : Emitted =
    if not Enabled || not context.Tidy then
        CoreIrEmit.emitFunction context func exportName
    else
        // A function emitted with no export is keyed as it is, so that the same function, given back by a cache before
        // this one, is found without comparing it.
        let key =
            match exportName with
            | Some name -> keyOf context { func with Name = func.Name + " " + name }
            | None -> keyOf context func
        let current = Volatile.Read &build
        let ofTheFunction =
            match exportName with
            | None ->
                match byFunction.TryGetValue func with
                | true, (seen, entry) when seen.Settings = key.Settings -> Some entry
                | _ -> None
            | Some name ->
                match byExported.TryGetValue func with
                | true, exported ->
                    match exported.TryGetValue name with
                    | true, (seen, entry) when seen.Settings = key.Settings -> Some entry
                    | _ -> None
                | false, _ -> None
        let found =
            match ofTheFunction with
            | Some entry -> Some entry
            | None ->
                match entries.TryGetValue key with
                | true, entry -> Some entry
                | false, _ -> None
        // The entry is the function's from now on, whichever way it was found.
        let keep (entry: Entry) =
            match exportName with
            | None -> byFunction.AddOrUpdate(func, (key, entry))
            | Some name -> byExported.GetValue(func, fun _ -> ConcurrentDictionary<string, Key * Entry>()).[name] <- (key, entry)
        match found with
        // A question whose answer differs stops the replay, so the questions after it are asked again by the emit itself.
        // Those before it were asked as the emit asks them, so numbering them again is harmless.
        | Some entry when answersSame context func entry.Asked ->
            entry.Used <- current
            keep entry
            Interlocked.Increment &Hits |> ignore
            entry.Emitted
        | _ ->
            let asked = ResizeArray<Asked>()
            let emitted = CoreIrEmit.emitFunction (recording context asked) func exportName
            // A probe's number is the next in the module, so a function with probes is emitted afresh each time.
            if not (asked |> Seq.exists (function ProbeId _ -> true | _ -> false)) then
                let entry = { Asked = List.ofSeq asked; Emitted = emitted; Used = current }
                entries[key] <- entry
                keep entry
            emitted
