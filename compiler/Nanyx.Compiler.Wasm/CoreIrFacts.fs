/// What a module needs besides its functions, worked out from the core IR it is emitted from: the tags it numbers,
/// the string literals and static closures in its data segment, the foreign functions it imports, whether `dbg` prints,
/// whether its host keeps state in memory, and whether it has debug probes.
module Transpiler.Wasm.CoreIrFacts

open System.Collections.Generic
open Transpiler.Wasm.CoreIr

type ModuleFacts =
    { /// Every tag the emitter asks the number of, sorted by name.
      Tags: string list
      /// Every string the emitter asks the data-segment offset of, in the order the functions' IR first names them.
      Strings: string list
      /// Every closure that captures nothing (see `AStaticClosure`), by its function's name and arity, in the order the
      /// functions' IR first names them.
      StaticClosures: (string * int) list
      /// Every foreign function a call is made to (see `CallImport`), in the order the functions' IR first names them.
      Imports: NyxCompiler.Extern list
      /// Whether some `dbg` prints, through `$dbg_str` or the runtime's `nanyx:debug` `dbg`.
      UsesDbgHelpers: bool
      /// Whether some value `--show-values` shows is given to the runtime's `nanyx:debug` `value` (see `ShownValues`).
      UsesShownValues: bool
      /// Whether some function `--show-values` reports entering tells the runtime's `nanyx:debug` `entered` (see
      /// `ShownValues`).
      UsesEnteredFunctions: bool
      /// Whether some function reads the address of the block the module sets aside for its host.
      UsesHostState: bool
      /// Whether some function writes a float or a `Float32` as text, which needs the scratch block the module sets aside
      /// for it (see `FloatText.scratchBytes`).
      UsesFloatText: bool
      /// Whether a function reads the table of powers of five, so that the module needs it in its data (see
      /// `PowersOfFive`).
      UsesPowersOfFive: bool
      /// Whether some function has a debug probe (see `Probe`), which imports `nanyx:debug`.
      UsesProbes: bool
      /// One more than the highest number of a coverage point some function records (see `ProbeKind.Covered`), the
      /// size of the module's coverage block; 0 for none.
      CoveragePoints: int
      /// The constant items of array literals the module lays out as data (see `ArrayData`), by the array's element
      /// type, in the order the functions' IR first names them.
      ArrayData: (IrType * Atom list) list
      /// Every array of constants laid out whole as data (see `AStaticArray`), by its element type, in the order the
      /// functions' IR first names them.
      StaticArrays: (IrType * Atom list) list
      /// Every tag made with a constant payload, which is laid out as data (see `StaticTags`), with its payload, in the
      /// order the functions' IR first names them.
      StaticTags: (string * Atom) list }

/// The facts of `functions` read through, each in the order they first name it.
let private collectIn (functions: Function list) : ModuleFacts =
    let tags = HashSet<string>()
    let strings = ResizeArray<string>()
    let staticClosures = ResizeArray<string * int>()
    let imports = ResizeArray<NyxCompiler.Extern>()
    let usesDbgHelpers = ref false
    let usesShownValues = ref false
    let usesEnteredFunctions = ref false
    let coveragePoints = ref 0
    let usesHostState = ref false
    let usesFloatText = ref false
    let usesPowersOfFive = ref false
    let usesProbes = ref false
    let arrayData = ResizeArray<IrType * Atom list>()
    let staticArrays = ResizeArray<IrType * Atom list>()
    let staticTags = ResizeArray<string * Atom>()

    // A temporary's value is emitted where the temporary is used, not where it is bound, so it is looked at there too:
    // the strings are then in the order the code uses them.
    let deferred = Dictionary<int, Expr>()

    // A hole's tags, and the texts its write pass copies from their literals (see `Interpolation.holeWrite`).
    let holeType (ty: HoleType) =
        let copied texts = texts |> List.filter Interpolation.copiesText |> List.iter (strings.Add)
        match ty with
        | HoleTag cases ->
            for name, payload in cases do
                tags.Add name |> ignore
                copied (if payload.IsSome then [ Interpolation.tagOpening name; Interpolation.tagClosing ] else [ Interpolation.tagText name ])
                if payload = Some IrBool then copied Interpolation.boolTexts
        | HoleBool -> copied Interpolation.boolTexts
        | HoleString
        | HoleInt
        | HoleSized _
        | HoleFloat -> ()

    let rec atom (a: Atom) =
        match a with
        | AString value -> strings.Add value
        | ATag name -> tags.Add name |> ignore
        | AStaticClosure(name, arity, _) -> staticClosures.Add((name, arity))
        | AStaticArray(element, values) -> staticArrays.Add((element, values))
        | AVar v when v.Kind = Temp ->
            match deferred.TryGetValue v.Id with
            | true, value ->
                deferred.Remove v.Id |> ignore
                expr value
            | _ -> ()
        | AVar _
        | AInt _
        | ASized _
        | ABool _
        | AUnit -> ()

    and pattern (p: Pattern) =
        match p with
        | PTag(name, _) ->
            tags.Add name |> ignore
            Pattern.parts p |> List.iter pattern
        | PString value -> strings.Add value
        | PGuard(_, guard) -> expr guard
        | _ -> Pattern.parts p |> List.iter pattern

    /// What `e` names itself, not counting the expressions inside it.
    and own (e: Expr) =
        match e.Kind with
        | Atom a -> atom a
        | CallRuntime(name, _, _) when name = NyxCompiler.Intrinsics.hostState -> usesHostState.Value <- true
        | CallRuntime(name, atoms, _) when name = WasmRuntime.Helpers.floatToString || name = WasmRuntime.Helpers.f32ToString ->
            usesFloatText.Value <- true
            atoms |> List.iter atom
        | CallRuntime(name, atoms, _) when name = PowersOfFive.helper ->
            usesPowersOfFive.Value <- true
            atoms |> List.iter atom
        | Prim(_, atoms)
        | Call(_, atoms)
        | MakeList atoms
        | CallRuntime(_, atoms, _)
        | MakeClosure(_, _, atoms)
        | CallClosure(_, atoms, _) -> atoms |> List.iter atom
        | CopyArrayInto(target, at, source) -> [ target; at; source ] |> List.iter atom
        | WriteArrayData(target, at, values) ->
            [ target; at ] |> List.iter atom
            match atomType target with
            | IrArray element -> arrayData.Add((element, values))
            | other -> internalError $"data written into '{IrType.show other}', which is not an array"
        | CallImport(declared, atoms) ->
            imports.Add declared
            atoms |> List.iter atom
        | MakeTag(name, payload) ->
            tags.Add name |> ignore
            atom payload
            if StaticTags.isStatic payload then staticTags.Add((name, payload))
        | MakeRecord fields -> fields |> List.iter (snd >> atom)
        | Field(record, _) -> atom record
        | Assign(_, value)
        | SetField(_, _, value) -> atom value
        | UpdateRecord(record, updates) ->
            atom record
            updates |> List.iter (snd >> atom)
        | Interpolate parts ->
            // A literal part the string copies is a string literal (see `Interpolation.textWrite`).
            parts
            |> List.iter (function
                | Hole(_, ty) -> holeType ty
                | Text text when Interpolation.copiesText text -> strings.Add text
                | Text _ -> ())
        // The file's name is passed to the runtime, and what the program writes before the value written if the runtime
        // leaves it to the program (see `CoreIrEmit`).
        | Dbg(site, text) ->
            strings.Add site.File
            // The program never writes an entry itself, so it needs neither the prefix nor `$dbg_str`.
            if site.Kind <> EnteredFunction then strings.Add site.Prefix
            atom text
            match site.Kind with
            | EnteredFunction -> usesEnteredFunctions.Value <- true
            | WrittenDbg -> usesDbgHelpers.Value <- true
            | ShownValue ->
                usesDbgHelpers.Value <- true
                usesShownValues.Value <- true
        | Crash(messages, _) ->
            strings.AddRange messages
            // What `Helpers.crashed` is given: the messages as one.
            strings.Add(String.concat "" messages)
        | CrashWith message -> atom message
        // A local's name is written beside its text, from the data segment.
        | Probe(Covered point, _) -> coveragePoints.Value <- max coveragePoints.Value (point + 1)
        | Probe(_, locals) ->
            usesProbes.Value <- true
            locals |> List.iter (fun local -> strings.Add local.Name)
        | ForEach loop -> ForLoop.sourceAtoms loop |> List.iter atom
        | If(cond, _, _) -> atom cond
        | _ -> ()

    // What the expression names itself, then the expressions inside it (see `Expr.children`), the last in tail
    // position, so that a chain as long as a function takes no stack to walk.
    and expr (e: Expr) =
        match e.Kind with
        | Let(var, value, body) when var.Kind = Temp ->
            deferred.[var.Id] <- value
            expr body
        // A pattern's strings are named in their places among its guards, so a match walks its arms' patterns itself.
        | Match(_, arms) ->
            for arm in arms do
                arm.Patterns |> List.iter pattern
                expr arm.Body
        | _ ->
            own e
            match Expr.children e with
            | [] -> ()
            | children ->
                for child in List.take (children.Length - 1) children do
                    expr child
                expr (List.last children)

    for func in functions do
        expr func.Body

    { Tags = tags |> Seq.sort |> List.ofSeq
      Strings = strings |> Seq.distinct |> List.ofSeq
      StaticClosures = staticClosures |> Seq.distinct |> List.ofSeq
      Imports = imports |> Seq.distinct |> List.ofSeq
      UsesDbgHelpers = usesDbgHelpers.Value
      UsesShownValues = usesShownValues.Value
      UsesEnteredFunctions = usesEnteredFunctions.Value
      UsesHostState = usesHostState.Value
      UsesFloatText = usesFloatText.Value
      UsesPowersOfFive = usesPowersOfFive.Value
      UsesProbes = usesProbes.Value
      CoveragePoints = coveragePoints.Value
      ArrayData = arrayData |> Seq.distinct |> List.ofSeq
      StaticArrays = staticArrays |> Seq.distinct |> List.ofSeq
      StaticTags = staticTags |> Seq.distinct |> List.ofSeq }

/// The facts of each function alone, kept with the function (see `FunctionMemo`): a build after an edit reads through
/// the functions the edit changed alone.
let private factsOf = FunctionMemo.Memo(fun (func: Function) -> collectIn [ func ])

/// The facts of a module made of `functions`: each function's, joined in the functions' order.
let collect (functions: Function list) : ModuleFacts =
    let facts: ModuleFacts list = functions |> List.map factsOf.Of
    // Each once, where it is first named.
    let joined (part: ModuleFacts -> 'item list) : 'item list = facts |> Seq.collect part |> Seq.distinct |> List.ofSeq
    { Tags = facts |> Seq.collect _.Tags |> Seq.distinct |> Seq.sort |> List.ofSeq
      Strings = joined _.Strings
      StaticClosures = joined _.StaticClosures
      Imports = joined _.Imports
      UsesDbgHelpers = facts |> List.exists _.UsesDbgHelpers
      UsesShownValues = facts |> List.exists _.UsesShownValues
      UsesEnteredFunctions = facts |> List.exists _.UsesEnteredFunctions
      UsesHostState = facts |> List.exists _.UsesHostState
      UsesFloatText = facts |> List.exists _.UsesFloatText
      UsesPowersOfFive = facts |> List.exists _.UsesPowersOfFive
      UsesProbes = facts |> List.exists _.UsesProbes
      CoveragePoints = facts |> List.fold (fun most fact -> max most fact.CoveragePoints) 0
      ArrayData = joined _.ArrayData
      StaticArrays = joined _.StaticArrays
      StaticTags = joined _.StaticTags }
