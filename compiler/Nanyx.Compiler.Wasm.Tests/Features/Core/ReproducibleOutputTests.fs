/// One program compiles to the same WebAssembly however many times it is compiled, and whatever else was compiled or
/// read before it: the names of the definitions the compiler derives are numbered within their module, not by a
/// counter the whole process shares (#3291).
module TranspilerWasmTests.Features.Core.ReproducibleOutput

open System.IO
open Xunit
open TranspilerWasmTestHelpers

/// A recursive type, whose derived `toString` and `==` are functions of their own rather than inlined.
let private trees =
    """type Tree = #leaf | #node(Tree, int, Tree)

def tree: Tree = #node(#node(#leaf, 1, #leaf), 2, #leaf)

println(tree)
println(tree == tree)
"""

[<Fact>]
let ``A program's derived definitions are named alike each time it is compiled`` () =
    let first = transpileWat (normalized trees)
    Assert.Contains("__toString_", first)
    // Something else compiled between the two, as a package read from its source before the program would be.
    transpileWat (normalized "type Other = (a: string)\nprintln(Other(a = \"x\"))\n") |> ignore
    Assert.Equal(first, transpileWat (normalized trees))

[<Fact>]
let ``A package's build names an imported module's derived definitions alike each time it is built`` () =
    use directory = new TempDirectory()
    directory.Write "app.nyxp" $"(package = (name = \"app\", version = \"0.1.0\", sources = [\"src/**/*.nyx\"]), {consoleHostEntry})\n"
    let forest =
        """module forest

export type Tree = #leaf | #node(Tree, int, Tree)

export def tree: Tree = #node(#node(#leaf, 1, #leaf), 2, #leaf)

export def show: Tree -> string = { t -> "{t}" }
"""
    directory.Write "src/forest.nyx" (normalized forest)
    directory.Write "src/main.nyx" (normalized "module main\n\nimport forest\n\n@entry\ndef main = {\n  println(show(tree))\n}\n")
    let built () =
        let outcome = nanyxIn directory.Path [ "build"; "--wat" ]
        Assert.True((outcome.ExitCode = 0), outcome.StandardError)
        File.ReadAllText(Path.Combine(directory.Path, "out", "app.wat"))
    let first = built ()
    Assert.Contains("$app/forest:__toString_1", first)
    transpileWat (normalized "type Other = (a: string)\nprintln(Other(a = \"x\"))\n") |> ignore
    Assert.Equal(first, built ())
