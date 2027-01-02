/// The engine the backend asks (see The engine, and N5 by definition, in The compiler's architecture), and its first
/// question: what a definition shows the functions that name it.
///
/// A definition of a source module is given to the engine as an input, known by what it holds, and what the backend
/// works out of it is an answer, kept by the engine while the definition is as it was. Nothing else keeps it: the
/// caches the passes have of their own go as the questions take their place.
///
/// An input has one value at a time, so an engine is one build's at a time. A process that builds a program again
/// and again keeps the engine of the last build for the next, which takes it for itself; a build going on beside it
/// asks an engine of its own, and a process that builds once keeps none.
module internal Transpiler.Wasm.BackendEngine

open System.Collections.Generic
open System.Threading
open NyxCompiler
open Parser.Program
open Nanyx.Engine
open Transpiler.Wasm.CodeGenContexts
open Transpiler.Wasm.CodeGenContextParameters
open Transpiler.Wasm.CoreIrLowerInput

/// What a definition's answers are worked out with that is the whole program's and no definition's: the layouts of
/// its contexts and of its types, and its type definitions. They are known by a number, which is another once they
/// are others.
type ProgramLayouts =
    { Number: int
      ContextLayouts: ContextLayouts
      TypeLayouts: Map<string, string list>
      TypeDefs: Map<string, TypeDefInfo> }

/// A definition as the backend is given it: all of it that an answer is worked out from, and nothing of the build
/// that gave it, which a definition that stands would otherwise keep.
type DefinitionGiven =
    { Name: string
      /// The type written for it, and its value; none for one with no value in the program, as a foreign one has.
      Code: (TypeExpr option * Expression) option
      /// The types of the expressions of its value and of the lambdas lifted out of it, and the associated types its
      /// calls pass on (see `bodyTypesOf`), read from its module's check the first time they are asked for (see
      /// `SourceNodes`): what is read of them is read of few definitions, and a definition is part of the
      /// fingerprint of none until it is told again.
      BodyTypes: Lazy<Ty list>
      /// The same of its value alone, without the lambdas lifted out of it: what the variables it names are read from
      /// (see `ModuleLowering.NamedVariables`).
      OwnTypes: Lazy<Ty list>
      /// What it prints, as its own code says it (see `Prints`).
      Prints: Lazy<Prints>
      Type: Ty option
      /// Its foreign declaration, if it is foreign.
      Extern: Extern option
      /// The contexts the checker found it to declare.
      Declared: Ty list option }

/// What tells a definition from the one the engine was last told, without its fingerprint: the objects it is made
/// of. A definition of a module no build checked again is made of the objects it was made of, unless what the
/// program holds of it is another: its code follows from which of the program's functions are used as values, which
/// lifting reads, and whether it is foreign from what the program is built as.
[<Struct; CustomEquality; NoComparison>]
type MadeOf =
    { Value: obj
      Type: obj
      Extern: Extern option
      Declared: obj }

    override this.Equals(other) =
        match other with
        | :? MadeOf as other ->
            obj.ReferenceEquals(this.Value, other.Value)
            && obj.ReferenceEquals(this.Type, other.Type)
            && this.Extern = other.Extern
            && obj.ReferenceEquals(this.Declared, other.Declared)
        | _ -> false

    override _.GetHashCode() = 0

module MadeOf =
    let private optional (value: 'T option) : obj =
        match value with
        | Some value -> box value
        | None -> null

    let ofGiven (given: DefinitionGiven) : MadeOf =
        { Value = optional (given.Code |> Option.map snd)
          Type = optional given.Type
          Extern = given.Extern
          Declared = optional given.Declared }

/// What `given` shows the functions that name it (see `DefinitionShown`): worked out from the definition and the
/// program's layouts, and from no other definition.
let private shownBy (layouts: ProgramLayouts) (given: DefinitionGiven) : DefinitionShown =
    let name = given.Name
    let definitions = given.Code |> Option.map (fun (written, value) -> name, written, value) |> Option.toList
    let contexts = given.Code |> Option.map (fun (written, value) -> extractContextTypes written value) |> Option.defaultValue []
    let contextTypes = if contexts.IsEmpty then Map.empty else Map.ofList [ name, contexts ]
    let requirements = contextMemberKeys definitions layouts.ContextLayouts layouts.TypeLayouts
    { Shape =
        given.Code
        |> Option.map (fun (_, value) -> match value.Kind with Lambda(parameters, _, _) -> FunctionOf(parameters |> List.map fst) | _ -> ValueDefinition)
      Type = given.Type
      ContextParameters =
        if requirements.ContainsKey name then
            Some(
                coreIrContextParameters
                    definitions layouts.ContextLayouts contextTypes layouts.TypeLayouts requirements layouts.TypeDefs
                    (given.Type |> Option.map (fun ty -> Map.ofList [ name, ty ]) |> Option.defaultValue Map.empty)
                    (given.Declared |> Option.map (fun declared -> Map.ofList [ name, declared ]) |> Option.defaultValue Map.empty)
                    given.BodyTypes name)
        else None
      AssociatedContextVariables = if contexts.IsEmpty then None else Some(associatedContextVariables layouts.TypeDefs contexts)
      Extern = given.Extern }

/// The program's layouts. There is one value of them, told to the engine before anything is asked.
let private layouts =
    Input<string, ProgramLayouts>("Layouts", Key.text, (fun layouts -> Fingerprint.ofText (string layouts.Number)), fun _ -> failwith "the program's layouts were not given")

/// A definition, by its name. It is told to the engine before it is asked of, and never loaded. Its fingerprint is
/// of what it holds, written without places and without the numbers a check gives its nodes, so a definition of a
/// module checked again that is as it was has the fingerprint it had. Its type variables are written under the
/// numbers its check gave them (see `Canonical.bytesWithVariables`): what a definition shows, names and prints
/// holds those numbers, and the functions that call it bind its variables by them, so a definition numbered
/// otherwise is another, and so are its answers. The fingerprint is worked out only to tell that (see
/// `Engine.SetUnread`).
let private definition =
    Input<string, DefinitionGiven>(
        "Definition", Key.text,
        (fun given -> Fingerprint.ofBytes (System.ReadOnlySpan(Canonical.bytesWithVariables typeof<DefinitionGiven> (box given)))),
        fun name -> failwith $"the definition '{name}' was not given")

/// What a definition shows is written as its canonical bytes, which its fingerprint is of. It is not read back: the
/// backend's engine keeps nothing on disk yet.
let private shownForm: Form<DefinitionShown> =
    { Bytes = fun shown -> Canonical.bytesWithVariables typeof<DefinitionShown> (box shown)
      OfBytes = fun _ -> failwith "what a definition shows is not kept on disk" }

/// What a definition shows the functions that name it.
let private shown =
    Question<string, DefinitionShown>("ShownForLowering", Key.text, shownForm, fun asker name ->
        shownBy (asker.Read(layouts, "")) (asker.Read(definition, name)))

/// The type variables a definition names (see `ModuleLowering.NamedVariables`): those of its own nodes' types, of the
/// associated types its calls pass on, and of the members of the contexts it requires, which it shows.
let private named =
    let form: Form<Map<string, int list>> =
        { Bytes = fun named -> Canonical.bytesWithVariables typeof<Map<string, int list>> (box named)
          OfBytes = fun _ -> failwith "the variables a definition names are not kept on disk" }
    Question<string, Map<string, int list>>("NamedVariables", Key.text, form, fun asker name ->
        let given = asker.Read(definition, name)
        let memberTypes = (asker.Ask(shown, name)).ContextParameters |> Option.map fst |> Option.defaultValue [] |> List.choose _.Type
        CoreIrLowerCallee.namedVariablesIn (memberTypes @ given.OwnTypes.Value))

/// The type variables of the values a definition prints (see `ModuleLowering.PrintedVariables`): those it prints
/// itself, those the functions it makes closures over print, and those of what it gives a definition that prints.
/// A definition that calls itself through others prints what the round of them prints, so those are worked out
/// together (see Groups, in The compiler's architecture). `isDefinition` says whether a name a call names is a
/// definition the engine has been told: any other prints nothing.
let private printedWhere (isDefinition: string -> bool) : Question<string, Set<int>> =
    let form: Form<Set<int>> =
        { Bytes = fun printed -> Canonical.bytesWithVariables typeof<Set<int>> (box printed)
          OfBytes = fun _ -> failwith "the variables a definition prints are not kept on disk" }
    let question: Question<string, Set<int>> ref = ref Unchecked.defaultof<_>
    // What `prints` comes to, given what each definition it names prints.
    let printedBy (of': string -> Set<int>) (prints: Prints) : Set<int> =
        Set.unionMany
            [ yield prints.Direct
              for target in prints.Closures do
                  if isDefinition target then yield of' target
              for callee, given in prints.Calls do
                  if isDefinition callee && not (of' callee).IsEmpty then yield given ]
    let alone (asker: Asker) (name: string) =
        printedBy (fun other -> asker.Ask(question.Value, other)) (asker.Read(definition, name)).Prints.Value
    // A round of definitions: each starts as printing nothing, and is worked out again until none prints more.
    let together (asker: Asker) (names: string array) =
        let prints = names |> Array.map (fun name -> (asker.Read(definition, name)).Prints.Value)
        let found = Dictionary<string, Set<int>>()
        for name in names do found[name] <- Set.empty
        let of' (other: string) =
            match found.TryGetValue other with
            | true, printed -> printed
            | false, _ -> asker.Ask(question.Value, other)
        let mutable grew = true
        while grew do
            grew <- false
            for index in 0 .. names.Length - 1 do
                let printed = printedBy of' prints[index]
                if printed <> found[names[index]] then
                    found[names[index]] <- printed
                    grew <- true
        names |> Array.map (fun name -> found[name])
    question.Value <- Question<string, Set<int>>("PrintedVariables", Key.text, form, alone, together)
    question.Value

/// Whether the engine of a build is kept for the next build of the process: on in a process that builds the same
/// program again and again (see `CodeGen.cacheBetweenBuilds`).
let mutable Enabled = false

/// What a build asks: its engine, and what the engine was last told, so that a build tells it only what may have
/// changed. A unit is known by its check, which is another number once its module is checked again, and each of its
/// definitions is told again then. So is a definition that is not made of what the one last told was (see `MadeOf`).
[<Sealed; AllowNullLiteral>]
type Asked() =
    let told = Dictionary<string, MadeOf>()
    member val Engine = Engine()
    /// What a definition prints, asked of the definitions this engine has been told.
    member val Printed = printedWhere told.ContainsKey
    /// The program's layouts as the build before had them.
    member val Layouts: ProgramLayouts option = None with get, set
    /// The check each unit had when its definitions were last told, by the unit's key.
    member val Checks = Dictionary<string, int64>()
    /// What each definition that has been told was made of.
    member _.Told = told

/// What the last build asked, for the next to take: none once a build has taken it, until that build keeps its own.
let mutable private last: Asked = null

/// What a build asks: the last build's, which is then this build's alone, or a new one, as it is in a process that
/// keeps none.
let take () : Asked =
    if not Enabled then Asked()
    else
        match Interlocked.Exchange(&last, null) with
        | null -> Asked()
        | kept -> kept

/// Keeps what a build asked for the next build, in a process that keeps its builds.
let keep (asked: Asked) = if Enabled then Volatile.Write(&last, asked)

/// Forgets the engine kept, as a new process has none, for the tests.
let forget () = Volatile.Write(&last, null)

/// How many definitions' answers the engines of this process have worked out, and how many definitions they have
/// been told, for the tests.
let mutable ShownWorkedOut = 0
let mutable DefinitionsTold = 0

/// What each definition of `units` shows, by its name, asked of `asked`. Each unit comes with its key, its check's
/// number and the names of its definitions; `given` gives a definition as it is now, and is asked for those of a
/// unit checked again, for those `madeOf` says are made of other than what the engine was told, and for those it
/// has not been told of. The answers that do not stand are worked out, several at once.
let shownOf
    (asked: Asked)
    (contextLayouts: ContextLayouts, typeLayouts: Map<string, string list>, typeDefs: Map<string, TypeDefInfo>)
    (units: (string * int64 * string list) list)
    (madeOf: string -> MadeOf)
    (given: string -> DefinitionGiven)
    : Dictionary<string, DefinitionShown> =
    let engine = asked.Engine
    let current =
        match asked.Layouts with
        | Some before when (box (before.ContextLayouts, before.TypeLayouts, before.TypeDefs)).Equals(box (contextLayouts, typeLayouts, typeDefs)) -> before
        | before ->
            { Number = (before |> Option.map _.Number |> Option.defaultValue 0) + 1
              ContextLayouts = contextLayouts
              TypeLayouts = typeLayouts
              TypeDefs = typeDefs }
    asked.Layouts <- Some current
    engine.Set(layouts, "", current)
    let names = ResizeArray<string>()
    let toTell = ResizeArray<string>()
    for key, check, definitions in units do
        let again =
            match asked.Checks.TryGetValue key with
            | true, told -> told <> check
            | false, _ -> true
        asked.Checks[key] <- check
        for name in definitions do
            names.Add name
            let made = madeOf name
            let told =
                match asked.Told.TryGetValue name with
                | true, before -> not again && before.Equals made
                | false, _ -> false
            if not told then
                asked.Told[name] <- made
                toTell.Add name
    // Each is read from the build on a thread of its own: a build with nothing kept is told every definition.
    let told = toTell.ToArray() |> Array.Parallel.map given
    for given in told do
        engine.SetUnread(definition, given.Name, given)
    Interlocked.Add(&DefinitionsTold, told.Length) |> ignore
    let before = engine.TimesAnswered shown.Name
    let answers = engine.AskAll(shown, names)
    Interlocked.Add(&ShownWorkedOut, engine.TimesAnswered shown.Name - before) |> ignore
    let byName = Dictionary<string, DefinitionShown>(names.Count)
    names |> Seq.iteri (fun index name -> byName[name] <- answers[index])
    byName

/// The type variables the definition `name` names, asked of `asked`; none for a name the engine has not been told,
/// which is no unit's definition. It may be asked from any thread of the build whose engine it is.
let namedOf (asked: Asked) (name: string) : Map<string, int list> option =
    if asked.Told.ContainsKey name then Some(asked.Engine.Ask(named, name)) else None

/// The type variables of the values the definition `name` prints, as `namedOf` gives those it names.
let printedOf (asked: Asked) (name: string) : Set<int> option =
    if asked.Told.ContainsKey name then Some(asked.Engine.Ask(asked.Printed, name)) else None