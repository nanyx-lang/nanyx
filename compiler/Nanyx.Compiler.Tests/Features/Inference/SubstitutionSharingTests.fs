module Nanyx.Compiler.Tests.Features.Inference.SubstitutionSharing

open Xunit
open NyxCompiler

let private var (id: int) = TyVar.ordinary id None

/// A substitution that solves variable 1 to `int`.
let private solvesOne : Subst = Map.ofList [ 1, TyPrimitive "int" ]

let private record (fields: (string * Ty) list) = TyRecord(Map.ofList fields, FieldOrder.ofList fields)

[<Fact>]
let ``A substitution that changes nothing in a type gives back the type itself`` () =
    let ty =
        TyFunc(
            record [ "name", TyPrimitive "string"; "tags", TyApply("list", [ TyVar(var 2) ]) ],
            TyUnion [ TyTag("ok", Some(TyVar(var 3))); TyTag("error", None) ],
            [ TyApply("Console", []) ])
    Assert.Same(ty, Unifier.apply solvesOne ty)
    Assert.Same(ty, Unifier.applySolved solvesOne ty)

[<Fact>]
let ``A substitution that changes part of a type keeps the parts it doesn't change`` () =
    let unchanged = record [ "name", TyPrimitive "string" ]
    let ty = TyFunc(unchanged, TyApply("list", [ TyVar(var 1) ]), [])
    let applied = Unifier.applySolved solvesOne ty
    Assert.Equal(TyFunc(unchanged, TyApply("list", [ TyPrimitive "int" ]), []), applied)
    match applied with
    | TyFunc(input, _, _) -> Assert.Same(unchanged, input)
    | other -> failwith $"Expected a function, got {other}"

[<Fact>]
let ``A union a substitution changes no variable in is still spliced`` () =
    // A member there twice is there once, and a member that is an alias of a tag is the tag (see `applyResolving`).
    let ok = TyTag("ok", None)
    let twice = TyUnion [ ok; ok; TyTag("error", None) ]
    Assert.Equal(TyUnion [ ok; TyTag("error", None) ], Unifier.apply solvesOne twice)
    let aliased = TyUnion [ TyAlias("Ok", [], ok); TyTag("error", None) ]
    Assert.Equal(TyUnion [ ok; TyTag("error", None) ], Unifier.apply solvesOne aliased)

[<Fact>]
let ``A function's contexts a substitution changes no variable in are still flattened`` () =
    let console, fileSystem = TyApply("Console", []), TyApply("FileSystem", [])
    let ty = TyFunc(TyPrimitive "int", TyPrimitive "int", [ TyUnion [ console; fileSystem ]; console ])
    Assert.Equal(TyFunc(TyPrimitive "int", TyPrimitive "int", [ console; fileSystem ]), Unifier.apply solvesOne ty)
