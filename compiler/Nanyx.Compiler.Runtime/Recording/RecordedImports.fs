namespace Nanyx.Runtime.Recording

open System
open System.Collections.Generic
open System.IO
open System.Text
open Wasmtime
open Nanyx.Runtime

/// A replay the program didn't follow: it asked for something other than what the recording holds next. `trap` is a trap
/// made where it did, whose frames are the program's stack there (see `RecordedImports.trampoline`), when there is one.
exception ReplayDiverged of message: string * trap: TrapException option

/// Where a recording is written to, or read from, as a program runs.
type RecordingMode =
    /// Every import call is made, and written to `writer`.
    | Recording of writer: BinaryWriter
    /// No import call is made but those that write to the program's standard output or error, or end it: each is
    /// answered from `entries`, a recording's, once it is checked to be the call the recording holds next.
    | Replaying of entries: Entry list

/// Where a replay that goes on live went live (see `RecordingWatch.WentLive`).
type WentLive =
    { /// Why, as a divergence's message says it: the call the recording doesn't have, or that the recording ended.
      Reason: string
      /// The call the program made for real first, as messages name it (see `RecordedImports.shownName`).
      Call: string
      /// How many recorded calls the replay had answered before it.
      Answered: int
      /// A trap made where it went live, whose frames are the program's stack there, when there is one.
      Trap: TrapException option }

/// What a recorded or replayed run tells the one watching it, the debugger, and asks of it.
type RecordingWatch =
    { /// The statement probes the program has passed, in a build with debug probes, which each call is marked with when
      /// it is recorded, and checked against when it is replayed: none in a build without them.
      Step: (unit -> int64) option
      /// Each call made or answered, by its module and name, as the recording holds it.
      Called: string * string -> Call -> unit
      /// The replay is about to stop, having diverged as the message says, with the program's frames still on the stack.
      Diverging: string -> unit
      /// Whether a replay writes what the program writes to its standard output and error: not where the debugger
      /// replays a run again to step back, up to where the run it stepped back from had written it.
      Echoes: unit -> bool
      /// Whether a replay leaves the program's writes to its standard output and error out of what it checks: each is
      /// made, and the recording's are passed over. A trace is replayed so (#3312), through code that may have been
      /// edited since: what the code writes reads nothing, so it can't change what the code sees, and an `assert` that
      /// now fails writes its message.
      WritesUnchecked: bool
      /// Whether a replay goes on live where it diverges, rather than stopping (#3784), and what it tells of where: from
      /// the call the recording doesn't have, or the first past its end, it makes each call for real, with the state the
      /// replay reached. A program that ends before the recording does then ends as it ends. `None` stops a replay that
      /// diverges, with `ReplayDiverged`.
      WentLive: (WentLive -> unit) option
      /// Where a replay records its own run, if it does, as a recording does (#3786): each call it answers, as the
      /// recording has it, and each it makes once it has gone live, so that a later replay is of this run.
      RecordsTo: BinaryWriter option
      /// Told, once a replay ends, how many of the recording's calls it answered.
      Answered: int -> unit }

module RecordingWatch =
    /// Nobody watching: a plain `nanyx run --record` or `--replay`.
    let none =
        { Step = None
          Called = (fun _ _ -> ())
          Diverging = ignore
          Echoes = (fun () -> true)
          WritesUnchecked = false
          WentLive = None
          RecordsTo = None
          Answered = ignore }

/// The program's calls of what is outside it recorded and replayed at the WebAssembly import boundary: each import the
/// program has of WASI preview 1, and of the runtime's own HTTP client, wait, key-value store and TCP connections
/// (`HttpImport`, `AsyncImport`, `KeyValueImport`, `MemoryCacheImport`, `TcpImport`), is defined as a wrapper. Recording, the wrapper makes the call, through a trampoline module that imports the program's
/// memory and exports it as its own, since WASI writes into the memory of the instance that calls it, and writes down the
/// call's arguments, the bytes it read from memory, its results and the bytes it wrote. Replaying, it checks the arguments
/// and the bytes read against the recording's, and writes the recorded bytes and results without making the call: so a
/// replay reads the files, the environment, the clock, the random numbers and the HTTP responses the recorded run read,
/// whatever they are now, and finds each request answered where the recorded run did. What the program writes to its
/// standard output and error is written again.
module RecordedImports =
    let wasiModule = "wasi_snapshot_preview1"

    /// The module a served program takes its request through and gives its response to (see `WasmServer`).
    [<Literal>]
    let serveModule = "nanyx:serve"

    /// Where a call reads from the program's memory, and writes to it, each a range of addresses as a start and a length,
    /// worked out from the call's arguments and, for what it wrote, from its results and memory once it returned.
    type private Ranges = Memory -> int64 array -> int64 list -> (int * int) list

    /// Some of what a call writes: the ranges, worked out from memory as the parts written before them left it. Its
    /// bytes are addresses, each an `i32`, into the buffer the argument numbered `MovedWith` points to, when it is given:
    /// a replay moves them with the buffer, which a build with debug probes, say, puts elsewhere.
    type private Written = { Ranges: Ranges; MovedWith: int option }

    type private RecordedCall =
        { /// The arguments that are addresses in the program's memory, which a build with debug probes puts elsewhere: a
          /// replay compares the bytes they point to, which `Reads` gives, rather than them.
          Pointers: Set<int>
          Reads: Ranges
          /// What the call writes, in the order a replay writes it: a part that says how much the next writes first.
          Writes: Written list
          /// What a later call needs to know of this one, worked out once it has written what it writes.
          After: Memory -> int64 array -> int64 list -> unit
          /// Whether the call is made on a replay too: one that writes to standard output or error, or ends the program.
          Replayed: int64 array -> bool
          /// Whether it is made on a replay only when the replay echoes what the program writes (see `Echoes`).
          Echoed: bool }

    let private none: Ranges = fun _ _ _ -> []
    let private at (pointer: int) (length: int) : Ranges = fun _ args _ -> [ int args.[pointer], length ]
    let private sized (pointer: int) (length: int) : Ranges = fun _ args _ -> [ int args.[pointer], int args.[length] ]

    /// `ranges`, for a WASI call that succeeded, with the error number 0: one that failed wrote nothing.
    let private onSuccess (ranges: Ranges) : Ranges = fun memory args results -> if results = [ 0L ] then ranges memory args results else []

    /// The buffers of the `count` iovecs at `vectors`, each a pointer and a length, the first `limit` bytes of them.
    let private iovecs (memory: Memory) (vectors: int) (count: int) (limit: int) =
        let mutable left = limit
        [ for index in 0 .. count - 1 do
              let pointer = memory.ReadInt32(int64 (vectors + 8 * index))
              let length = min left (memory.ReadInt32(int64 (vectors + 8 * index + 4)))
              if length > 0 then
                  left <- left - length
                  yield pointer, length ]

    /// A call whose arguments numbered `pointers` are addresses, which reads `reads` and writes, if it succeeds, each of
    /// `writes` in turn.
    let private call (pointers: int list) (reads: Ranges) (writes: Ranges list) =
        { Pointers = set pointers
          Reads = reads
          Writes = writes |> List.map (fun ranges -> { Ranges = onSuccess ranges; MovedWith = None })
          After = fun _ _ _ -> ()
          Replayed = fun _ -> false
          Echoed = false }

    /// The calls of WASI preview 1 the standard library makes, for one run: `args_get` and `environ_get` write as much as
    /// the `_sizes_get` before them said they would, and the pointers they write into their buffer.
    let private wasiCalls () : (string * RecordedCall) list =
        let sizes = Dictionary<string, int * int>()
        let sizesGet (kind: string) =
            { call [ 0; 1 ] none [ at 0 4; at 1 4 ] with
                After = fun memory args results -> if results = [ 0L ] then sizes.[kind] <- (memory.ReadInt32 args.[0], memory.ReadInt32 args.[1]) }
        let get (kind: string) =
            let sized (pick: int * int -> int) (pointer: int) : Ranges =
                fun _ args _ -> [ int args.[pointer], (match sizes.TryGetValue kind with | true, found -> pick found | _ -> 0) ]
            { call [ 0; 1 ] none [ sized snd 1 ] with
                Writes =
                    [ { Ranges = onSuccess (sized snd 1); MovedWith = None }
                      { Ranges = onSuccess (sized (fst >> (*) 4) 0); MovedWith = Some 1 } ] }
        // Into the iovecs at `vectors`, as many bytes as the count it writes at `read` says.
        let readInto (pointers: int list) (count: int) (vectors: int) (read: int) =
            call pointers none [ at read 4; (fun memory args _ -> iovecs memory (int args.[vectors]) (int args.[count]) (memory.ReadInt32 args.[read])) ]
        [ "args_sizes_get", sizesGet "args"
          "args_get", get "args"
          "environ_sizes_get", sizesGet "environ"
          "environ_get", get "environ"
          "clock_time_get", call [ 2 ] none [ at 2 8 ]
          "random_get", call [ 0 ] none [ sized 0 1 ]
          "fd_write",
          { call [ 1; 3 ] (fun memory args _ -> iovecs memory (int args.[1]) (int args.[2]) Int32.MaxValue) [ at 3 4 ] with
              Replayed = fun args -> args.[0] = 1L || args.[0] = 2L
              Echoed = true }
          "fd_read", readInto [ 1; 3 ] 2 1 3
          "fd_pread", readInto [ 1; 4 ] 2 1 4
          "fd_close", call [] none []
          "fd_prestat_get", call [ 1 ] none [ at 1 8 ]
          "fd_prestat_dir_name", call [ 1 ] none [ sized 1 2 ]
          "fd_filestat_get", call [ 1 ] none [ at 1 64 ]
          "fd_readdir", call [ 1; 4 ] none [ at 4 4; (fun memory args _ -> [ int args.[1], min (int args.[2]) (memory.ReadInt32 args.[4]) ]) ]
          "path_open", call [ 2; 8 ] (sized 2 3) [ at 8 4 ]
          "path_filestat_get", call [ 2; 4 ] (sized 2 3) [ at 4 64 ]
          "path_create_directory", call [ 1 ] (sized 1 2) []
          "path_unlink_file", call [ 1 ] (sized 1 2) []
          "proc_exit", { call [] none [] with Replayed = fun _ -> true } ]

    /// A call that, once it has an answer, writes its kind at the argument numbered `kind` and gives its length, which
    /// `kept` keeps for the `receive` after it (see `receiving`).
    let private answering (kept: int ref) (pointers: int list) (reads: Ranges) (kind: int) =
        let answered (results: int64 list) = match results with [ length ] when length >= 0L -> Some (int length) | _ -> None
        { Pointers = set pointers
          Reads = reads
          Writes = [ { Ranges = (fun _ args results -> if (answered results).IsSome then [ int args.[kind], 4 ] else []); MovedWith = None } ]
          After = fun _ _ results -> answered results |> Option.iter (fun length -> kept.Value <- length)
          Replayed = fun _ -> false
          Echoed = false }

    /// A `receive`, which writes as many bytes as `kept` says to the address it is given.
    let private receiving (kept: int ref) =
        { call [ 0 ] none [] with Writes = [ { Ranges = (fun _ args _ -> [ int args.[0], kept.Value ]); MovedWith = None } ] }

    /// The calls of the runtime's HTTP client (see `HttpImport`), for one run: `poll`, once a request is answered, and
    /// `send` write the kind of answer and give its length, which `receive` then writes. A request's answer is recorded
    /// where the program first found it answered, so a replay finds it there, and waits for nothing.
    let private httpCalls () : (string * RecordedCall) list =
        let kept = ref 0
        [ "start", { call [ 0 ] (sized 0 1) [] with Writes = [] }
          "poll", answering kept [ 1 ] none 1
          "forget", { call [] none [] with Writes = [] }
          "send", answering kept [ 0; 2 ] (sized 0 1) 2
          "receive", receiving kept ]

    /// The calls of the runtime's TCP connections (see `TcpImport`), for one run: `poll`, once an operation is done,
    /// writes the kind of answer and gives its length, which `receive` then writes, so a request's trace holds what each
    /// connection read, and a replay is given it with no server. What `connect`, `borrow`, `giveBack`, `write` and `secure` send is recorded,
    /// and checked on a replay; none of them is made on a replay, so a replay needs neither the server nor its
    /// certificate.
    let private tcpCalls () : (string * RecordedCall) list =
        let kept = ref 0
        [ "connect", { call [ 0 ] (sized 0 1) [] with Writes = [] }
          "borrow", { call [ 0; 2 ] (fun memory args results -> sized 0 1 memory args results @ sized 2 3 memory args results) [] with Writes = [] }
          "giveBack", { call [ 1 ] (sized 1 2) [] with Writes = [] }
          "write", { call [ 1 ] (sized 1 2) [] with Writes = [] }
          "read", { call [] none [] with Writes = [] }
          "secure", { call [ 1; 4 ] (fun memory args results -> sized 1 2 memory args results @ sized 4 5 memory args results) [] with Writes = [] }
          "poll", answering kept [ 1 ] none 1
          "forget", { call [] none [] with Writes = [] }
          "close", { call [] none [] with Writes = [] }
          "receive", receiving kept ]

    /// The calls of the runtime's key-value store (see `KeyValueImport`), for one run: `get` and `keys` give the length
    /// of what they keep, which `receive` then writes, so a request's trace holds what it read from the store, and a replay
    /// is given it. `set` and `delete` are recorded with what they wrote, and not made on a replay.
    let private keyValueCalls () : (string * RecordedCall) list =
        let mutable kept = 0
        let keep (call: RecordedCall) =
            { call with Writes = []; After = fun _ _ results -> match results with [ length ] when length >= 0L -> kept <- int length | _ -> () }
        [ "get", keep (call [ 0 ] (sized 0 1) [])
          "keys", keep (call [] none [])
          "receive", { call [ 0 ] none [] with Writes = [ { Ranges = (fun _ args _ -> [ int args.[0], kept ]); MovedWith = None } ] }
          "set", { call [ 0; 2 ] (fun memory args results -> sized 0 1 memory args results @ sized 2 3 memory args results) [] with Writes = [] }
          "delete", { call [ 0 ] (sized 0 1) [] with Writes = [] } ]

    /// The calls of the runtime's cache (see `MemoryCacheImport`), for one run, as the store's are: a replay is given what
    /// `get` found, and `set` and `delete` aren't made on one.
    let private memoryCacheCalls () : (string * RecordedCall) list =
        let mutable kept = 0
        [ "get", { call [ 0 ] (sized 0 1) [] with Writes = []; After = fun _ _ results -> match results with [ length ] when length >= 0L -> kept <- int length | _ -> () }
          "receive", { call [ 0 ] none [] with Writes = [ { Ranges = (fun _ args _ -> [ int args.[0], kept ]); MovedWith = None } ] }
          "set", { call [ 0; 2 ] (fun memory args results -> sized 0 1 memory args results @ sized 2 3 memory args results) [] with Writes = [] }
          "delete", { call [ 0 ] (sized 0 1) [] with Writes = [] } ]

    /// The calls of a served program's request (see `WasmServer`), for one request: `request` writes as many bytes as
    /// `requestLength` said, so a request's trace holds its request, and a replay is given it; `respond` is made on a
    /// replay too, as a write to standard output is, so that a replay gives its response.
    let private serveCalls () : (string * RecordedCall) list =
        let mutable length = 0
        [ "requestLength", { call [] none [] with Writes = []; After = fun _ _ results -> match results with [ given ] -> length <- int given | _ -> () }
          "request", { call [ 0 ] none [] with Writes = [ { Ranges = (fun _ args _ -> [ int args.[0], length ]); MovedWith = None } ] }
          "respond", { call [ 0 ] (sized 0 1) [] with Writes = []; Replayed = (fun _ -> true); Echoed = true } ]

    /// The calls a recording holds, for one run, by their module and name.
    let private calls () : Map<string * string, RecordedCall> =
        [ wasiModule, wasiCalls ()
          HttpImport.moduleName, httpCalls ()
          AsyncImport.moduleName, [ "wait", { call [] none [] with Writes = [] } ]
          KeyValueImport.moduleName, keyValueCalls ()
          MemoryCacheImport.moduleName, memoryCacheCalls ()
          TcpImport.moduleName, tcpCalls ()
          serveModule, serveCalls () ]
        |> List.collect (fun (moduleName, calls) -> calls |> List.map (fun (name, call) -> (moduleName, name), call))
        |> Map.ofList

    /// The modules whose imports a recording holds: their calls are in `calls`.
    let private recordedModules = set [ wasiModule; HttpImport.moduleName; AsyncImport.moduleName; KeyValueImport.moduleName; MemoryCacheImport.moduleName; TcpImport.moduleName; serveModule ]

    /// Whether `linker` gets wrappers for the imports of `moduleName` in a recorded or replayed run, rather than the
    /// runtime's own definitions.
    let wraps (moduleName: string) = recordedModules.Contains moduleName

    /// The imports of `module'` a recording can't hold, each as `module.name`: the calls of the modules it records that
    /// `calls` doesn't have.
    let unsupported (module': Module) : string list =
        let known = calls ()
        module'.Imports
        |> Seq.filter (fun import -> recordedModules.Contains import.ModuleName && not (known.ContainsKey(import.ModuleName, import.Name)))
        |> Seq.map (fun import -> $"{import.ModuleName}.{import.Name}")
        |> List.ofSeq

    /// A call as messages name it: by its name alone for WASI's, and with its module for the runtime's own.
    let shownName (moduleName: string, name: string) = if moduleName = wasiModule then name else $"{moduleName}.{name}"

    let private kindText (kind: ValueKind) =
        match kind with
        | ValueKind.Int32 -> "i32"
        | ValueKind.Int64 -> "i64"
        | ValueKind.Float32 -> "f32"
        | ValueKind.Float64 -> "f64"
        | other -> raise (NotSupportedException $"an import with a {other} parameter")

    /// The name the trampoline exports the call `name` of `moduleName` by.
    let private exportName (moduleName: string, name: string) = $"{moduleName}.{name}"

    /// The export of the trampoline that traps, which a replay calls where it diverges: a trap a host function raises has
    /// no frames, and this one has the program's under it.
    let private divergeName = "nanyx.diverge"

    /// The trampoline's module name, whose frames are left out of a stack.
    let trampolineModuleName = "nanyx:record"

    /// The trampoline for the calls `imported`, each a module, a name and its parameters' and results' kinds: a module
    /// that imports the program's memory and each call, and exports the memory, as `memory`, each call, by
    /// `exportName`, and a function that traps, by `divergeName`.
    let private trampoline (imported: ((string * string) * ValueKind list * ValueKind list) list) =
        let signature (parameters: ValueKind list) (results: ValueKind list) =
            let listed (keyword: string) (kinds: ValueKind list) =
                if kinds.IsEmpty then "" else "(" + keyword + " " + (kinds |> List.map kindText |> String.concat " ") + ")"
            listed "param" parameters + " " + listed "result" results
        let imports =
            imported
            |> List.mapi (fun index ((moduleName, name), parameters, results) ->
                $"  (import \"{moduleName}\" \"{name}\" (func $call{index} {signature parameters results}))")
        let exports =
            imported
            |> List.mapi (fun index (call, parameters, results) ->
                let gets = parameters |> List.mapi (fun index _ -> $"local.get {index}") |> String.concat " "
                $"  (func (export \"{exportName call}\") {signature parameters results} {gets} call $call{index})")
        [ yield "(module"
          yield "  (import \"program\" \"memory\" (memory 0))"
          yield! imports
          yield "  (export \"memory\" (memory 0))"
          yield! exports
          yield $"  (func (export \"{divergeName}\") unreachable)"
          yield ")" ]
        |> String.concat "\n"

    /// `bytes`, as an error message shows them: as text if they are text, else by their length.
    let private shown (bytes: byte array) =
        let text = Encoding.UTF8.GetString bytes
        if bytes.Length <= 200 && text |> Seq.forall (fun c -> not (Char.IsControl c) || c = '\n' || c = '\t') then $"'{text}'"
        else $"{bytes.Length} bytes"

    /// What a recorded run is being given or answered from, and how far it has got: what `define` keeps for one run.
    type Session internal (mode: RecordingMode, watch: RecordingWatch) =
        let ids = Dictionary<string * string, int>()
        let names =
            match mode with
            | Replaying entries -> entries |> List.choose (function ImportName(id, moduleName, name) -> Some (id, (moduleName, name)) | _ -> None) |> Map.ofList
            | Recording _ -> Map.empty
        let known = calls ()
        let mutable remaining =
            match mode with
            | Replaying entries ->
                entries
                |> List.choose (function CallMade call -> Some call | _ -> None)
                // A write to standard output or error isn't checked, when the watcher says so (see `WritesUnchecked`).
                |> List.filter (fun call ->
                    not watch.WritesUnchecked
                    || not (names |> Map.tryFind call.Import |> Option.exists (fun called -> known.[called].Echoed && known.[called].Replayed (Array.ofList call.Arguments))))
            | Recording _ -> []
        let ended = match mode with Replaying entries -> entries |> List.exists (function Ended _ -> true | _ -> false) | Recording _ -> false
        let mutable made = 0
        let mutable live = false
        let mutable answered = 0
        let mutable forward: IReadOnlyDictionary<string, Function> = Dictionary<string, Function>()

        member internal _.Forward with set (functions: IReadOnlyDictionary<string, Function>) = forward <- functions

        /// The calls the recording holds that the replay hasn't reached.
        member _.Remaining = remaining.Length

        /// Makes the call `call` with `args`, through the trampoline.
        member internal _.Call (call: string * string) (args: int64 array) (kinds: ValueKind list) : int64 list =
            let boxed = Array.map2 (fun (kind: ValueKind) (value: int64) -> if kind = ValueKind.Int64 then ValueBox.op_Implicit value else ValueBox.op_Implicit (int value)) (Array.ofList kinds) args
            match forward.[exportName call].Invoke(ReadOnlySpan boxed) with
            | null -> []
            | :? int as value -> [ int64 value ]
            | :? int64 as value -> [ value ]
            | other -> raise (NotSupportedException $"an import that gives {other}")

        /// Writes the call of `name` of `moduleName` down, as `call`.
        member internal _.Record (writer: BinaryWriter) (moduleName: string, name: string) (call: Call) =
            let id =
                match ids.TryGetValue((moduleName, name)) with
                | true, id -> id
                | _ ->
                    let id = ids.Count
                    ids.[(moduleName, name)] <- id
                    RecordingFile.writeEntry writer (ImportName(id, moduleName, name))
                    id
            RecordingFile.writeEntry writer (CallMade { call with Import = id })
            writer.Flush()

        /// The step the program is at, 0 in a build without probes.
        member internal _.Step = watch.Step |> Option.map (fun step -> step ()) |> Option.defaultValue 0L

        /// Tells the watcher of the call `called` made or answered, as `call`.
        member internal _.Called (called: string * string) (call: Call) = watch.Called called call

        /// A trap made where the program is, from a function of the trampoline that traps, whose frames are the program's
        /// stack there.
        member private _.Trap() =
            match forward.TryGetValue divergeName with
            | true, diverge ->
                try
                    diverge.Invoke() |> ignore
                    None
                with :? TrapException as trap -> Some trap
            | _ -> None

        /// Whether the replay has gone live (see `RecordingWatch.WentLive`): each call is made for real from here on.
        member _.Live = live

        /// Whether a replay that diverges goes on live rather than stopping.
        member _.GoesLive = watch.WentLive.IsSome

        /// The replay diverged at the call `called`, as `message` says: it goes live there, if the watcher asked for that,
        /// and tells it where, having answered the calls before; or else it stops, with the program's stack.
        member internal this.Diverge (called: string * string) (message: string) : unit =
            match watch.WentLive with
            | Some wentLive ->
                live <- true
                wentLive { Reason = message; Call = shownName called; Answered = made - 1; Trap = this.Trap() }
            | None ->
                watch.Diverging message
                raise (ReplayDiverged(message, this.Trap()))

        /// The calls the replay has made.
        member internal _.Made = made

        /// Counts a call answered from the recording.
        member internal _.Answer() = answered <- answered + 1

        /// How many of the recording's calls the replay has answered.
        member _.Answered = answered

        /// The recorded call the replay is at, checked to be a call of `called` with `args` that read `inputs`, at the
        /// step `step` if the recording and the run both count steps. The arguments numbered `pointers` are addresses,
        /// which another build of the program may have elsewhere: the bytes they point to are among `inputs`. None where
        /// the replay goes live instead (see `Diverge`).
        member internal this.Next (called: string * string) (pointers: Set<int>) (args: int64 list) (inputs: byte array list) (step: int64) : Call option =
            made <- made + 1
            let name = shownName called
            let values (args: int64 list) = args |> List.mapi (fun index value -> if pointers.Contains index then None else Some value)
            let divergence =
                match remaining with
                | [] ->
                    let why = if ended then "the recorded run had ended" else "the recording ends before it, cut short"
                    Some $"the program called '{name}' as its call {made}, but {why}"
                | call :: _ ->
                    let recorded = names |> Map.tryFind call.Import
                    let written = List.map string >> String.concat ", "
                    if recorded <> Some called then
                        let recordedName = recorded |> Option.map shownName |> Option.defaultValue "?"
                        Some $"the program called '{name}' as its call {made}, where the recording has '{recordedName}'"
                    else
                        // What the call reads is told first: a file's name says more than its length, an argument of its own.
                        // Ranges the arguments count may differ in number, which the arguments then tell.
                        let differing =
                            if List.length call.Inputs = List.length inputs then List.zip call.Inputs inputs |> List.tryFind (fun (recorded, read) -> recorded <> read)
                            else None
                        match differing with
                        | Some (recorded, read) -> Some $"the program called '{name}' as its call {made} with {shown read}, where the recording has {shown recorded}"
                        | None when values call.Arguments <> values args ->
                            Some $"the program called '{name}' as its call {made} with ({written args}), where the recording has ({written call.Arguments})"
                        | None when step <> 0L && call.Step <> 0L && step <> call.Step ->
                            Some $"the program called '{name}' as its call {made} at step {step}, where the recording has it at step {call.Step}"
                        | None -> None
            match divergence, remaining with
            | Some message, _ ->
                this.Diverge called message
                None
            | None, call :: rest ->
                remaining <- rest
                Some call
            | None, [] -> None

    /// The bytes of `ranges` in `memory`.
    let private bytesOf (memory: Memory) (ranges: (int * int) list) =
        ranges |> List.map (fun (start, length) -> memory.GetSpan(int64 start, length).ToArray())

    /// Defines a wrapper in `linker` for each import of `module'` of a module a recording holds (see `wraps`), recording
    /// or replaying as `mode` says, for `watch` to watch, and gives the session, which `connect` connects to the real calls once the program is
    /// instantiated.
    let define (linker: Linker) (module': Module) (mode: RecordingMode) (watch: RecordingWatch) : Session =
        let session = Session(mode, watch)
        let known = calls ()
        for import in module'.Imports do
            match import with
            | :? FunctionImport as function' when wraps import.ModuleName ->
                let called = import.ModuleName, import.Name
                let call = known.[called]
                let parameters = List.ofSeq function'.Parameters
                let results = List.ofSeq function'.Results
                linker.DefineFunction(
                    import.ModuleName,
                    import.Name,
                    Function.UntypedCallbackDelegate(fun caller arguments answers ->
                        let args = Array.zeroCreate arguments.Length
                        for index in 0 .. arguments.Length - 1 do
                            args.[index] <- if parameters.[index] = ValueKind.Int64 then arguments.[index].AsInt64() else int64 (arguments.[index].AsInt32())
                        let memory = caller.GetMemory "memory"
                        let inputs = bytesOf memory (call.Reads memory args [])
                        // The call made, and written to `writer` as made.
                        let recording (writer: BinaryWriter) =
                            let given = session.Call called args parameters
                            let outputs =
                                call.Writes
                                |> List.collect (fun written -> written.Ranges memory args given)
                                |> List.map (fun (start, length) -> start, memory.GetSpan(int64 start, length).ToArray())
                            call.After memory args given
                            let made = { Strand = 0; Import = 0; Step = session.Step; Arguments = List.ofArray args; Inputs = inputs; Results = given; Outputs = outputs }
                            session.Record writer called made
                            session.Called called made
                            given
                        // The call made for real by a replay gone live, and written down if the replay records its run.
                        let live () =
                            match watch.RecordsTo with
                            | Some writer -> recording writer
                            | None -> session.Call called args parameters
                        let given =
                            match mode with
                            | Recording writer -> recording writer
                            | Replaying _ when watch.WritesUnchecked && call.Echoed && call.Replayed args -> session.Call called args parameters
                            // A replay gone live makes each call for real.
                            | Replaying _ when session.Live -> live ()
                            | Replaying _ ->
                                let next = session.Next called call.Pointers (List.ofArray args) inputs session.Step
                                // Gone live at this call.
                                if next.IsNone then live () else
                                let recorded = next.Value
                                session.Called called recorded
                                if call.Replayed args && (not call.Echoed || watch.Echoes()) then session.Call called args parameters |> ignore
                                // Each part where this run's arguments put it, which another build may put elsewhere, the
                                // parts before it written: so `fd_read` writes its count before the buffers it says.
                                let mutable outputs = recorded.Outputs
                                let mutable misfit = None
                                for written in call.Writes do
                                    for start, length in written.Ranges memory args recorded.Results do
                                        match misfit, outputs with
                                        | Some _, _ -> ()
                                        | None, (_, bytes) :: rest when bytes.Length = length ->
                                            let span = memory.GetSpan(int64 start, length)
                                            bytes.AsSpan().CopyTo span
                                            // Addresses into a buffer move with it.
                                            written.MovedWith |> Option.iter (fun pointer ->
                                                let moved = int (args.[pointer] - recorded.Arguments.[pointer])
                                                for offset in 0 .. 4 .. length - 4 do
                                                    memory.WriteInt32(int64 (start + offset), memory.ReadInt32(int64 (start + offset)) + moved))
                                            outputs <- rest
                                        | None, (_, bytes) :: _ ->
                                            misfit <- Some $"the program called '{shownName called}' as its call {session.Made} to write {length} bytes, where the recording wrote {bytes.Length}"
                                        | None, [] ->
                                            misfit <- Some $"the program called '{shownName called}' as its call {session.Made} to write more than the recording wrote"
                                match misfit with
                                // Gone live, the call is made, and writes over what the recording's wrote.
                                | Some message ->
                                    session.Diverge called message
                                    live ()
                                | None ->
                                    call.After memory args recorded.Results
                                    session.Answer()
                                    watch.RecordsTo |> Option.iter (fun writer -> session.Record writer called recorded)
                                    recorded.Results
                        let mutable index = 0
                        for value in given do
                            answers.[index] <- if results.[index] = ValueKind.Int64 then ValueBox.op_Implicit(value: int64) else ValueBox.op_Implicit(int value)
                            index <- index + 1),
                    parameters,
                    results
                )
            | _ -> ()
        session

    /// Connects `session` to the real calls, WASI and the runtime's own, defined in `store`, through a trampoline that
    /// writes into the memory of `instance`, the program's, which imports each call `module'` does; those of a module
    /// only the caller defines, the cache's `nanyx:memorycache` and a served program's `nanyx:serve` and `nanyx:keyvalue`, `defineOwn` defines in the
    /// trampoline's linker. The run's TCP connections are `connections`.
    let connect
        (engine: Engine)
        (store: Store)
        (module': Module)
        (instance: Instance)
        (connections: TcpImport.Connections)
        (defineOwn: Linker -> unit)
        (session: Session)
        =
        let imported =
            module'.Imports
            |> Seq.choose (fun import ->
                match import with
                | :? FunctionImport as function' when wraps import.ModuleName ->
                    Some ((import.ModuleName, import.Name), List.ofSeq function'.Parameters, List.ofSeq function'.Results)
                | _ -> None)
            |> List.ofSeq
        use linker = new Linker(engine)
        linker.DefineWasi()
        let waits = AsyncImport.Waits()
        AsyncImport.define linker waits
        HttpImport.define linker waits
        TcpImport.define linker waits connections
        defineOwn linker
        linker.Define("program", "memory", instance.GetMemory "memory")
        use trampolineModule = Module.FromText(engine, trampolineModuleName, trampoline imported)
        let trampolineInstance = linker.Instantiate(store, trampolineModule)
        session.Forward <-
            ((divergeName, trampolineInstance.GetFunction divergeName)
             :: (imported |> List.map (fun (call, _, _) -> exportName call, trampolineInstance.GetFunction(exportName call))) |> dict |> Dictionary
             :> IReadOnlyDictionary<_, _>)
