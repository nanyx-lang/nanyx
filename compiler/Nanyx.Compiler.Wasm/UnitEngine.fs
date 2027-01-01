/// The engine the backend asks (see The engine, and step N5.2, in The compiler's architecture), and its first
/// question: what a unit shows lowering.
///
/// A unit is a source module's definitions as a program holds them, with the functions lifted out of them. It is
/// given to the engine as an input, known by its check and by which of its definitions the program reaches, and what
/// the backend works out of it is an answer, kept by the engine while the unit is as it was. Nothing else keeps it:
/// the caches the passes have of their own go as the questions take their place.
///
/// An input has one value at a time, so an engine is one build's at a time. A process that builds a program again
/// and again keeps the engine of the last build for the next, which takes it for itself; a build going on beside it
/// asks an engine of its own, and a process that builds once keeps none.
module internal Transpiler.Wasm.UnitEngine

open System.Threading
open NyxCompiler
open Parser.Program
open Nanyx.Engine
open Transpiler.Wasm.CodeGenContexts
open Transpiler.Wasm.CodeGenContextParameters
open Transpiler.Wasm.CoreIrLowerInput

/// What a unit's answers are worked out with that is the whole program's and no unit's: the layouts of its contexts
/// and of its types, its type definitions, and the tables by node, of which a unit's questions read its own nodes'.
type ProgramGiven =
    { ContextLayouts: ContextLayouts
      TypeLayouts: Map<string, string list>
      TypeDefs: Map<string, TypeDefInfo>
      ExprTypes: Map<NodeId, Ty>
      AssociatedArguments: Map<NodeId, Map<string, Ty>>
      /// The lambdas lifted out of the definition of this name.
      LiftedFrom: string -> Expression list }

/// A unit as the backend is given it.
type UnitGiven =
    { /// What the unit is known by: its check, the definitions of it the program holds, and the program's layouts,
      /// each by a number of the process's until a check has a fingerprint (step N5.5).
      Stamp: string
      /// The unit's key (see `ProgramSource.Key`).
      Key: string
      /// Its definitions, in the program's order, each with the type written for it.
      Definitions: (string * TypeExpr option * Expression) list
      /// The type of each of its definitions.
      Types: Map<string, Ty>
      /// Those of its definitions that are foreign.
      Externs: Map<string, Extern>
      /// The contexts the checker found each of its functions to declare.
      Declared: Map<string, Ty list> }

/// What the unit `given` shows the units that name its definitions (see `UnitShown`): worked out from its own
/// definitions and the layouts of `program`, and from no other unit's.
let private shownBy (program: ProgramGiven) (given: UnitGiven) : UnitShown =
    let contextTypes =
        given.Definitions
        |> List.choose (fun (name, written, value) ->
            match extractContextTypes written value with
            | [] -> None
            | contexts -> Some(name, contexts))
        |> Map.ofList
    let requirements = contextMemberKeys given.Definitions program.ContextLayouts program.TypeLayouts
    { Shapes =
        given.Definitions
        |> List.map (fun (name, _, value) ->
            name, (match value.Kind with Lambda(parameters, _, _) -> FunctionOf(parameters |> List.map fst) | _ -> ValueDefinition))
        |> Map.ofList
      Types = given.Types
      ContextParameters =
        requirements
        |> Map.map (fun name _ ->
            coreIrContextParameters
                given.Definitions program.ContextLayouts contextTypes program.TypeLayouts requirements program.TypeDefs given.Types given.Declared
                program.ExprTypes program.AssociatedArguments program.LiftedFrom name)
      AssociatedContextVariables = contextTypes |> Map.map (fun _ contexts -> associatedContextVariables program.TypeDefs contexts)
      Externs = given.Externs }

/// A unit, by its key. It is told to the engine before it is asked of, and never loaded.
let private unit' =
    Input<string, UnitGiven>("Unit", Key.text, (fun given -> Fingerprint.ofText given.Stamp), fun key -> failwith $"the unit '{key}' was not given")

/// What a unit shows lowering is written as its canonical bytes, which its fingerprint is of. It is not read back:
/// the backend's engine keeps nothing on disk until step N5.5.
let private shownForm: Form<UnitShown> =
    { Bytes = fun shown -> Canonical.bytes typeof<UnitShown> (box shown)
      OfBytes = fun _ -> failwith "what a unit shows lowering is not kept on disk" }


/// Whether the engine of a build is kept for the next build of the process: on in a process that builds the same
/// program again and again (see `CodeGen.cacheBetweenBuilds`).
let mutable Enabled = false

/// What a build asks: its engine, the program as the build now asking has it, while it asks, and the program's layouts as the build
/// last given them had them, with the number they are known by, which is another once they are others.
///
/// The program is the build's and not a unit's, so no unit is given it: a unit that stands would keep the program
/// of the build that last worked it out. What of it an answer follows from, its layouts, is in the unit's stamp.
[<Sealed; AllowNullLiteral>]
type Asked() as this =
    member val Engine = Engine()
    member val Program: ProgramGiven option = None with get, set
    member val Layouts: obj = null with get, set
    member val LayoutsNumber = 0 with get, set
    /// What a unit shows lowering.
    member val Shown =
        Question<string, UnitShown>("ShownForLowering", Key.text, shownForm, fun asker key ->
            shownBy (Option.get this.Program) (asker.Read(unit', key)))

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

/// How many units' answers the engines of this process have worked out, for the tests.
let mutable ShownWorkedOut = 0

/// What each of `units` shows lowering, by its key, asked of `asked`: each unit is given as it is now, known by
/// `check`, its check's number, and those whose answer does not stand are worked out, several at once. `units` gives
/// each unit with an empty stamp, which is filled in here.
let shownOf (asked: Asked) (program: ProgramGiven) (units: (int64 * UnitGiven) list) : System.Collections.Generic.Dictionary<string, UnitShown> =
    let layouts = box (program.ContextLayouts, program.TypeLayouts, program.TypeDefs)
    if isNull asked.Layouts || not (asked.Layouts.Equals layouts) then
        asked.Layouts <- layouts
        asked.LayoutsNumber <- asked.LayoutsNumber + 1
    asked.Program <- Some program
    let engine, shown = asked.Engine, asked.Shown
    for check, given in units do
        let names = given.Definitions |> List.map (fun (name, _, _) -> name) |> String.concat "\n"
        engine.Set(unit', given.Key, { given with Stamp = $"{check}\n{asked.LayoutsNumber}\n{names}" })
    let before = engine.TimesAnswered shown.Name
    let answers = try engine.AskAll(shown, units |> List.map (fun (_, given) -> given.Key)) finally asked.Program <- None
    Interlocked.Add(&ShownWorkedOut, engine.TimesAnswered shown.Name - before) |> ignore
    let byKey = System.Collections.Generic.Dictionary<string, UnitShown>()
    units |> List.iteri (fun index (_, given) -> byKey[given.Key] <- answers[index])
    byKey
