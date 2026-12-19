/// `ok`, the reserved word for `#some()`: the parser reads it as `#some()` in a value, a pattern and a type.
module ParserTests.Features.OkKeyword

open Xunit
open Parser.Program
open ParserTestHelpers

[<Fact>]
let ``ok is #some() as a value`` () =
    match parseModule "def x = ok" with
    | Result.Ok [ Kind (Def (ValueDef (_, _, _, Kind (TagExpr ("some", Some (Kind UnitExpr)))))) ] -> ()
    | other -> failwith $"Expected #some(), got: {other}"

[<Fact>]
let ``ok is #some() as a type`` () =
    match parseModule "def x: ok | #failed = ok" with
    | Result.Ok [ Kind (Def (ValueDef (_, _, Some (Kind (TypeUnion [ Kind (TypeTag ("some", Some (Kind TypeUnit))); _ ])), _))) ] -> ()
    | other -> failwith $"Expected #some() in the type, got: {other}"

[<Fact>]
let ``ok is #some() as a pattern`` () =
    match parseModule "def y = match x\n  | ok -> 1\n  | _ -> 0\n" with
    | Result.Ok [ Kind (Def (ValueDef (_, _, _, Kind (Match (_, ([ Kind (TagPattern ("some", Some (Kind UnitPattern))) ], _) :: _))))) ] -> ()
    | other -> failwith $"Expected #some() as the first arm's pattern, got: {other}"

[<Fact>]
let ``ok is a reserved word`` () = Assert.Contains("ok", Keywords.reserved)
