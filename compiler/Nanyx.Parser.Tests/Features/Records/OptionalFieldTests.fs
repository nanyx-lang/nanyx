/// A field marked optional, `repository?: string`, and an option given to one as it is, `repository? = o` (#3513).
module ParserTests.Features.OptionalFields

open Xunit
open Parser.Program
open ParserTestHelpers

[<Fact>]
let ``A field marked optional is read as an option with the default none`` () =
    match parseModuleFile "t.nyx" "type Package = (name: string, repository?: string)\n" with
    | Result.Ok [ Kind (Def (TypeDef(_, _, _, { Kind = TypeRecord [ _; TypeField("repository", false, Some fieldType, defaultValue) ] }))) ] ->
        match fieldType, defaultValue with
        | OptionalFieldSyntax.Declared { Kind = TypeName "string" } -> ()
        | other -> failwith $"Expected string, read as an option, got %A{other}"
    | other -> failwith $"Expected an optional field, got %A{other}"

[<Fact>]
let ``A field of its own in brackets may be marked optional`` () =
    match parseModuleFile "t.nyx" "type T = (x?: int)\n" with
    | Result.Ok [ Kind (Def (TypeDef(_, _, _, { Kind = TypeRecord [ TypeField("x", false, Some fieldType, defaultValue) ] }))) ] ->
        Assert.True(match fieldType, defaultValue with OptionalFieldSyntax.Declared _ -> true | _ -> false)
    | other -> failwith $"Expected an optional field, got %A{other}"

[<Fact>]
let ``The union a field is declared as is not read as one marked optional`` () =
    match parseModuleFile "t.nyx" "type T = (x: #some(int) | #none = #none)\n" with
    | Result.Ok [ Kind (Def (TypeDef(_, _, _, { Kind = TypeRecord [ TypeField("x", false, Some fieldType, defaultValue) ] }))) ] ->
        Assert.False(match fieldType, defaultValue with OptionalFieldSyntax.Declared _ -> true | _ -> false)
    | other -> failwith $"Expected a field, got %A{other}"

[<Fact>]
let ``A field marked optional can't have a default of its own`` () =
    Assert.Contains("has the default `#none` already", fst (parseErrorOf "type T = (x?: int = 3)\n"))

[<Fact>]
let ``An option given as it is is read as a call of __optional`` () =
    match parseModuleFile "t.nyx" "def p = Package(name = \"a\", repository? = r)\n" with
    | Result.Ok [ Kind (Def (ValueDef(_, _, _, { Kind = FunctionCall("Package", _, [ { Kind = RecordExpr [ NamedField("name", _); NamedField("repository", { Kind = OptionalFieldSyntax.Given (Kind (IdentifierExpr "r")) }) ] } ]) }))) ] -> ()
    | other -> failwith $"Expected an option given as it is, got %A{other}"
