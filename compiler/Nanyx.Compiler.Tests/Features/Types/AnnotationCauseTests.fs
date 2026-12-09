/// An annotation more general than its def's body (NYX0202) names the code that makes a variable a particular type, and
/// points at it (#2835).
module Nanyx.Compiler.Tests.Features.Types.AnnotationCause

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

/// The one diagnostic of `source`: its code, its message, and the text of each related location with its note.
let private errorOf (source: string) =
    let source = source.ReplaceLineEndings "\n"
    let diagnostic = single (Compiler.compile source)
    diagnostic.Code, diagnostic.Message, diagnostic.Related |> List.map (fun (span, note) -> textAt source span, note)

[<Fact>]
let ``A body whose result makes the variable a type names the result`` () =
    Assert.Equal(
        (DiagnosticCodes.AnnotationTooGeneral.Code,
         "The annotation of 'divide' is more general than its inferred type, where 'a' would have to be 'float', which 'x / y' makes it",
         [ "x / y", "'x / y' makes 'a' a 'float' here" ]),
        errorOf "def divide: [Num(a, fraction = float)] a, a -> a = { x, y -> x / y }\n")

[<Fact>]
let ``An argument passed to a call that makes the variable a type names the call`` () =
    Assert.Equal(
        (DiagnosticCodes.AnnotationTooGeneral.Code,
         "The annotation of 'f' is more general than its inferred type, where 'a' would have to be 'int', which 'g(x)' makes it",
         [ "g(x)", "'g(x)' makes 'a' an 'int' here" ]),
        errorOf "def g: int -> int = { n -> n }\n\ndef f: a -> a = { x -> g(x) }\n")

[<Fact>]
let ``Two variables made the same type name no code`` () =
    Assert.Equal(
        (DiagnosticCodes.AnnotationTooGeneral.Code,
         "The annotation of 'same' is more general than its inferred type, where 'b' would have to be 'a'",
         []),
        errorOf "def same: a -> b = { x -> x }\n")

[<Fact>]
let ``A cause written in another module is quoted only where it is in the module's own file`` () =
    withTempDir (fun dir ->
        File.WriteAllText(Path.Combine(dir, "shapes.nyx"), "module shapes\n\nexport def twice: int -> int = { n -> n * 2 }\n")
        let mainPath = Path.Combine(dir, "main.nyx")
        File.WriteAllText(mainPath, "module main\n\nimport shapes\n\ndef f: a -> a = { x -> twice(x) }\n")
        let result = Compiler.compileFile mainPath
        let diagnostic = Assert.Single(result.Diagnostics)
        Assert.Equal(DiagnosticCodes.AnnotationTooGeneral.Code, diagnostic.Code)
        // The call is in this file, so it is quoted; nothing from `shapes.nyx` is.
        Assert.Equal(
            "The annotation of 'f' is more general than its inferred type, where 'a' would have to be 'int', which 'twice(x)' makes it",
            diagnostic.Message)
        Assert.All(diagnostic.Related, fun (span, _) -> Assert.Equal(Path.GetFullPath mainPath, Path.GetFullPath span.File)))
