/// Lowers a whole module to the core IR: each definition that is not generic, the start function, and the
/// specialisations and lifted functions they ask for, one at a time from a queue (see `CoreIrLower.FunctionLowering`).
module Transpiler.Wasm.CoreIrLowerModule

open NyxCompiler
open Parser.Program
open Transpiler.Wasm.Identifiers
open Transpiler.Wasm.CoreIr
open Transpiler.Wasm.CoreIrLowerTypes
open Transpiler.Wasm.CoreIrLowerSyntax
open Transpiler.Wasm.CoreIrLowerInput
open Transpiler.Wasm.LowerReads
open Transpiler.Wasm.CoreIrLowerKnown
open Transpiler.Wasm.CoreIrLowerScope
open Transpiler.Wasm.CoreIrLower

/// The most specialisations one definition has at the types it is called at: a definition that calls itself at ever
/// bigger types (polymorphic recursion) would otherwise have no end of them. A call past the cap goes through one more,
/// with its type arguments' values boxed (see `boxedInstead`), which is slower, since each call converts its arguments
/// and result; so the cap leaves room for a list function, such as `reverseOnto`, which `list.map` and `list.reverse`
/// call, to be specialised at each of the many element types a program has.
let private maxSpecialisations = 64

/// What a call that asks for the specialisation `key`, at `bindings`, one more than the cap allows, calls instead: the
/// definition's specialisation with each of its type arguments' values boxed (`IrBox`), which there is only one of,
/// through a function at the call's own types that converts its arguments and its result (`BoxedCalling`). It is the
/// boxed specialisation's key, its bindings, and its type and the call's, each with the members of the contexts the
/// definition declares, which a call passes after its values. None for a call that can't go that way: one to a
/// specialisation on known members, described types or context variables, or of a definition that isn't a function,
/// takes a tuple where the boxed specialisation takes one value, or declares a context member whose type isn't known.
let private boxedInstead (input: LowerInput) (key: SpecKey) (bindings: Map<int, Ty>) (lowering: Lowering) =
    match lowering, input.DefinitionTypes |> Table.tryFind key.Definition with
    | AsDefined, Some scheme when key.Known.IsEmpty && key.Described.IsEmpty ->
        let typeVars = freeVars scheme |> List.distinct |> List.sort
        let boxedBindings = typeVars |> List.fold (fun acc id -> acc |> Map.add id boxedTy) bindings
        let toIrType = toIrTypeIn input.ContextLayouts
        let declared = input.ContextParameters |> Table.tryFind key.Definition |> Option.map fst |> Option.defaultValue []
        let membersAt (bindings: Map<int, Ty>) =
            declared |> List.map (fun parameter -> parameter.Type |> Option.map (fun ty -> parameter.Key, toIrType (substitute bindings ty)))
        let withMembers (members: (ContextMemberKey * IrType) option list) (ty: IrType) =
            match ty with
            | IrFunction(input, output, [], canWait) when members |> List.forall Option.isSome ->
                Some(IrFunction(input, output, List.choose id members, canWait))
            | _ -> None
        let expected = toIrType (substitute bindings scheme) |> withMembers (membersAt bindings)
        let boxed = toIrType (substitute boxedBindings scheme) |> withMembers (membersAt boxedBindings)
        match expected, boxed with
        | Some(IrFunction(input, _, _, _) as expected), Some(IrFunction(boxedInput, _, _, _) as boxed) when
            key.TypeArguments.Length = typeVars.Length && (valuesOf input).Length = (valuesOf boxedInput).Length
            ->
            Some({ key with TypeArguments = typeVars |> List.map (fun _ -> IrBox) }, boxedBindings, boxed, expected)
        | _ -> None
    | _ -> None

/// A WebAssembly name for a specialisation, such as `id#int` (see `Nanyx.MadeFunctions`): its definition's name, then
/// its type arguments, then `$known` if it is specialised on known context members (see `CoreIrLowerKnown`).
let private specialisationName (key: SpecKey) =
    let specialised = sanitizeIdentifier key.Definition |> Nanyx.MadeFunctions.at (key.TypeArguments |> List.map (IrType.mangle >> sanitizeIdentifier))
    if key.Known.IsEmpty then specialised else Nanyx.MadeFunctions.known specialised

/// One function a module's lowering was asked for: what it is of, the name it was given, and where it was first asked
/// for, which is where it is reported if it can't be lowered and has no place of its own, as a `dbg`'s printer has none.
[<Sealed; AllowNullLiteral>]
type internal Asked<'T>(key: SpecKey, bindings: Map<int, Ty>, how: Lowering, name: string, requestedAt: SourceSpan option) =
    member _.Key = key
    /// At what, and how, it is lowered: as the first function to ask for it asked. Two functions may ask for one key
    /// at types that differ, where the types are written the same way in the core IR, and the first is the one lowered.
    member val Bindings = bindings with get, set
    member val How = how with get, set
    /// A number that is another once `Bindings` or `How` is (see `Ask.Agrees`).
    member val Shape = 1 with get, set
    member _.Name = name
    member _.RequestedAt = requestedAt
    /// What it lowered to, with what it was finished into; or why it could not be.
    member val Result: Result<Function * 'T, LowerFailure * SourceSpan option> = Error(Internal "not lowered yet", None) with get, set
    /// What its lowering asked for, each function once, in the order it first asked.
    member val Asks = ResizeArray<Ask<'T>>() with get, set
    /// The build that last queued it to be lowered, by its number: one queued by no build is asked for no more.
    member val Queued = 0 with get, set
    /// The build that last found it to stand as it was lowered, without reading anything again (see `Kept`).
    member val Stands = 0 with get, set
    /// Whether it is counted among its definition's functions: one asked for is, and a definition lowered as it is
    /// defined is once something asks for it.
    member val Counted = false with get, set
    /// The definitions lowered as they are defined that what it lowered to names, in order; null until they are asked
    /// for, of a module that lowers only what its start function and exports reach.
    member val Named: Asked<'T> array = null with get, set

    /// What the cache of the lowering keeps of it, if it was lowered through the cache (see `LowerCache`).
    member val Cached: LowerCache.Entry option = None with get, set

/// One function's asking for another: for which, at what and how.
and [<Sealed; AllowNullLiteral>] internal Ask<'T>(entry: Asked<'T>, bindings: Map<int, Ty>, how: Lowering) =
    // The function's `Shape` when `agreed` was worked out.
    let mutable compared = 0
    let mutable agreed = false
    member _.Entry = entry
    member _.Bindings = bindings
    member _.How = how
    /// Whether it asks for the function at what, and how, the function is lowered.
    member _.Agrees =
        if compared <> entry.Shape then
            compared <- entry.Shape
            agreed <-
                (obj.ReferenceEquals(entry.Bindings, bindings) || entry.Bindings = bindings)
                && (obj.ReferenceEquals(entry.How, how) || entry.How = how)
        agreed

/// What lowering a program keeps for the next build of it, in a process that keeps its builds (see `lowerModuleKept`):
/// every function it was asked for, with what each asked for in turn.
///
/// A build after an edit lowers again only what the edit can reach. A function lowered from a definition of a module
/// that was not checked again, none of whose imports was either, read nothing that has changed: the definition and its
/// nodes are its module's, what it read of other definitions is of modules its module imports, and what it read of the
/// program as a whole is compared (`Program`). So it stands, and nothing it read is read again. A function made for a
/// type, or of a generic definition at a type, stands when one that stands is the first to ask for it, and asks for it
/// as it is lowered (see `Ask.Agrees`), since everything it is made from is then in reach of that one's module. The
/// rest, the functions of the modules checked again and of those that import them, and what they are the first to ask
/// for, are lowered as a whole build lowers them: from the cache where what they read is as it was (see `LowerCache`),
/// and afresh otherwise.
///
/// The functions are gone through in the order a whole build lowers them, so that they come out in the order it
/// gives them, and each is lowered as the first to ask for it in that order asks. Where the order decides more than
/// that, the build is not lowered this way: a name made unlike another by a number, a definition with as many
/// specialisations as it may have, a type numbered for a `Type` value.
type internal Kept<'T> =
    { Names: System.Collections.Generic.Dictionary<SpecKey, Asked<'T>>
      /// The names taken: each definition's, and each made for a specialisation.
      Taken: System.Collections.Generic.HashSet<string>
      /// How many functions each definition has been asked for at.
      Counts: System.Collections.Generic.Dictionary<string, int>
      /// The definitions asked for at more types than one may be specialised at: which of their specialisations are
      /// past the cap follows the order they were asked for in.
      Capped: System.Collections.Generic.HashSet<string>
      /// The names a specialisation's name was made from with a number after it, as another had the name: which of
      /// them has the number follows the order they were asked for in.
      Numbered: System.Collections.Generic.HashSet<string>
      Definitions: (string * Expression) list
      DefinitionsByName: Map<string, Expression>
      /// Whether each definition a build has asked it of is lowered as it is defined (see `lowersAsDefined`).
      AsDefined: System.Collections.Generic.Dictionary<string, bool>
      /// Each definition's name, by the name it is written by in WebAssembly text.
      BySanitized: Lazy<System.Collections.Generic.IDictionary<string, string>>
      /// The check of each source module the program was gathered from, by its key (see `ProgramSource`).
      Checks: System.Collections.Generic.Dictionary<string, int64>
      /// What lowering reads of the program as a whole.
      Program: obj
      /// The number of the build that kept this.
      Build: int }

/// How many functions the builds of this process took as they stood, and how many they lowered again beside them, from
/// the cache or afresh, for the tests.
let mutable Stood = 0
let mutable LoweredAgain = 0

/// A build that can't be lowered from what was kept, and why: it is lowered whole.
exception private Abandoned of string

/// A function lowered ahead of its turn (see `lowering`): at what, how and under what name, what it lowered to, and
/// each function its lowering asked for, in order, with where it asked and the name it took the function to have.
type private Ahead =
    { Bindings: Map<int, Ty>
      How: Lowering
      Name: string
      Function: Function
      Requests: (SpecKey * Map<int, Ty> * Lowering * SourceSpan option * string) array }

/// Whether a build that keeps nothing lowers its functions ahead of their turn, several at once: off only for a test
/// that compares the two ways.
let mutable internal Apart = true

/// How many functions were taken as they were lowered ahead of their turn, and how many lowered ahead were not, for
/// the tests.
let mutable internal TakenAhead = 0
let mutable internal NotTaken = 0

/// The fewest definitions worth starting threads for.
let private fewestApart = 64

/// Lowers the start function, the definitions that are not generic, and the specialisations and lifted functions they
/// need, and runs `finish` over each function, which may fail (the backend runs nothing: it emits each function once,
/// after the passes that optimise it, in `CodeGen`). A generic definition exists only as
/// its specialisations. In a module with a start function or exports, a definition is lowered only where they reach it,
/// through the functions `named` gives each function to name. What cannot be lowered or finished is in `Failures`,
/// where it is written as far as is known.
///
/// With `kept`, what the last build of the program kept, only what an edit can reach is lowered again (see `Kept`);
/// `sources` are the modules the program was gathered from and `program` what lowering reads of it as a whole. Gives
/// what the next build is to be given too, if the build is one that can be lowered so.
let private lowering
    (kept: Kept<'T> option)
    (sources: ProgramSource list)
    (seeds: string list)
    (program: obj)
    (input: LowerInput)
    (named: Function -> string list)
    (finish: Function -> 'T)
    : Lowered<'T> * Kept<'T> option =
    let build = match kept with Some kept -> kept.Build + 1 | None -> 1
    // A module with a start function or exports runs only what they reach (see `CoreIrReach.reachedFrom`), so any other
    // definition is lowered once a function lowered names it; one without either keeps every definition.
    let reachesOnly = not (input.TopLevel.IsEmpty && input.Exported.IsEmpty)
    // Whether a definition is of a module an edit can reach: one checked again, or that imports one that was, however
    // far, and the root's own, which every build makes anew. A function that is no definition's is of none.
    let reached: string -> bool =
        match kept with
        | None -> fun _ -> true
        | Some kept ->
            if not (sameAnswer kept.Program program) then raise (Abandoned "what lowering reads of the whole program")
            let moduleOf = System.Collections.Generic.Dictionary<string, string>()
            for source in sources do
                for name in source.Definitions do
                    moduleOf.[name] <- source.Key
            let touched = System.Collections.Generic.HashSet<string>()
            for source in sources do
                match kept.Checks.TryGetValue source.Key with
                | true, check when check = source.Check -> ()
                | _ -> touched.Add source.Key |> ignore
            let mutable grew = true
            while grew do
                grew <- false
                for source in sources do
                    if not (touched.Contains source.Key) && source.Imports |> List.exists touched.Contains then
                        touched.Add source.Key |> ignore
                        grew <- true
            fun definition ->
                match moduleOf.TryGetValue definition with
                | true, source -> touched.Contains source
                | false, _ ->
                    // A function lifted out of a definition, or wrapped around it, is its definition's module's.
                    let owner = Nanyx.MadeFunctions.definitionOf definition
                    match moduleOf.TryGetValue owner with
                    | true, source -> touched.Contains source
                    | false, _ -> kept.DefinitionsByName.ContainsKey definition || kept.DefinitionsByName.ContainsKey owner
    let definitions =
        match kept with
        | None -> input.Definitions |> Map.ofList
        | Some kept ->
            if input.Definitions.Length <> kept.Definitions.Length then raise (Abandoned "another number of definitions")
            // The definitions an edit can't reach are the objects they were, and are taken as they were kept.
            (kept.DefinitionsByName, input.Definitions, kept.Definitions)
            |||> List.fold2 (fun byName (name, expr) (was, before) ->
                if not (System.String.Equals(name, was)) then raise (Abandoned "other definitions")
                elif reached name then byName |> Map.add name expr
                elif obj.ReferenceEquals(expr, before) then byName
                else raise (Abandoned $"'{name}' is another definition, though no build checked its module again"))
    // What lowering a function reads of the definitions (see `LowerReads`).
    let definitionsRead = Table.ofMap "Definitions" definitions
    let moduleLowering = CoreIrLowerCallee.ModuleLowering(input, definitionsRead)
    // What a lowering kept in the cache read, read again (see `LowerCache`).
    let tables =
        rereads input
        |> Map.add definitionsRead.Name definitionsRead.Reread
        |> Map.add "NamedVariables" (fun name -> box (moduleLowering.NamedVariables(unbox<string> name)))
        |> Map.add "DefinitionShape" (fun name -> match moduleLowering.ShapeOf(unbox<string> name) with Some shape -> box shape | None -> null)
        |> Map.add "PrintedVariables" (fun name -> box (moduleLowering.PrintedVariables(unbox<string> name)))
        |> Map.add "TypeId" (fun read -> let ty, view = unbox<Ty * string> read in box (input.TypeIds.Of(ty, view)))
    // The code the cache's replays read anew, paired once for all of them (see `LowerReads.Pairings`).
    let pairings = Pairings()
    let names = match kept with Some kept -> kept.Names | None -> System.Collections.Generic.Dictionary<SpecKey, Asked<'T>>()
    // The definitions a function was asked for of, under any key, in a build lowered whole.
    let asked = System.Collections.Generic.HashSet<string>()
    let usedNames =
        match kept with
        | Some kept -> kept.Taken
        | None -> System.Collections.Generic.HashSet<string>(input.Definitions |> Seq.map (fst >> sanitizeIdentifier))
    let specialisationNames = NameSupply(usedNames)
    let numbered = match kept with Some kept -> kept.Numbered | None -> System.Collections.Generic.HashSet<string>()
    let pending = System.Collections.Generic.Queue<Asked<'T>>()
    let counts = match kept with Some kept -> kept.Counts | None -> System.Collections.Generic.Dictionary<string, int>()
    let pastTheCap = match kept with Some kept -> kept.Capped | None -> System.Collections.Generic.HashSet<string>()
    // Every function lowered or taken as it stood, in the order a whole build lowers them.
    let order = ResizeArray<Asked<'T>>()
    // The function being lowered, which what it asks for is written down with.
    let mutable current: Asked<'T> = null
    // How many functions were taken as they stood, and how many lowered beside them.
    let stood, loweredAgain = ref 0, ref 0

    let requestSpan (entry: Asked<'T>) = if isNull entry then None else entry.RequestedAt
    // The unit a function is lowered in: its definition's, or for a function lifted out of a definition or wrapped
    // around it, that definition's; null for one that is no unit's.
    let unitOf (name: string) : string =
        match input.ShownBy name |> Option.orElseWith (fun () -> input.ShownBy(Nanyx.MadeFunctions.definitionOf name)) with
        | Some(unit, _) -> unit
        | None -> null
    // The functions lowered ahead of their turn, by key (see `lowerAhead`, below).
    let ahead = System.Collections.Concurrent.ConcurrentDictionary<SpecKey, Ahead>()

    // Queues the function `ask` asks for to be gone through, if this build hasn't yet. It is lowered as `ask` asks for
    // it, as the first to ask for a function in a whole build has it lowered. Asked for as it was lowered by a
    // function that stands, `standing`, it stands too, if it is of no definition an edit can reach: everything it was
    // made from is in reach of the module of the one that asks.
    let queue (standing: bool) (ask: Ask<'T>) =
        let entry = ask.Entry
        if entry.Queued <> build then
            entry.Queued <- build
            if kept.IsSome then
                if not ask.Agrees then
                    entry.Bindings <- ask.Bindings
                    entry.How <- ask.How
                    entry.Shape <- entry.Shape + 1
                elif standing && not (reached entry.Key.Definition) then entry.Stands <- build
            pending.Enqueue entry

    // What the function being lowered asks for, written down with it, and queued.
    let asks (entry: Asked<'T>) (bindings: Map<int, Ty>) (how: Lowering) : Asked<'T> =
        let mutable ask: Ask<'T> = null
        for made in current.Asks do
            if isNull ask && obj.ReferenceEquals(made.Entry, entry) then ask <- made
        if isNull ask then
            ask <- Ask<'T>(entry, bindings, how)
            current.Asks.Add ask
        queue false ask
        entry

    // A request past the cap goes through the boxed specialisation, which is asked for with no cap. `span` is where the
    // request was made, if known.
    let rec requestWith (capped: bool) (span: SourceSpan option) (specKey: SpecKey) (bindings: Map<int, Ty>) (lowering: Lowering) : Asked<'T> =
        match names.TryGetValue specKey with
        | true, existing when existing.Counted -> asks existing bindings lowering
        // A definition lowered as it is defined, which nothing had asked for, is counted as one asked for is.
        | found, existing ->
            let defName = specKey.Definition
            let count = match counts.TryGetValue defName with | true, n -> n | _ -> 0
            if capped && count >= maxSpecialisations then
                // Which of a definition's specialisations are past the cap follows the order they are asked for in.
                if kept.IsSome then raise (Abandoned $"'{defName}' has as many specialisations as it may")
                pastTheCap.Add defName |> ignore
                match boxedInstead input specKey bindings lowering with
                // The boxed specialisation itself, which the body of another one can ask for, is lowered as it is.
                | Some(boxedKey, boxedBindings, _, _) when boxedKey = specKey -> requestWith false span boxedKey boxedBindings AsDefined
                | Some(boxedKey, boxedBindings, boxedTy, expectedTy) ->
                    let boxed = requestWith false span boxedKey boxedBindings AsDefined
                    let through = SpecKey.plain $"__boxed_{boxed.Name}_{IrType.mangle expectedTy}" []
                    requestWith false span through Map.empty (BoxedCalling(boxed.Name, boxedTy, expectedTy))
                | None -> cannot $"more than {maxSpecialisations} specialisations of '{defName}'"
            else
                counts.[defName] <- count + 1
                asked.Add defName |> ignore
                if found then
                    existing.Counted <- true
                    asks existing bindings lowering
                else
                    // A lifted function of a definition that is not generic keeps its own name.
                    let candidate =
                        if specKey.TypeArguments.IsEmpty && specKey.Known.IsEmpty then sanitizeIdentifier defName
                        else
                            let made = specialisationName specKey
                            match kept with
                            | Some _ ->
                                // Which of two functions of one name has a number after it follows the order they are asked for in.
                                if numbered.Contains made || not (usedNames.Add made) then raise (Abandoned $"another function is named '{made}'")
                                made
                            | None ->
                                let fresh = specialisationNames.Fresh made
                                if fresh <> made then numbered.Add made |> ignore
                                fresh
                    let entry = Asked<'T>(specKey, bindings, lowering, candidate, span |> Option.orElse (requestSpan current))
                    entry.Counted <- true
                    names.[specKey] <- entry
                    asks entry bindings lowering

    let lowerOne (entry: Asked<'T>) =
        let key, subst, how, functionName = entry.Key, entry.Bindings, entry.How, entry.Name
        // Where the expression being lowered is, once the lowering is made.
        let currentSpan = ref (fun () -> None)
        // A cache of the lowering asks for the same functions again when it replays it (see `LowerCache`).
        let request (specKey: SpecKey) (bindings: Map<int, Ty>) (lowering: Lowering) =
            let span = currentSpan.Value ()
            let name = (requestWith true span specKey bindings lowering).Name
            Recording.NoteEach("Request", box (specKey, bindings, lowering, span), box name)
            name
        let rereads =
            tables
            |> Map.add "Request" (fun read ->
                let specKey, bindings, lowering, span = unbox<SpecKey * Map<int, Ty> * Lowering * SourceSpan option> read
                box (requestWith true span specKey bindings lowering).Name)
        current <- entry
        // What it reads of another unit's definitions is read from what that unit shows (see `Table.ShownBy`).
        Recording.Unit <- unitOf key.Definition
        // A lowering that stopped part way left the place it was at (see `CoreIr.Places`), which is no place of this
        // function's: what it makes outside any expression has none, whichever function was lowered before it.
        CoreIr.Places.Current <- None
        entry.Asks <- ResizeArray<Ask<'T>>()
        entry.Named <- null
        entry.Cached <- None
        loweredAgain.Value <- loweredAgain.Value + 1
        let lowering = FunctionLowering(input, definitionsRead, moduleLowering, subst, key, request)
        currentSpan.Value <- fun () -> lowering.CurrentSpan
        // The start function and `__describe` read what no table writes down, the module's top-level expressions and
        // every type numbered so far, so they are lowered afresh each time.
        let cacheKey = if LowerCache.Enabled && how <> AsStart && how <> Describing then Some(key, subst, how, functionName) else None
        // What it lowered to ahead of its turn, if it was lowered then as it is lowered now, and each function it
        // asked for then has the name it took it to have: those are asked for here, in the order it asked, which is
        // all its lowering does to the build beyond the function it gives.
        let takenAhead () =
            match ahead.TryGetValue key with
            | true, made when how <> AsStart && how <> Describing && made.Name = functionName && made.How = how && made.Bindings = subst ->
                let mutable same = true
                for specKey, bindings, lowering, span, name in made.Requests do
                    if same && (requestWith true span specKey bindings lowering).Name <> name then same <- false
                if same then
                    System.Threading.Interlocked.Increment &TakenAhead |> ignore
                    Some made.Function
                else
                    System.Threading.Interlocked.Increment &NotTaken |> ignore
                    None
            | true, _ ->
                System.Threading.Interlocked.Increment &NotTaken |> ignore
                None
            | false, _ -> None
        let lowered () =
            match cacheKey with
            | Some cacheKey ->
                let cached =
                    match LowerCache.tryReplay cacheKey (replayed pairings rereads) with
                    | Some cached -> cached
                    | None -> LowerCache.recording cacheKey (fun () -> lowering.Function how key.Definition functionName key.TypeArguments)
                entry.Cached <- Some cached
                cached.Lowered
            | None ->
                match takenAhead () with
                | Some func -> func
                | None -> lowering.Function how key.Definition functionName key.TypeArguments
        let attempt () =
            try
                let func = lowered ()
                Ok (func, finish func)
            with
            | Abandoned _ -> reraise ()
            | CannotLower reason -> Error (NotYet reason, lowering.CurrentSpan)
            | InternalError reason
            | Failure reason -> Error (Internal reason, lowering.CurrentSpan)
            | ex -> Error (Internal ex.Message, lowering.CurrentSpan)
        // A definition that holds errors deferred to run time may be what cannot be lowered because of them (a value of
        // no known type to interpolate, say): it reports them as soon as it is called instead.
        let messages =
            lazy
                (match definitions |> Map.tryFind key.Definition with
                 | Some expr when how <> AsStart -> deferredMessages expr
                 | _ -> [])
        let trapped (messages: string list) (deferred: bool) =
            let trap = FunctionLowering(input, definitionsRead, moduleLowering, subst, key, request)
            try
                let func = trap.Trap how key.Definition functionName key.TypeArguments messages deferred
                Ok (func, finish func)
            with
            | Abandoned _ -> reraise ()
            | CannotLower reason -> Error (NotYet reason, None)
            | InternalError reason
            | Failure reason -> Error (Internal reason, None)
        entry.Result <-
            // A context member nothing reads is never called: what it would call is not lowered (see `UnreadMembers`).
            if input.UnreadMembers.Contains key.Definition then
                trapped [ $"The compiler found that nothing calls the context member '{key.Definition}', but something did: report it at https://github.com/nanyx-lang/nanyx/issues" ] false
            else
            match attempt () with
            | Error _ when not messages.Value.IsEmpty -> trapped messages.Value true
            | result -> result
        current <- null
        // What can't be lowered is the whole build's to report.
        match kept, entry.Result with
        | Some _, Error _ -> raise (Abandoned $"'{key.Definition}' can't be lowered")
        | _ -> ()

    // Goes through `entry`: lowers it, or takes it as it stood, with what it asked for queued as its lowering would
    // queue it.
    let goThrough (entry: Asked<'T>) =
        order.Add entry
        if entry.Stands = build then
            stood.Value <- stood.Value + 1
            entry.Cached |> Option.iter LowerCache.used
            for ask in entry.Asks do
                queue true ask
        else lowerOne entry

    // Goes through `entry`, then the specialisations and lifted functions it asks for, and those they ask for.
    let goThroughWithRequests (entry: Asked<'T>) =
        if entry.Queued <> build then
            // A function a build before this lowered as its definition says, at no types, read nothing beyond its
            // module's reach: it stands, if no edit can reach its definition.
            if kept.IsSome && entry.Queued <> 0 && not (reached entry.Key.Definition) then
                match entry.How with
                | AsDefined when entry.Key.TypeArguments.IsEmpty && entry.Key.Known.IsEmpty && entry.Bindings.IsEmpty -> entry.Stands <- build
                | _ -> ()
            entry.Queued <- build
            goThrough entry
            while pending.Count > 0 do
                goThrough (pending.Dequeue())

    let isGeneric (name: string) =
        match input.DefinitionTypes |> Table.tryFind name with
        | Some ty -> not (freeVars ty).IsEmpty
        | None -> false

    // A function nothing asked for: the start function, a definition lowered as it is defined, `__describe`. It is
    // counted among its definition's once something does.
    let unasked (name: string) (how: Lowering) =
        let key = SpecKey.plain name []
        match names.TryGetValue key with
        | true, existing -> existing
        | false, _ ->
            let entry = Asked<'T>(key, Map.empty, how, sanitizeIdentifier name, None)
            names.[key] <- entry
            entry

    // A generic definition is only lowered at the type arguments it is used at, and a lifted function where a closure
    // over it is made: what it captures is known there. A definition that declares contexts is lowered in its own form
    // only where a call asks for it (a function value, or a caller that does not know the instance), since a caller that
    // knows the instance calls a specialisation on it instead.
    let lowersAsDefined (name: string) =
        not (input.Lifted.ContainsKey name) && not (isGeneric name) && not (input.ContextParameters.ContainsKey name)
    // Whether each definition it has been asked of is lowered as it is defined: of one an edit can't reach, as it was.
    let asDefined =
        match kept with
        | None -> System.Collections.Generic.Dictionary<string, bool>()
        | Some kept ->
            for (name, _) in input.Definitions do
                if reached name then kept.AsDefined.Remove name |> ignore
            kept.AsDefined
    let isAsDefined (name: string) =
        match asDefined.TryGetValue name with
        | true, flag -> flag
        | false, _ ->
            let flag = lowersAsDefined name
            asDefined.[name] <- flag
            flag
    let definition (name: string) = unasked name AsDefined

    // A build that keeps nothing lowers its functions ahead of their turn, several at once: each definition of
    // `seeds`, the program's own, that is lowered as it is defined, then whatever those ask for or name, and so on.
    // Each is lowered as the function that asks for it first here asks, under the name its key gives it, and what it
    // asks for is written down. Its turn comes as it always did (see `lowerOne`), where it is taken if it was lowered
    // as its turn has it, and lowered again if not: where another function asked first at other types, where a name
    // has a number, where a definition has as many specialisations as it may. So the order the functions are lowered
    // in, and all that follows from it, is what it was. No type is numbered meanwhile (see `TypeIds.Settled`): a
    // function that needs one is not lowered ahead.
    let lowerAhead () =
        let bySanitized = input.Definitions |> List.map (fun (name, _) -> sanitizeIdentifier name, name) |> dict
        let started = System.Collections.Concurrent.ConcurrentDictionary<SpecKey, bool>()
        let waiting = new System.Collections.Concurrent.BlockingCollection<SpecKey * Map<int, Ty> * Lowering * string>()
        // How many functions are waiting or being lowered: none is added once there are none.
        let left = [| 0 |]
        let add (key: SpecKey) (bindings: Map<int, Ty>) (how: Lowering) (name: string) =
            if started.TryAdd(key, true) then
                System.Threading.Interlocked.Increment &left[0] |> ignore
                waiting.Add((key, bindings, how, name))
        let nameOf (key: SpecKey) =
            if key.TypeArguments.IsEmpty && key.Known.IsEmpty then sanitizeIdentifier key.Definition else specialisationName key
        let seed (name: string) = if lowersAsDefined name then add (SpecKey.plain name []) Map.empty AsDefined (sanitizeIdentifier name)
        let lowerOneAhead (key: SpecKey, bindings: Map<int, Ty>, how: Lowering, name: string) =
            try
                // As in its turn (see `lowerOne`): the thread's last lowering may have stopped part way.
                CoreIr.Places.Current <- None
                Recording.Unit <- unitOf key.Definition
                let requests = ResizeArray()
                let currentSpan = ref (fun () -> None)
                let request (specKey: SpecKey) (asked: Map<int, Ty>) (lowering: Lowering) =
                    let given = nameOf specKey
                    let span = currentSpan.Value ()
                    requests.Add((specKey, asked, lowering, span, given))
                    add specKey asked lowering given
                    // Written down as its turn writes it (see `lowerOne`), for a lowering the cache keeps.
                    Recording.NoteEach("Request", box (specKey, asked, lowering, span), box given)
                    given
                let lowering = FunctionLowering(input, definitionsRead, moduleLowering, bindings, key, request)
                currentSpan.Value <- fun () -> lowering.CurrentSpan
                let lower () = lowering.Function how key.Definition name key.TypeArguments
                // A process that keeps its builds takes a function from the cache of the lowering in its turn, where
                // it reads what it read: so it is lowered into the cache here, with what it read, and its turn reads
                // that again, the functions it asks for among it. One the cache has is left to its turn.
                let func =
                    if not LowerCache.Enabled then lower ()
                    elif LowerCache.has (key, bindings, how, name) then raise (System.InvalidOperationException "kept already")
                    else (LowerCache.recording (key, bindings, how, name) lower).Lowered
                if not LowerCache.Enabled then
                    ahead.[key] <- { Bindings = bindings; How = how; Name = name; Function = func; Requests = requests.ToArray() }
                for named in named func do
                    match bySanitized.TryGetValue named with
                    | true, definition -> seed definition
                    | false, _ -> ()
            // What can't be lowered here is lowered, and reported, in its turn.
            with _ -> ()
        for name in seeds do
            seed name
        if left[0] > 0 then
            input.TypeIds.Settled <- true
            try
                Nanyx.LargeStack.onThreads System.Environment.ProcessorCount (fun () ->
                    for item in waiting.GetConsumingEnumerable() do
                        let _, _, how, _ = item
                        if how <> AsStart && how <> Describing then lowerOneAhead item
                        if System.Threading.Interlocked.Decrement &left[0] = 0 then waiting.CompleteAdding())
            finally
                input.TypeIds.Settled <- false
                CoreIr.Places.Current <- None
    if kept.IsNone && Apart && seeds.Length >= fewestApart && System.Environment.ProcessorCount >= 2 then
        lowerAhead ()

    if not input.TopLevel.IsEmpty then
        goThroughWithRequests (unasked startFunctionName AsStart)

    let bySanitized =
        match kept with
        | Some kept -> kept.BySanitized
        | None -> lazy (input.Definitions |> List.map (fun (name, _) -> sanitizeIdentifier name, name) |> dict)
    // The definitions lowered as they are defined that what `entry` lowered to names.
    let namedBy (entry: Asked<'T>) =
        if isNull entry.Named then
            entry.Named <-
                match entry.Result with
                | Ok (func, _) ->
                    named func
                    |> List.choose (fun name ->
                        match bySanitized.Value.TryGetValue name with
                        | true, name when isAsDefined name -> Some (definition name)
                        | _ -> None)
                    |> Array.ofList
                | Error _ -> [||]
        entry.Named
    // Lowers each definition a function lowered since the last time names, and those they name.
    let mutable scanned = 0
    let lowerNamed () =
        while scanned < order.Count do
            for entry in namedBy order.[scanned] do
                goThroughWithRequests entry
            scanned <- scanned + 1
    if not reachesOnly then
        for (name, _) in input.Definitions do
            if isAsDefined name then goThroughWithRequests (definition name)
    else
        for name in input.Exported do
            if isAsDefined name then goThroughWithRequests (definition name)
        lowerNamed ()

    // A definition may be generic only because an error left its type open. Unless it was specialised, it is lowered
    // with its type variables defaulted, so that it still exists, and reports its errors when it is called.
    let mutable defaulted = false
    let openForAnError (name: string) (expr: Expression) =
        not (input.Lifted.ContainsKey name) && isGeneric name && not (deferredMessages expr).IsEmpty
    match kept with
    | None ->
        for (name, expr) in input.Definitions do
            if not (asked.Contains name) && openForAnError name expr then
                defaulted <- true
                goThroughWithRequests (definition name)
    | Some _ ->
        // Whether such a definition was specialised is known of a build lowered whole, and of the definitions an edit
        // can reach it is asked here; of the others, where the last of their functions goes (below).
        for (name, expr) in input.Definitions do
            if reached name && openForAnError name expr then raise (Abandoned $"'{name}' is generic for an error in it")

    // The descriptions of the types the module's `Type` values stand for, once every function that numbers one is
    // lowered (see `CoreIrLowerTypeMatch`), and the definitions they name: the functions of the fields' defaults.
    if input.TypeIds.Count > 0 then
        // The types are numbered in the order their functions are lowered.
        if kept.IsSome then raise (Abandoned "a type numbered for a `Type` value")
        goThroughWithRequests (unasked CoreIrLowerTypeMatch.describeFunction Describing)
        if reachesOnly then lowerNamed ()

    // What no function asks for any more is no function of the program's.
    match kept with
    | Some _ ->
        for KeyValue(key, entry) in List.ofSeq names do
            if entry.Queued <> build then
                names.Remove key |> ignore
                if entry.Counted then
                    if pastTheCap.Contains key.Definition then raise (Abandoned $"'{key.Definition}' had as many specialisations as it may")
                    counts.[key.Definition] <- counts.[key.Definition] - 1
                    // A definition left generic by an error, none of whose functions is asked for any more, is lowered
                    // with its type variables defaulted, as a whole build finds.
                    match definitions |> Map.tryFind key.Definition with
                    | Some expr when counts.[key.Definition] = 0 && openForAnError key.Definition expr ->
                        raise (Abandoned $"'{key.Definition}' is generic for an error in it")
                    | _ -> ()
                if not (key.TypeArguments.IsEmpty && key.Known.IsEmpty) then
                    if numbered.Contains(specialisationName key) then raise (Abandoned $"a function named as '{entry.Name}' is gone")
                    usedNames.Remove entry.Name |> ignore
    | None -> ()

    let lowered =
        order
        |> Seq.choose (fun entry -> match entry.Result with Ok lowered -> Some (entry.Key, lowered) | Error _ -> None)
        |> List.ofSeq
    let isRoot (key: SpecKey) = key.TypeArguments.IsEmpty && key.Known.IsEmpty
    let failures =
        order
        |> Seq.choose (fun entry ->
            match entry.Result with
            | Error (reason, span) ->
                let definitionSpan = definitions |> Map.tryFind entry.Key.Definition |> Option.map _.Span
                Some (entry.Key.Definition, reason, span |> Option.orElse definitionSpan |> Option.orElse entry.RequestedAt)
            | Ok _ -> None)
        |> List.ofSeq
    let result =
        { Roots =
            lowered
            |> List.filter (fst >> isRoot)
            |> List.map (fun (key, lowered) -> key.Definition, lowered)
            |> Map.ofList
          Specialisations =
            lowered
            |> List.filter (fst >> isRoot >> not)
            |> List.groupBy (fun (key, _) -> key.Definition)
            |> List.map (fun (name, items) -> name, items |> List.map snd)
            |> Map.ofList
          Failures = failures }
    // A build is kept where the order its functions were lowered in decided nothing but their order.
    let keeps = failures.IsEmpty && not defaulted && input.TypeIds.Count = 0 && not sources.IsEmpty
    let checks = System.Collections.Generic.Dictionary<string, int64>()
    for source in sources do
        checks.[source.Key] <- source.Check
    System.Threading.Interlocked.Add(&Stood, stood.Value) |> ignore
    System.Threading.Interlocked.Add(&LoweredAgain, loweredAgain.Value) |> ignore
    result,
    (if keeps then
         Some
             { Names = names
               Taken = usedNames
               Counts = counts
               Capped = pastTheCap
               Numbered = numbered
               Definitions = input.Definitions
               DefinitionsByName = definitions
               AsDefined = asDefined
               BySanitized = bySanitized
               Checks = checks
               Program = program
               Build = build }
     else None)

/// Lowers a module (see `lowering`), keeping nothing for a build after it.
let lowerModule (input: LowerInput) (named: Function -> string list) (finish: Function -> 'T) : Lowered<'T> =
    fst (lowering None [] [] null input named finish)

/// What the last build lowered, for the next to take: none once a build has taken it, until that build keeps its own.
let mutable private last: Kept<unit> = Unchecked.defaultof<Kept<unit>>

/// Forgets what was kept, as a new process has nothing, for the tests.
let forget () = System.Threading.Volatile.Write(&last, Unchecked.defaultof<Kept<unit>>)

/// `lowerModule`, for a process that keeps its builds (see `LowerCache`): a build after an edit to the program lowers
/// again only what the edit can reach, from what the build before kept (see `Kept`), and lowers the whole program
/// where it can't. `sources` are the modules the program was gathered from, each with its check, and `program` is what
/// lowering reads of the program as a whole, which a build's functions stand only while it is as it was.
let lowerModuleKept (sources: ProgramSource list) (program: obj) (input: LowerInput) (named: Function -> string list) : Lowered<unit> =
    // The definitions of the program's own modules, which a build that keeps nothing lowers ahead (see `lowering`):
    // the standard library's are lowered as the program reaches them.
    let seeds () =
        sources
        |> List.filter (fun source -> not (source.Key.StartsWith(StandardLibrary.importPrefix, System.StringComparison.Ordinal)))
        |> List.collect (fun source -> List.ofSeq source.Definitions)
    if not LowerCache.Enabled then fst (lowering None [] (seeds ()) null input named ignore)
    elif sources.IsEmpty then lowerModule input named ignore
    else
        let kept =
            match System.Threading.Interlocked.Exchange(&last, Unchecked.defaultof<Kept<unit>>) with
            | kept when obj.ReferenceEquals(kept, null) -> None
            | kept -> Some kept
        let again =
            match kept with
            | Some _ -> try Some (lowering kept sources [] program input named ignore) with Abandoned _ -> None
            | None -> None
        let lowered, keeps =
            match again with
            | Some lowered -> lowered
            // What an abandoned build numbered is not what a whole build numbers.
            | None -> lowering None sources (seeds ()) program { input with TypeIds = CoreIrTypeIds.TypeIds() } named ignore
        keeps |> Option.iter (fun kept -> System.Threading.Volatile.Write(&last, kept))
        lowered