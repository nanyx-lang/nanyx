module TranspilerWasmTests.Features.Commands.Wasm

open System.IO
open Xunit
open TranspilerWasmTestHelpers

// `nanyx wasm --ir`, which only a debug build of the compiler has, as the tests are.
[<Fact>]
let ``Wasm - --ir writes the core IR of each function the program runs, beside the source`` () =
    use directory = new TempDirectory()
    let path = Path.Combine(directory.Path, "main.nyx")
    File.WriteAllText(path, "def twice = { n: int -> n * 2 }\n\nprintln(twice(21))\n")
    let outcome = nanyxWithInput "" [ "wasm"; path; "--ir" ]
    Assert.Equal(0, outcome.ExitCode)
    Assert.Contains("Core IR written", outcome.StandardOutput)
    let ir = File.ReadAllText(Path.Combine(directory.Path, "main.ir")).ReplaceLineEndings "\n"
    Assert.StartsWith("fn __nanyx_start(): unit =\n", ir)
    // `twice` is inlined into the start function, where its argument is known, so the line it prints is a literal.
    Assert.Contains("\"42\n\"", ir)
    Assert.DoesNotContain(" * 2\n", ir)
    Assert.False(File.Exists(Path.Combine(directory.Path, "main.wasm")))
