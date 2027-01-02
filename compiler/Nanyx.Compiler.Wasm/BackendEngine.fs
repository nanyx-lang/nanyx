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
      /// calls pass on (see `bodyTypesOf`).
      BodyTypes: Ty list
      Type: Ty option
      /// Its foreign declaration, if it is foreign.
      Extern: Extern option
      /// The contexts the checker found it to declare.
      Declared: Ty list option }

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
                    (lazy given.BodyTypes) name)
        else None
      AssociatedContextVariables = if contexts.IsEmpty then None else Some(associatedContextVariables layouts.TypeDefs contexts)
      Extern = given.Extern }

/// The program's layouts. There is one value of them, told to the engine before anything is asked.
let private layouts =
    Input<string, ProgramLayouts>("Layouts", Key.text, (fun layouts -> Fingerprint.ofText (string layouts.Number)), fun _ -> failwith "the program's layouts were not given")

/// A definition, by its name. It is told to the engine before it is asked of, and never loaded. Its fingerprint is
/// of what it holds, written without places and without the numbers a check hands out (see `Canonical`), so a
/// definition of a module checked again that is as it was has the fingerprint it had. It is worked out only to tell
/// that (see `Engine.SetUnread`).
let private definition =
    Input<string, DefinitionGiven>(
        "Definition", Key.text,
        (fun given -> Fingerprint.ofBytes (System.ReadOnlySpan(Canonical.bytes typeof<DefinitionGiven> (box given)))),
        fun name -> failwith $"the definition '{name}' was not given")

/// What a definition shows is written as its canonical bytes, which its fingerprint is of. It is not read back: the
/// backend's engine keeps nothing on disk yet.
let private shownForm: Form<DefinitionShown> =
    { Bytes = fun shown -> Canonical.bytes typeof<DefinitionShown> (box shown)
      OfBytes = fun _ -> failwith "what a definition shows is not kept on disk" }

/// What a definition shows the functions that name it.
let private shown =
    Question<string, DefinitionShown>("ShownForLowering", Key.text, shownForm, fun asker name ->
        shownBy (asker.Read(layouts, "")) (asker.Read(definition, name)))

/// Whether the engine of a build is kept for the next build of the process: on in a process that builds the same
/// program again and again (see `CodeGen.cacheBetweenBuilds`).
let mutable Enabled = false

/// What a build asks: its engine, and what the engine was last told, so that a build tells it only what may have
/// changed. A unit is known by its check, which is another number once its module is checked again, and each of its
/// definitions is told again then. So is a definition whose code is not the object last told: what a program holds
/// of a definition follows from more than its module's check, as from which of the program's functions are used as
/// values, which lifting reads.
[<Sealed; AllowNullLiteral>]
type Asked() =
    member val Engine = Engine()
    /// The program's layouts as the build before had them.
    member val Layouts: ProgramLayouts option = None with get, set
    /// The check each unit had when its definitions were last told, by the unit's key.
    member val Checks = Dictionary<string, int64>()
    /// The code of each definition that has been told, as it was told: its value, or null for one with none.
    member val Told = Dictionary<string, obj>()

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

/// How many definitions' answers the engines of this process have worked out, for the tests.
let mutable ShownWorkedOut = 0

/// What each definition of `units` shows, by its name, asked of `asked`. Each unit comes with its key, its check's
/// number and the names of its definitions; `given` gives a definition as it is now, and is asked for those of a
/// unit checked again, for those whose code is not the object the engine was told, and for those it has not been
/// told of. The answers that do not stand are worked out, several at once.
let shownOf
    (asked: Asked)
    (contextLayouts: ContextLayouts, typeLayouts: Map<string, string list>, typeDefs: Map<string, TypeDefInfo>)
    (units: (string * int64 * string list) list)
    (codeOf: string -> obj)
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
    for key, check, definitions in units do
        let again =
            match asked.Checks.TryGetValue key with
            | true, told -> told <> check
            | false, _ -> true
        asked.Checks[key] <- check
        for name in definitions do
            names.Add name
            let toldAs =
                match asked.Told.TryGetValue name with
                | true, code -> ValueSome code
                | false, _ -> ValueNone
            if again || toldAs.IsNone || not (obj.ReferenceEquals(toldAs.Value, codeOf name)) then
                let given = given name
                asked.Told[name] <- (match given.Code with Some(_, value) -> box value | None -> null)
                engine.SetUnread(definition, name, given)
    let before = engine.TimesAnswered shown.Name
    let answers = engine.AskAll(shown, names)
    Interlocked.Add(&ShownWorkedOut, engine.TimesAnswered shown.Name - before) |> ignore
    let byName = Dictionary<string, DefinitionShown>(names.Count)
    names |> Seq.iteri (fun index name -> byName[name] <- answers[index])
    byName
