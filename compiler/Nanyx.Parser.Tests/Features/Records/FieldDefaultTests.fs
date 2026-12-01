/// Defaults on a record type's fields, `timeout: int = 30` (#3387), and a constructor's arguments that start with a
/// spread, `Options(...o, timeout = 5)`.
module ParserTests.Features.FieldDefaults

open Xunit
open Parser.Program
open ParserTestHelpers

/// The fields of the body of the type `source` declares first.
let private fieldsOf (source: string) =
    match parseModuleFile "t.nyx" (normalized source) with
    | Result.Ok (Kind (Def (TypeDef(_, _, _, { Kind = TypeRecord fields }))) :: _) -> fields
    | other -> failwith $"Expected a record type, got %A{other}"

[<Fact>]
let ``A named field's default is read after its type`` () =
    match fieldsOf "type Options = (url: string, timeout: int = 30)\n" with
    | [ TypeField("url", false, Some _, None); TypeField("timeout", false, Some { Kind = TypeName "int" }, Some (Kind (LiteralExpr (IntLit64 30L)))) ] -> ()
    | other -> failwith $"Expected a default on timeout, got %A{other}"

[<Fact>]
let ``A field's default is read on a field of its own line`` () =
    let source =
        """type Options = (
  url: string
  tags: list(string) = []
)
"""
    match fieldsOf source with
    | [ TypeField("url", _, _, None); TypeField("tags", _, _, Some (Kind (ListExpr []))) ] -> ()
    | other -> failwith $"Expected a default on tags, got %A{other}"

[<Fact>]
let ``A positional field's default is read, for the compiler to report`` () =
    match fieldsOf "type P = (int = 0, label: string)\n" with
    | [ TypeField("0", false, Some _, Some _); TypeField("label", false, Some _, None) ] -> ()
    | other -> failwith $"Expected a default on the positional field, got %A{other}"

[<Fact>]
let ``A last positional field with a default ends the record without named fields`` () =
    match fieldsOf "type P = (string, int = 0)\n" with
    | [ TypeField("0", false, Some _, None); TypeField("1", false, Some _, Some _) ] -> ()
    | other -> failwith $"Expected two positional fields, got %A{other}"

[<Fact>]
let ``Positional fields without defaults are still a tuple type`` () =
    match parseModuleFile "t.nyx" "type P = (int, string)\n" with
    | Result.Ok [ Kind (Def (TypeDef(_, _, _, { Kind = TypeTuple [ _; _ ] }))) ] -> ()
    | other -> failwith $"Expected a tuple type, got %A{other}"

[<Fact>]
let ``A constructor's arguments that start with a spread are a record with spreads`` () =
    match parseModuleFile "t.nyx" "def s = Options(...o, timeout = 5)\n" with
    | Result.Ok [ Kind (Def (ValueDef(_, "s", None, { Kind = FunctionCall("Options", _, [ { Kind = SpreadSyntax.Call [ SpreadRecord (Kind (IdentifierExpr "o")); SpreadField("timeout", _) ] } ]) }))) ] -> ()
    | other -> failwith $"Expected a call with a spread, got %A{other}"
