/// What a build wrote once its functions were through the passes, kept for the next build of the program in a process
/// that keeps its builds, as `--watch` and the compile server do (see `CodeGen.cacheBetweenBuilds`): the tables it
/// numbered tags, record layouts and table slots in, each function's text, and the rest of the module's.
///
/// A build after an edit has nearly all the functions the build before had, the same objects (see `FunctionMemo`).
/// Writing the module went through every one of them all the same: to gather the module's tags and strings, to ask
/// each function's kept text its questions again so that the tables were numbered as before, to gather the types
/// that need a drop function, to prune the text and to place its data. Here the build is given what the last one
/// wrote instead, and writes only the functions that are other objects, against the tables as they stand.
///
/// That is right while the rest of the module's text is what it was, and the rest is made from more than the
/// functions' own code: from what each function adds to the module's facts, its tags, strings, static data and
/// imports, the types it needs support functions for, the closures it makes, whether it can wait, the runtime's
/// helpers it calls, and from what the tables hold once every function is written. So a function that changed must
/// show the module what it showed (`showsTheSame`) and be written without a table growing. The runtime's helpers and
/// the drop functions it calls may be others than it called, as an edit that takes a subtraction out of a function
/// calls one helper fewer: what matters to the rest is which of them the module's functions call between them, so
/// each is kept with how many functions call it (`Users`), and the rest stands while none gains its first or loses
/// its last. Where any of that fails, or the module is given anything else than it was (`Given`), the build writes
/// the whole module as it always did, which is right whatever changed. See "The backend's part of step 2, in steps"
/// in The compiler's architecture.
module internal Transpiler.Wasm.KeptTail

open System.Collections.Generic
open System.Threading
open NyxCompiler
open Transpiler.Wasm.Backend
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CodeGenModule

/// What a module's text is made from besides the functions it is given once they are through the passes.
type Given =
    { Options: WasmOptions
      /// The name each of the root's own definitions is exported under (see `CodeGenLowering.exportedAsOf`).
      Written: Map<string, string>
      /// The name each definition is written by, which the module's markers give (see `nameMarkers`).
      WrittenNames: Map<string, string>
      ContextRequirements: Map<string, ContextMemberKey list>
      Specialisations: Set<string>
      CachedNames: Set<string>
      OwningEntries: Set<string>
      /// The functions as they were lowered, before the passes, whose names the module's markers are made from.
      Lowered: Function list
      Start: Function option }

/// How many of a module's functions use each of the things the rest of its text is made from by which are used at
/// all: the runtime's helpers a function calls, the drop and dup functions its text names (see
/// `WatUnreferenced.referencesIn`), and linear memory.
type Users =
    { Helpers: Dictionary<string, int>
      References: Dictionary<string, int>
      mutable TouchingMemory: int }

/// What the last build wrote.
type Kept =
    { Given: Given
      /// The functions written, in order.
      Functions: Function list
      /// Writes a function's text against the tables as the build left them, noting in the `Emission` it is given
      /// what `renderFunction` notes.
      Render: Emission -> Function -> string
      /// How far the build's tables had come: the table slots given, the record layouts numbered, the types of the
      /// indirect calls and the files of the standard library named. A function written without any of them moving
      /// asked the module nothing it hadn't been asked.
      Numbered: unit -> int list
      /// Each function's text, in order, before its data's addresses are placed.
      Rendered: string list
      Users: Users
      /// What each token in a function's text stands for (see `CodeGenModule.addressIn`).
      Placed: DataAddresses.DataAddress -> int
      Pieces: ModulePieces.Module
      Report: BackendReport }

/// What the last build wrote, for the next to take: none once a build has taken it, until that build keeps its own.
let mutable private last: Kept = Unchecked.defaultof<Kept>

/// How many builds wrote only the functions that changed, and how many functions they wrote, for the tests.
let mutable Fast = 0
let mutable Written = 0

/// What the last build wrote, which is then this build's alone: it writes against the tables kept there, and a build
/// going on beside it writes its whole module.
let take () : Kept option =
    match Interlocked.Exchange(&last, Unchecked.defaultof<Kept>) with
    | kept when obj.ReferenceEquals(kept, null) -> None
    | kept -> Some kept

/// Keeps what a build wrote for the next.
let keep (kept: Kept) = Volatile.Write(&last, kept)

/// Forgets what was kept, as a new process has nothing, for the tests.
let forget () = Volatile.Write(&last, Unchecked.defaultof<Kept>)

/// Whether a build is given what the build before was, but for the functions through the passes.
let private sameGiven (before: Given) (now: Given) =
    let same (a: 'T) (b: 'T) = obj.ReferenceEquals(a, b) || a = b
    before.Options = now.Options
    && (match before.Start, now.Start with
        | None, None -> true
        | Some a, Some b -> obj.ReferenceEquals(a, b)
        | _ -> false)
    && same before.Written now.Written
    && same before.WrittenNames now.WrittenNames
    && same before.ContextRequirements now.ContextRequirements
    && same before.Specialisations now.Specialisations
    && same before.CachedNames now.CachedNames
    && same before.OwningEntries now.OwningEntries
    && List.length before.Lowered = List.length now.Lowered
    && List.forall2 (fun (a: Function) (b: Function) -> obj.ReferenceEquals(a, b) || (a.Name = b.Name && a.Source = b.Source)) before.Lowered now.Lowered

/// The files of the standard library's that the places of `func`'s code name.
let private libraryFilesOf (func: Function) : Set<string> =
    FunctionSnapshots.placesOf func
    |> Seq.collect (Seq.map (fun (file, _, _) -> file))
    |> Seq.filter CoreIrEmit.isLibraryFile
    |> Set.ofSeq

/// Whether `after`, a function written in place of `before`, shows the rest of the module what `before` showed: its
/// name and type, and what it adds to each thing the module's text outside its functions is made from. Each is asked
/// as the module asks it, of the one function.
let private showsTheSame (before: Function) (after: Function) =
    let waits (func: Function) =
        let (splits, calls), (waits, asyncCalls) = CoreIrSplitPoints.waitsOf func
        splits, Set.ofSeq calls, waits, Set.ofSeq asyncCalls
    before.Name = after.Name
    && before.Source = after.Source
    && (before.Params |> List.map _.Type) = (after.Params |> List.map _.Type)
    && before.Result = after.Result
    && CoreIrFacts.collect [ before ] = CoreIrFacts.collect [ after ]
    && CoreIrDrop.collect [ before ] = CoreIrDrop.collect [ after ]
    && CoreIrPromotion.collect [ before ] = CoreIrPromotion.collect [ after ]
    && CoreIrEquality.collect [ before ] = CoreIrEquality.collect [ after ]
    && CoreIrOrdering.collect [ before ] = CoreIrOrdering.collect [ after ]
    && CoreIrHashing.collect [ before ] = CoreIrHashing.collect [ after ]
    && CoreIrArrays.collect [ before ] = CoreIrArrays.collect [ after ]
    && CoreIrClosureEntries.closuresIn before = CoreIrClosureEntries.closuresIn after
    && CoreIrClosureEntries.owningCallTypes [ before ] = CoreIrClosureEntries.owningCallTypes [ after ]
    && WasmHandlers.calledIn [ before ] = WasmHandlers.calledIn [ after ]
    && waits before = waits after
    && libraryFilesOf before = libraryFilesOf after

/// A place for what writing one function notes.
let noted () : Emission =
    { UsedHelpers = HashSet<string>()
      TouchesMemory = false
      FrameDrops = ResizeArray<string * string>() }

/// No users yet.
let noUsers () : Users =
    { Helpers = Dictionary<string, int>()
      References = Dictionary<string, int>()
      TouchingMemory = 0 }

/// Counts in `users` a function written as `text`, which noted `emission`.
let using (users: Users) (emission: Emission) (text: string) =
    let one (counts: Dictionary<string, int>) (name: string) =
        counts.[name] <- (match counts.TryGetValue name with | true, count -> count + 1 | false, _ -> 1)
    emission.UsedHelpers |> Seq.iter (one users.Helpers)
    WatUnreferenced.referencesIn text |> Array.iter (one users.References)
    if emission.TouchesMemory then users.TouchingMemory <- users.TouchingMemory + 1

/// Counts in `users` one function that used `before` using `after` instead, and says whether everything used still
/// has a user and nothing has its first: whether what the module's functions use between them is what it was.
let private moved (users: Dictionary<string, int>) (before: ISet<string>) (after: ISet<string>) : bool =
    let mutable same = true
    for name in after do
        if not (before.Contains name) then
            match users.TryGetValue name with
            | true, count when count > 0 -> users.[name] <- count + 1
            | _ -> same <- false
    for name in before do
        if not (after.Contains name) then
            match users.TryGetValue name with
            | true, count when count > 1 -> users.[name] <- count - 1
            | _ -> same <- false
    same

/// `items` with the item at each index of `replaced` the one it gives.
let private replacing (replaced: IReadOnlyDictionary<int, 'T>) (items: 'T list) : 'T list =
    items |> List.mapi (fun index item -> match replaced.TryGetValue index with | true, other -> other | false, _ -> item)

/// What a build given `given` and `functions`, through the passes, writes, from what the last build wrote, `kept`:
/// the functions that are other objects than the build before's written, and everything else as it was. None when
/// the whole module has to be written (see the module's comment), after which `kept` is of no use: its tables may
/// have been asked for more than the module it was kept for had.
let fast (kept: Kept) (given: Given) (functions: Function list) : Kept option =
    try
        if not (sameGiven kept.Given given)
           || List.length functions <> List.length kept.Functions
           || List.length kept.Rendered <> List.length functions
           || List.length kept.Pieces.Functions <> List.length functions then None
        else
            let changed = ResizeArray<int * Function * Function>()
            let mutable index = 0
            let mutable named = true
            for before, after in List.zip kept.Functions functions do
                if not (obj.ReferenceEquals(before, after)) then
                    if before.Name <> after.Name then named <- false
                    changed.Add((index, before, after))
                index <- index + 1
            if not named then None
            elif changed.Count = 0 then
                Interlocked.Increment &Fast |> ignore
                Some { kept with Given = given }
            elif changed |> Seq.exists (fun (_, before, after) -> not (showsTheSame before after)) then None
            else
                let numbered = kept.Numbered ()
                let rendered = List.toArray kept.Rendered
                let texts = Dictionary<int, string>()
                let mutable same = true
                for index, before, after in changed do
                    if same then
                        let was, now = noted (), noted ()
                        // The function's text as it was, from what is kept of it, then as it is.
                        let old = kept.Render was before
                        let text = kept.Render now after
                        let touching = kept.Users.TouchingMemory + (if now.TouchesMemory then 1 else 0) - (if was.TouchesMemory then 1 else 0)
                        same <-
                            old = rendered.[index]
                            && List.ofSeq was.FrameDrops = List.ofSeq now.FrameDrops
                            && moved kept.Users.Helpers was.UsedHelpers now.UsedHelpers
                            && moved kept.Users.References (HashSet(WatUnreferenced.referencesIn old)) (HashSet(WatUnreferenced.referencesIn text))
                            && (touching > 0) = (kept.Users.TouchingMemory > 0)
                        kept.Users.TouchingMemory <- touching
                        texts.[index] <- text
                if not same || kept.Numbered () <> numbered then None
                else
                    let placed = Dictionary<int, string>()
                    for KeyValue(index, text) in texts do
                        placed.[index] <- DataAddresses.resolveKept kept.Placed text
                    Interlocked.Increment &Fast |> ignore
                    Interlocked.Add(&Written, changed.Count) |> ignore
                    Some
                        { kept with
                            Given = given
                            Functions = functions
                            Rendered = replacing texts kept.Rendered
                            Pieces = { kept.Pieces with Functions = replacing placed kept.Pieces.Functions } }
    // What can't be written is the whole build's to report, where it is written.
    with _ -> None
