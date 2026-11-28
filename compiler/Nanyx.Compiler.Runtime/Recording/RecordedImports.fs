namespace Nanyx.Runtime.Recording

open System
open System.Collections.Generic
open System.IO
open System.Text
open Wasmtime

/// A replay the program didn't follow: it asked for something other than what the recording holds next.
exception ReplayDiverged of message: string

/// Where a recording is written to, or read from, as a program runs.
type RecordingMode =
    /// Every import call is made, and written to `writer`.
    | Recording of writer: BinaryWriter
    /// No import call is made but those that write to the program's standard output or error, or end it: each is
    /// answered from `entries`, a recording's, once it is checked to be the call the recording holds next.
    | Replaying of entries: Entry list

/// The program's calls of WASI preview 1 recorded and replayed at the WebAssembly import boundary: each import the
/// program has of `wasi_snapshot_preview1` is defined as a wrapper. Recording, the wrapper calls the real WASI, through a
/// trampoline module that imports the program's memory and exports it as its own, since WASI writes into the memory of the
/// instance that calls it, and writes down the call's arguments, the bytes it read from memory, its results and the bytes
/// it wrote. Replaying, it checks the arguments and the bytes read against the recording's, and writes the recorded bytes
/// and results without calling WASI: so a replay reads the files, the environment, the clock and the random numbers the
/// recorded run read, whatever they are now. What the program writes to its standard output and error is written again.
module RecordedImports =
    let wasiModule = "wasi_snapshot_preview1"

    /// The modules of imports a recording doesn't hold yet: a program that has one can't be recorded.
    let unsupportedModules = set [ "nanyx:http"; "nanyx:async" ]

    /// Where a call reads from the program's memory, and writes to it, each a range of addresses as a start and a length,
    /// worked out from the call's arguments and, for what it wrote, from memory once it returned.
    type private Ranges = Memory -> int64 array -> (int * int) list

    type private WasiCall =
        { Reads: Ranges
          Writes: Ranges
          /// Whether the call is made on a replay too: one that writes to standard output or error, or ends the program.
          Replayed: int64 array -> bool }

    let private none: Ranges = fun _ _ -> []
    let private at (pointer: int) (length: int) : Ranges = fun _ args -> [ int args.[pointer], length ]
    let private sized (pointer: int) (length: int) : Ranges = fun _ args -> [ int args.[pointer], int args.[length] ]

    /// The buffers of the `count` iovecs at `vectors`, each a pointer and a length, the first `limit` bytes of them.
    let private iovecs (memory: Memory) (vectors: int) (count: int) (limit: int) =
        let mutable left = limit
        [ for index in 0 .. count - 1 do
              let pointer = memory.ReadInt32(int64 (vectors + 8 * index))
              let length = min left (memory.ReadInt32(int64 (vectors + 8 * index + 4)))
              if length > 0 then
                  left <- left - length
                  yield pointer, length ]

    /// The calls of WASI preview 1 the standard library makes, for one run: `args_get` and `environ_get` write as much as
    /// the `_sizes_get` before them said they would.
    let private wasiCalls () : Map<string, WasiCall> =
        let sizes = Dictionary<string, int * int>()
        let sizesGet (kind: string) =
            { Reads = none
              Writes =
                fun memory args ->
                    sizes.[kind] <- (memory.ReadInt32 args.[0], memory.ReadInt32 args.[1])
                    [ int args.[0], 4; int args.[1], 4 ]
              Replayed = fun _ -> false }
        let get (kind: string) =
            { Reads = none
              Writes =
                fun _ args ->
                    let count, bytes = match sizes.TryGetValue kind with | true, found -> found | _ -> 0, 0
                    [ int args.[0], 4 * count; int args.[1], bytes ]
              Replayed = fun _ -> false }
        let writes (ranges: Ranges) = { Reads = none; Writes = ranges; Replayed = fun _ -> false }
        let reads (ranges: Ranges) = { Reads = ranges; Writes = none; Replayed = fun _ -> false }
        let readInto (count: int) (vectors: int) (read: int) =
            writes (fun memory args ->
                let done' = memory.ReadInt32 args.[read]
                iovecs memory (int args.[vectors]) (int args.[count]) done' @ [ int args.[read], 4 ])
        Map.ofList
            [ "args_sizes_get", sizesGet "args"
              "args_get", get "args"
              "environ_sizes_get", sizesGet "environ"
              "environ_get", get "environ"
              "clock_time_get", writes (at 2 8)
              "random_get", writes (sized 0 1)
              "fd_write",
              { Reads = fun memory args -> iovecs memory (int args.[1]) (int args.[2]) Int32.MaxValue
                Writes = at 3 4
                Replayed = fun args -> args.[0] = 1L || args.[0] = 2L }
              "fd_read", readInto 2 1 3
              "fd_pread", readInto 2 1 4
              "fd_close", writes none
              "fd_prestat_get", writes (at 1 8)
              "fd_prestat_dir_name", writes (sized 1 2)
              "fd_filestat_get", writes (at 1 64)
              "fd_readdir", writes (fun memory args -> [ int args.[1], min (int args.[2]) (memory.ReadInt32 args.[4]); int args.[4], 4 ])
              "path_open", { Reads = sized 2 3; Writes = at 8 4; Replayed = fun _ -> false }
              "path_filestat_get", { Reads = sized 2 3; Writes = at 4 64; Replayed = fun _ -> false }
              "path_create_directory", reads (sized 1 2)
              "path_unlink_file", reads (sized 1 2)
              "proc_exit", { Reads = none; Writes = none; Replayed = fun _ -> true } ]

    /// The imports of `module'` a recording can't hold, each as `module.name`: those of `unsupportedModules`, and the
    /// calls of WASI preview 1 the standard library doesn't make.
    let unsupported (module': Module) : string list =
        let calls = wasiCalls ()
        module'.Imports
        |> Seq.filter (fun import ->
            unsupportedModules.Contains import.ModuleName || (import.ModuleName = wasiModule && not (calls.ContainsKey import.Name)))
        |> Seq.map (fun import -> $"{import.ModuleName}.{import.Name}")
        |> List.ofSeq

    let private kindText (kind: ValueKind) =
        match kind with
        | ValueKind.Int32 -> "i32"
        | ValueKind.Int64 -> "i64"
        | other -> raise (NotSupportedException $"a WASI call with a {other} parameter")

    /// The trampoline for the WASI calls `calls`, each a name and its parameters' and results' kinds: a module that
    /// imports the program's memory and each call, and exports the memory, as `memory`, and each call, as itself.
    let private trampoline (calls: (string * ValueKind list * ValueKind list) list) =
        let signature (parameters: ValueKind list) (results: ValueKind list) =
            let listed (keyword: string) (kinds: ValueKind list) =
                if kinds.IsEmpty then "" else "(" + keyword + " " + (kinds |> List.map kindText |> String.concat " ") + ")"
            listed "param" parameters + " " + listed "result" results
        let imports =
            calls
            |> List.map (fun (name, parameters, results) -> $"  (import \"{wasiModule}\" \"{name}\" (func ${name} {signature parameters results}))")
        let exports =
            calls
            |> List.map (fun (name, parameters, results) ->
                let gets = parameters |> List.mapi (fun index _ -> $"local.get {index}") |> String.concat " "
                $"  (func (export \"{name}\") {signature parameters results} {gets} call ${name})")
        [ yield "(module"
          yield "  (import \"program\" \"memory\" (memory 0))"
          yield! imports
          yield "  (export \"memory\" (memory 0))"
          yield! exports
          yield ")" ]
        |> String.concat "\n"

    /// `bytes`, as an error message shows them: as text if they are text, else by their length.
    let private shown (bytes: byte array) =
        let text = Encoding.UTF8.GetString bytes
        if bytes.Length <= 200 && text |> Seq.forall (fun c -> not (Char.IsControl c) || c = '\n' || c = '\t') then $"'{text}'"
        else $"{bytes.Length} bytes"

    /// What a recorded run is being given or answered from, and how far it has got: what `define` keeps for one run.
    type Session internal (mode: RecordingMode) =
        let ids = Dictionary<string, int>()
        let mutable remaining =
            match mode with
            | Replaying entries -> entries |> List.choose (function CallMade call -> Some call | _ -> None)
            | Recording _ -> []
        let names =
            match mode with
            | Replaying entries -> entries |> List.choose (function ImportName(id, _, name) -> Some (id, name) | _ -> None) |> Map.ofList
            | Recording _ -> Map.empty
        let ended = match mode with Replaying entries -> entries |> List.exists (function Ended _ -> true | _ -> false) | Recording _ -> false
        let mutable made = 0
        let mutable forward: IReadOnlyDictionary<string, Function> = Dictionary<string, Function>()

        member internal _.Forward with set (functions: IReadOnlyDictionary<string, Function>) = forward <- functions

        /// The calls the recording holds that the replay hasn't reached.
        member _.Remaining = remaining.Length

        /// Calls the real WASI call `name` with `args`, through the trampoline.
        member internal _.Call (name: string) (args: int64 array) (kinds: ValueKind list) : int64 list =
            let boxed = Array.map2 (fun (kind: ValueKind) (value: int64) -> if kind = ValueKind.Int64 then ValueBox.op_Implicit value else ValueBox.op_Implicit (int value)) (Array.ofList kinds) args
            match forward.[name].Invoke(ReadOnlySpan boxed) with
            | null -> []
            | :? int as value -> [ int64 value ]
            | :? int64 as value -> [ value ]
            | other -> raise (NotSupportedException $"a WASI call that gives {other}")

        /// Writes the call of `name` down, as `call`.
        member internal _.Record (writer: BinaryWriter) (name: string) (call: Call) =
            let id =
                match ids.TryGetValue name with
                | true, id -> id
                | _ ->
                    let id = ids.Count
                    ids.[name] <- id
                    RecordingFile.writeEntry writer (ImportName(id, wasiModule, name))
                    id
            RecordingFile.writeEntry writer (CallMade { call with Import = id })
            writer.Flush()

        /// The recorded call the replay is at, checked to be a call of `name` with `args` that read `inputs`.
        member internal _.Next (name: string) (args: int64 list) (inputs: byte array list) : Call =
            made <- made + 1
            match remaining with
            | [] ->
                let why = if ended then "the recorded run had ended" else "the recording ends before it, cut short"
                raise (ReplayDiverged $"the program called '{name}' as its call {made}, but {why}")
            | call :: rest ->
                let recordedName = names |> Map.tryFind call.Import |> Option.defaultValue "?"
                if recordedName <> name then
                    raise (ReplayDiverged $"the program called '{name}' as its call {made}, where the recording has '{recordedName}'")
                if call.Arguments <> args then
                    let written = List.map string >> String.concat ", "
                    raise (ReplayDiverged $"the program called '{name}' as its call {made} with ({written args}), where the recording has ({written call.Arguments})")
                match List.zip call.Inputs inputs |> List.tryFind (fun (recorded, read) -> recorded <> read) with
                | Some (recorded, read) ->
                    raise (ReplayDiverged $"the program called '{name}' as its call {made} with {shown read}, where the recording has {shown recorded}")
                | None -> ()
                remaining <- rest
                call

    /// The bytes of `ranges` in `memory`.
    let private bytesOf (memory: Memory) (ranges: (int * int) list) =
        ranges |> List.map (fun (start, length) -> memory.GetSpan(int64 start, length).ToArray())

    /// Defines a wrapper in `linker` for each import of WASI preview 1 that `module'` has, recording or replaying as `mode`
    /// says, and gives the session, which `connect` connects to the real WASI once the program is instantiated.
    let define (linker: Linker) (module': Module) (mode: RecordingMode) : Session =
        let session = Session(mode)
        let calls = wasiCalls ()
        for import in module'.Imports do
            match import with
            | :? FunctionImport as function' when import.ModuleName = wasiModule ->
                let name = import.Name
                let call = calls.[name]
                let parameters = List.ofSeq function'.Parameters
                let results = List.ofSeq function'.Results
                linker.DefineFunction(
                    wasiModule,
                    name,
                    Function.UntypedCallbackDelegate(fun caller arguments answers ->
                        let args = Array.zeroCreate arguments.Length
                        for index in 0 .. arguments.Length - 1 do
                            args.[index] <- if parameters.[index] = ValueKind.Int64 then arguments.[index].AsInt64() else int64 (arguments.[index].AsInt32())
                        let memory = caller.GetMemory "memory"
                        let inputs = bytesOf memory (call.Reads memory args)
                        let given =
                            match mode with
                            | Recording writer ->
                                let given = session.Call name args parameters
                                let outputs = if given = [ 0L ] then call.Writes memory args |> List.map (fun (start, length) -> start, memory.GetSpan(int64 start, length).ToArray()) else []
                                session.Record writer name
                                    { Strand = 0; Import = 0; Step = 0L; Arguments = List.ofArray args; Inputs = inputs; Results = given; Outputs = outputs }
                                given
                            | Replaying _ ->
                                let recorded = session.Next name (List.ofArray args) inputs
                                if call.Replayed args then session.Call name args parameters |> ignore
                                for start, bytes in recorded.Outputs do
                                    bytes.AsSpan().CopyTo(memory.GetSpan(int64 start, bytes.Length))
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

    /// Connects `session` to the real WASI, defined in `store` by `wasi`, through a trampoline that writes into the memory
    /// of `instance`, the program's, which imports each call `module'` does.
    let connect (engine: Engine) (store: Store) (module': Module) (instance: Instance) (session: Session) =
        let calls =
            module'.Imports
            |> Seq.choose (fun import ->
                match import with
                | :? FunctionImport as function' when import.ModuleName = wasiModule ->
                    Some (import.Name, List.ofSeq function'.Parameters, List.ofSeq function'.Results)
                | _ -> None)
            |> List.ofSeq
        use linker = new Linker(engine)
        linker.DefineWasi()
        linker.Define("program", "memory", instance.GetMemory "memory")
        use trampolineModule = Module.FromText(engine, "nanyx:record", trampoline calls)
        let trampolineInstance = linker.Instantiate(store, trampolineModule)
        session.Forward <- (calls |> List.map (fun (name, _, _) -> name, trampolineInstance.GetFunction name) |> dict |> Dictionary :> IReadOnlyDictionary<_, _>)
