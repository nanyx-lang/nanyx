namespace Nanyx.Runtime

open System

/// A frame of a program's stack where it stopped: the function, by the name its source gives it, and the file and line
/// of the code it was running, when the module's table of places has them, with the column there (0 for none), which a
/// crash's report names and a stack doesn't.
type Frame =
    { Name: string
      Place: (string * int) option
      Column: int }

    /// The frame as a line of a stack: `count (main.nyx:3)`, or the name alone without a place.
    override this.ToString() =
        match this.Place with
        | Some(file, line) -> $"{this.Name} ({file}:{line})"
        | None -> this.Name

/// The names a stack shows for the functions the backend names.
module FunctionNames =
    /// The name a function has in the source, from the name the backend gave it: `count`; `list_fold` for a library
    /// module's `fold`; `go` for a local `rec go` (`count$rec0_go`, see `Nanyx.MadeFunctions`); the definition's for
    /// its specialisation (`map#int`), the wrapper that makes it a value (`count$fn`) and its owning entry
    /// (`count$owned`). A def known by its one name is named as its module names it (`tested/checks:perimeter` is
    /// `perimeter`, see `Nanyx.Name`). None for a lambda (`count$lambda0`), and for a runtime helper
    /// (`__nanyx_alloc`) and the other functions the compiler makes that are no definition's, whose names start `__`,
    /// a module's among them (`tested/checks:__tests`).
    let rec source (name: string) =
        match name with
        | _ when String.IsNullOrEmpty name -> None

        | _ when Nanyx.MadeFunctions.isLambda name -> None
        | _ ->
            match Nanyx.MadeFunctions.localOf name with
            | Some local -> Some local
            | None ->
                let definition = Nanyx.Name.definitionIn (Nanyx.MadeFunctions.definitionOf name)
                if definition.StartsWith "__" then None else Some definition

    /// The name a stack shows for the function the backend named `name`: its name in the source (see `source`),
    /// `<lambda>` for a lambda and `<top level>` for a script's top-level code, which the compiler makes a def named
    /// `__script` (see `NyxCompiler.Scripts.definitionName`); none for another function the compiler made, such as a
    /// runtime helper or the start function, which runs the host, and which a stack leaves out.
    let shown (name: string) =
        match source name with
        | _ when isNull name -> None
        | _ when Nanyx.MadeFunctions.definitionOf name = "__script" && not (Nanyx.MadeFunctions.isLambda name) -> Some "<top level>"
        | Some name when name <> "" -> Some name
        | _ when Nanyx.MadeFunctions.isLambda name -> Some "<lambda>"
        | _ -> None

/// Where code was made from: for each call it was inlined through, innermost first, the function whose code it is, the
/// file, the line and the column (0 for none); the outermost has no function's name, since it is the function the code
/// is in.
type InlinedFrame = string option * string * int * int

/// Where a debug build's probe is (see `Transpiler.Wasm.CoreIrProbes`).
type ProbeKind =
    /// The start of the function the backend named so.
    | Entry of functionName: string
    /// A statement's start.
    | Statement
    /// A function's end.
    | Return
    /// Just before a call that never returns, such as `crash`'s, where the runtime always asks for the locals.
    | Crashing

/// A debug build's probe: the number the program calls the runtime with, where it is, and its place.
type Probe =
    { Id: int
      Kind: ProbeKind
      Place: InlinedFrame list }

/// The table of places a module the compiler assembled carries in its custom section `nanyx.spans` (see
/// `Transpiler.Wasm.WasmBinary.spanTableName`, which says how it is laid out): for each stretch of code, by where it
/// starts in the module, the place of the source it was made from, the module's debug probes by their numbers, and
/// the file and line each function is defined at, by its name in the module's name section.
type SpanTable =
    private
        { Starts: int array
          Places: InlinedFrame list array
          Probes: Collections.Generic.Dictionary<int, Probe>
          Definitions: Collections.Generic.Dictionary<string, string * int>
          /// The files of the standard library's, as the frames name them.
          Library: Set<string>
          /// The name each function is written by in the source, by its name in the module's name section, where they
          /// differ: `perimeter` for `shapes_perimeter`, `list.fold` for `list_fold#int`.
          Written: Map<string, string>
          /// The stretches of code of the module's hot module and their places, as `Starts` and `Places` are the
          /// module's own, where it was split in two (see `Transpiler.Wasm.HotModule`).
          Hot: (int array * InlinedFrame list array) option }

module SpanTable =
    /// The name of the custom section that holds the table.
    let sectionName = "nanyx.spans"

    /// Reads an unsigned LEB128 at `at` in `bytes`, giving it and where the next thing starts.
    let internal unsigned (bytes: byte array) (at: int) =
        let mutable value = 0UL
        let mutable shift = 0
        let mutable i = at
        let mutable going = true
        while going do
            let b = bytes.[i]
            value <- value ||| (uint64 (b &&& 0x7Fuy) <<< shift)
            shift <- shift + 7
            i <- i + 1
            going <- b &&& 0x80uy <> 0uy
        int value, i

    /// Reads a name, a length and that many bytes of UTF-8, at `at`.
    let internal name (bytes: byte array) (at: int) =
        let length, start = unsigned bytes at
        Text.Encoding.UTF8.GetString(bytes, start, length), start + length

    /// Where the contents of the custom section `named` of the module in the binary format `wasm` start, after its name,
    /// and where they end, if it has one.
    let internal customSection (named: string) (wasm: byte array) =
        // The sections follow the magic number and the version, each its id, its size and its contents.
        let rec find (at: int) =
            if at >= wasm.Length then None
            else
                let id = wasm.[at]
                let size, contents = unsigned wasm (at + 1)
                if id = 0uy && fst (name wasm contents) = named then Some(snd (name wasm contents), contents + size)
                else find (contents + size)
        find 8

    /// The name of the custom section the rest of a module split in two holds its hot module in (see
    /// `Transpiler.Wasm.WasmBinary.hotModuleName`), and the name a frame of a stack gives the hot module.
    let hotModuleName = "nanyx.hot"

    /// The hot module of the module in the binary format `wasm`, if it was split in two.
    let hotModule (wasm: byte array) : byte array option =
        customSection hotModuleName wasm |> Option.map (fun (start, finish) -> wasm.[start .. finish - 1])

    /// The stamp of the rest of the module in the binary format `wasm`, if it was split in two by a process that builds
    /// it again after each edit (see `Transpiler.Wasm.WasmBinary.restStampName`): two modules with the same stamp have
    /// the same rest.
    let restStamp (wasm: byte array) : Guid option =
        customSection "nanyx.rest" wasm
        |> Option.bind (fun (start, finish) -> if finish - start = 16 then Some(Guid(ReadOnlySpan(wasm, start, 16))) else None)

    /// The table the module in the binary format `wasm` holds itself, if it has one.
    let private readOwn (wasm: byte array) : SpanTable option =
        try
            customSection sectionName wasm
            |> Option.map (fun (start, finish) ->
                let mutable at = start
                let number () =
                    let value, next = unsigned wasm at
                    at <- next
                    value
                let strings =
                    Array.init (number ()) (fun _ ->
                        let text, next = name wasm at
                        at <- next
                        text)
                // Each frame's place: it, then the frames of the calls it was inlined through, which come before it.
                let frames = ResizeArray<InlinedFrame list>()
                for _ in 1 .. number () do
                    let functionName = number ()
                    let file = number ()
                    let line = number ()
                    let column = number ()
                    let outer = number ()
                    let frame = (if functionName = 0 then None else Some strings.[functionName - 1]), strings.[file - 1], line, column
                    frames.Add(frame :: (if outer = 0 then [] else frames.[outer - 1]))
                let mutable offset = 0
                let entries =
                    Array.init (number ()) (fun _ ->
                        offset <- offset + number ()
                        let place = number ()
                        offset, (if place = 0 then [] else frames.[place - 1]))
                    // Of two stretches that start at the same place, the second is the one that runs on.
                    |> Array.rev
                    |> Array.distinctBy fst
                    |> Array.rev
                let probes = Collections.Generic.Dictionary<int, Probe>()
                if at < finish then
                    for _ in 1 .. number () do
                        let id = number ()
                        let kind = number ()
                        let functionName = number ()
                        let place = number ()
                        let kind =
                            match kind with
                            | 1 -> Entry strings.[functionName - 1]
                            | 2 -> Statement
                            | 3 -> Return
                            | 4 -> Crashing
                            | other -> failwith $"The table of places has a probe of an unknown kind, {other}"
                        probes.[id] <- { Id = id; Kind = kind; Place = (if place = 0 then [] else frames.[place - 1]) }
                let definitions = Collections.Generic.Dictionary<string, string * int>()
                if at < finish then
                    for _ in 1 .. number () do
                        let functionName = strings.[number () - 1]
                        match frames.[number () - 1] with
                        | (_, file, line, _) :: _ -> definitions.[functionName] <- (file, line)
                        | [] -> ()
                let library =
                    if at < finish then Set.ofList [ for _ in 1 .. number () -> strings.[number () - 1] ] else Set.empty
                let written =
                    if at < finish then Map.ofList [ for _ in 1 .. number () -> let functionName = strings.[number () - 1] in functionName, strings.[number () - 1] ]
                    else Map.empty
                // A probe's entry names its function as it is written, as a stack does.
                let entryNamed (probe: Probe) =
                    match probe.Kind with
                    | Entry functionName when written.ContainsKey functionName -> { probe with Kind = Entry written.[functionName] }
                    | _ -> probe
                for id in List.ofSeq probes.Keys do
                    probes.[id] <- entryNamed probes.[id]
                { Starts = entries |> Array.map fst; Places = entries |> Array.map snd; Probes = probes; Definitions = definitions; Library = library; Written = written; Hot = None })
        with :? IndexOutOfRangeException -> None

    /// The table of the module in the binary format `wasm`, if it has one. A module split in two has one table of both
    /// modules': the probes, the definitions and the names of the hot module's beside its own, and the hot module's
    /// places apart, which `placeIn` reads.
    let read (wasm: byte array) : SpanTable option =
        match readOwn wasm, hotModule wasm |> Option.bind readOwn with
        | own, None -> own
        | own, Some hot ->
            let own =
                own
                |> Option.defaultValue
                    { Starts = [||]; Places = [||]; Probes = Collections.Generic.Dictionary(); Definitions = Collections.Generic.Dictionary(); Library = Set.empty; Written = Map.empty; Hot = None }
            for KeyValue(id, probe) in hot.Probes do
                own.Probes.[id] <- probe
            for KeyValue(functionName, place) in hot.Definitions do
                own.Definitions.[functionName] <- place
            Some
                { own with
                    Library = Set.union own.Library hot.Library
                    Written = Map.foldBack Map.add hot.Written own.Written
                    Hot = Some(hot.Starts, hot.Places) }

    /// The name the function the module's name section calls `functionName` is written by in the source, if the table
    /// has it: it has none for one whose name is its name in the source, or one the compiler made up.
    let writtenName (table: SpanTable) (functionName: string) = table.Written |> Map.tryFind functionName

    /// `named`, the name a function's name gives (see `FunctionNames`), of the function the module's name section calls
    /// `functionName`, as the source writes it, where `table` says: by the function's name, or by `named`, which a
    /// function made from a definition, as a closure's entry (`main_ignore$fn`), shares with it.
    let private written (table: SpanTable option) (functionName: string) (named: string option) =
        match table with
        | None -> named
        | Some table ->
            match table.Written |> Map.tryFind functionName with
            // A definition the compiler made up, as a test build's `__tests`, has no name to show. A doc test's def and
            // the def that runs a test with a row keep theirs, for the tests' own report to name or leave out (see
            // `Testing`).
            | Some found when found.StartsWith "__" && not (Parser.Program.DocTestSyntax.isDefinition found) && not (Parser.Program.TestCasesSyntax.isHelper found) -> None
            | Some found -> Some found
            | None -> named |> Option.map (fun name -> table.Written |> Map.tryFind name |> Option.defaultValue name)

    /// The name a stack shows for the function the module's name section calls `functionName`: as it is written in the
    /// source, if the table says (see `Written`), else as `FunctionNames.shown` gives it; none for one a stack leaves out.
    let shownName (table: SpanTable option) (functionName: string) =
        written table functionName (FunctionNames.shown functionName)

    /// The name the source gives the function the module's name section calls `functionName`, as `FunctionNames.source`
    /// does, but as it is written where the table says.
    let sourceName (table: SpanTable option) (functionName: string) =
        written table functionName (FunctionNames.source functionName)

    /// Whether `file`, as a frame names it, is a file of the standard library's.
    let isLibrary (table: SpanTable) (file: string) = table.Library.Contains file

    /// The lines of each file, as the frames name it, that a statement probe is on, by its innermost place: the lines a
    /// debugger can stop at.
    let statementLines (table: SpanTable) : Map<string, Set<int>> =
        table.Probes.Values
        |> Seq.choose (fun probe ->
            match probe.Kind, probe.Place with
            | Statement, (_, file, line, _) :: _ -> Some(file, line)
            | _ -> None)
        |> Seq.groupBy fst
        |> Seq.map (fun (file, lines) -> file, lines |> Seq.map snd |> Set.ofSeq)
        |> Map.ofSeq

    /// The probe of the number `id`, if the module has one.
    let probe (table: SpanTable) (id: int) =
        match table.Probes.TryGetValue id with
        | true, found -> Some found
        | _ -> None

    /// The file and line of the definition of the function the module's name section calls `functionName`, if the
    /// table has one: a function the compiler made up, such as a runtime helper, has none.
    let definitionOf (table: SpanTable) (functionName: string) =
        match table.Definitions.TryGetValue functionName with
        | true, found -> Some found
        | _ -> None

    /// The place of the code at `offset` among the stretches that start at `starts`, whose places are `places`: the
    /// place of the stretch it is in, empty when it has none.
    let private placeAmong (starts: int array) (places: InlinedFrame list array) (offset: int) : InlinedFrame list =
        match Array.BinarySearch(starts, offset) with
        | found when found >= 0 -> places.[found]
        // Not the start of a stretch: the complement of the index of the next one.
        | missing when ~~~missing > 0 -> places.[~~~missing - 1]
        | _ -> []

    /// The place of the code at `offset` in the module, the place of the stretch it is in: empty when it has none.
    let placeAt (table: SpanTable) (offset: int) : InlinedFrame list = placeAmong table.Starts table.Places offset

    /// The place of the code at `offset` in the module a frame of a stack names `moduleName`: the hot module of one
    /// split in two, or the module itself.
    let placeIn (table: SpanTable) (moduleName: string) (offset: int) : InlinedFrame list =
        match table.Hot with
        | Some(starts, places) when moduleName = hotModuleName -> placeAmong starts places offset
        | _ -> placeAt table offset
