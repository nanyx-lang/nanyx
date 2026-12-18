/// A default, `retries = 3`, or `?`, `timeout?`, on a lambda's parameter (#3514), which the parser keeps in the
/// parameter's annotation (see `LambdaDefaultSyntax`).
module ParserTests.Features.LambdaDefaults

open Xunit
open Parser.Program
open ParserTestHelpers

/// The parameters of the lambda that is the value of the first def `source` declares.
let private parametersOf (source: string) =
    match parseModuleFile "t.nyx" source with
    | Result.Ok (Kind (Def (ValueDef(_, _, _, { Kind = Lambda(parameters, _, _) }))) :: _) -> parameters
    | other -> failwith $"Expected a lambda, got %A{other}"

[<Fact>]
let ``A lambda's parameters may have defaults and ?, with or without their types`` () =
    match parametersOf "def connect = { url, timeout?, retries = 3, (tries: int = 1), (wait?: int) -> url }\n" with
    | [ "url", None
        "timeout", LambdaDefaultSyntax.Defaulted(None, None)
        "retries", LambdaDefaultSyntax.Defaulted(None, Some (Kind (LiteralExpr (IntLit64 3L))))
        "tries", LambdaDefaultSyntax.Defaulted(Some { Kind = TypeName "int" }, Some _)
        "wait", LambdaDefaultSyntax.Defaulted(Some { Kind = TypeName "int" }, None) ] -> ()
    | other -> failwith $"Expected the parameters with their defaults, got %A{other}"

[<Fact>]
let ``A parameter's annotation without a default is as it was`` () =
    match parametersOf "def f = { (x: int), y -> x }\n" with
    | [ "x", Some { Kind = TypeName "int" }; "y", None ] -> ()
    | other -> failwith $"Expected plain parameters, got %A{other}"