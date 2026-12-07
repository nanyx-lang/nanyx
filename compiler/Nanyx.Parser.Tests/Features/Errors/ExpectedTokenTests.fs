/// What a syntax error says the parser expected: each kind of token as it is written, or in words, never as the lexer's
/// name for it (#3715).
module ExpectedTokenTests

open Xunit
open Parser.Program

/// The message of the error a parse of `source` fails with.
let private message (source: string) =
    match parseModuleWithTrivia "t.nyx" source with
    | Result.Error error -> error.Message
    | Result.Ok parsed -> failwith $"Expected a parse error, got %A{parsed.Items}"

[<Fact>]
let ``A trailing comma in a record type names the attribute and the spread as they are written`` () =
    let source = "type Config = (\n  port: int,\n)\n"
    let said = message source
    Assert.Equal("Expected `@` or `...`", said)
