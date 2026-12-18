/// A question asked of a list made for it, a constraint or two in front of the module's, is solved afresh
/// (`Solving.unifyFresh`), so its answer is the same whatever this thread solved before (#3705): solved on top of the
/// module's list as it was solved lately, the constraints are taken in another order, which can give another answer.
module Nanyx.Compiler.Tests.Features.SpeculativeSolves

open System.Threading
open Xunit
open NyxCompiler
open Parser.Program

let private var id = TyVar (TyVar.ordinary id None)

/// `action` run on a thread of its own, whose solved lists are its own and start empty.
let private onNewThread (action: unit -> 'T) : 'T =
    let mutable result = Unchecked.defaultof<'T>
    let thread = Thread(fun () -> result <- action ())
    thread.Start()
    thread.Join()
    result

/// A variable a module's list binds to a function that requires `Console`, and a question that gives it a function
/// that requires none: solved newest first, the question binds the variable; on top of the module's list, the
/// module's does.
let private consoleFunction = TyFunc(TyPrimitive "unit", TyPrimitive "unit", [ TyApply("Console", []) ])
let private pureFunction = TyFunc(TyPrimitive "unit", TyPrimitive "unit", [])

let private moduleList () : ConstraintSet = [ var 1, consoleFunction, Assignable, SourceSpan.none ]

let private question (moduleList: ConstraintSet) : ConstraintSet = (pureFunction, var 1, Assignable, SourceSpan.none) :: moduleList

/// What the variable is, solving `solve` the question cold, and warm, after the module's list was solved.
let private coldAndWarm (solve: ConstraintSet -> Result<Subst, string * SourceSpan>) =
    let answer (result: Result<Subst, string * SourceSpan>) = result |> Result.map (fun subst -> Unifier.applySolved subst (var 1))
    let cold = onNewThread (fun () -> answer (solve (question (moduleList ()))))
    let warm =
        onNewThread (fun () ->
            let modules = moduleList ()
            Solving.unify modules |> ignore
            answer (solve (question modules)))
    cold, warm

[<Fact>]
let ``A question solved afresh has the same answer cold and warm`` () =
    let cold, warm = coldAndWarm Solving.unifyFresh
    Assert.Equal(cold, warm)
    Assert.Equal(Ok pureFunction, cold)

[<Fact>]
let ``The cached solve of the same question answers otherwise warm, which is why a question is solved afresh`` () =
    // Warm, the question is solved on top of the module's list, which bound the variable first. This is one of the
    // cases the cached solve can't yet tell from one where the order doesn't show; when it can, the two are the same.
    let cold, warm = coldAndWarm Solving.unify
    Assert.Equal(Ok pureFunction, cold)
    Assert.Equal(Ok consoleFunction, warm)
