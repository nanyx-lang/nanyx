/// A closed tag union given where a variable is expected binds the variable open to more, so that a union given for it
/// later widens it to the join of the two, in whichever order the constraints are solved (#4038). A union given for the
/// variable itself, rather than in a record or a payload, is put off to the end (see `AssignableLater`) and not joined.
module Nanyx.Compiler.Tests.Features.Inference.JoinedUnions

open Xunit
open NyxCompiler
open Parser.Program
open Nanyx.Compiler.Tests.TestSupport

let private v = TyVar (TyVar.ordinary 1 None)
let private some = TyTag("some", Some (TyPrimitive "string"))
let private someOrNone = TyUnion [ some; TyTag("none", None) ]

/// What `v` is once `first` and then `second` are solved from the start, newest first, and once they are solved the
/// other way round.
let private bothOrders (first: Ty) (second: Ty) =
    let solved (constraints: ConstraintSet) =
        Solving.unifyFresh constraints |> Result.map (fun subst -> Unifier.tyToString (Unifier.applySolved subst v))
    let given ty = (ty, v, Assignable, SourceSpan.none)
    solved [ given second; given first ], solved [ given first; given second ]

[<Fact>]
let ``Two records given for a variable widen a field's union to their join, in either order`` () =
    let record subject = TyRecord(Map.ofList [ "subject", subject ], FieldOrder [ "subject" ])
    match bothOrders (record some) (record someOrNone) with
    | Ok newerFirst, Ok olderFirst ->
        Assert.Contains("#none", newerFirst)
        Assert.Contains("#none", olderFirst)
    | other -> Assert.Fail $"Expected both orders to solve, got {other}"

[<Fact>]
let ``A lambda given the items of a list takes the wider union the def's type declares for them`` () =
    compileClean
        """type Report = (name: string, subject: #some(string) | #none)

def reports: list(int) -> list(Report) = { xs ->
  def reportOf = { x ->
    if x > 2 then #some((name = "a", subject = #some("b"))) else #skip
  }

  list.sortBy(list.filterMap(xs, reportOf), { r -> r.name })
}
"""
    |> ignore

[<Fact>]
let ``A match on a local whose union is open to a join needs no catch-all arm`` () =
    compileClean
        """def positives: list(int) -> list(int) = { xs ->
  def keyed = list.map(xs, { x -> (x, if x > 0 then #some(x) else #none) })

  list.filterMap(
    keyed
    { entry ->
      match entry.1
        | #some(k) -> #some(k)
        | #none -> #skip
    }
  )
}
"""
    |> ignore
