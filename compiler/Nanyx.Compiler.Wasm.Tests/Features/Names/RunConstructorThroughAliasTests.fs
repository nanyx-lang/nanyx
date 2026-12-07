/// A type's constructor called through an import's alias, `q.Pt(...)`, makes the type, as `Pt(...)` does (#3510, #3531).
module TranspilerWasmTests.Features.Names.RunConstructorThroughAlias

open System.IO
open Xunit
open TranspilerWasmTestHelpers

/// A module that exports a record type, and one whose constructor its module keeps.
let private shapes =
    normalized """module shapes

export type Pt = (x: int, y: int)

export type Secret = private (code: int)
"""

/// What running the script `main` printed, beside the module `shapes`.
let private runScript (main: string) =
    use directory = new TempDirectory()
    File.WriteAllText(Path.Combine(directory.Path, "shapes.nyx"), shapes)
    let mainPath = Path.Combine(directory.Path, "main.nyx")
    File.WriteAllText(mainPath, normalized main)
    runFile mainPath

[<Fact>]
let ``Run - a constructor called through an import's alias makes the type in a script`` () =
    runScript
        """import shapes as q

def r = q.Pt(x = 1, y = 2)
println(r.x)
println(q.Pt(x = 3, y = 4))
"""
    |> assertRan "1\n(x = 3, y = 4)\n"

[<Fact>]
let ``Run - a constructor called through a standard library module's alias makes the type`` () =
    let source =
        normalized """import nanyx/tcp as tcp

println(tcp.Connection(id = 1))
"""
    runSource source |> assertRan "(id = 1)\n"

[<Fact>]
let ``Run - a constructor called through an import's alias makes the type in a package`` () =
    let main =
        normalized """module main

import shapes as l

@entry
def main = {
  println(l.Pt(x = 2, y = 5))
}
"""
    let outcome, _ = nanyxOnPackage [ "shapes.nyx", shapes; "main.nyx", main ] [ "run"; "{package}" ]
    assertRan "(x = 2, y = 5)\n" outcome

[<Fact>]
let ``A private type's constructor called through an import's alias is still made only in its module`` () =
    let outcome = runScript "import shapes as q\n\nprintln(q.Secret(code = 1))\n"
    Assert.NotEqual(0, outcome.ExitCode)
    Assert.Contains("NYX0212", outcome.StandardError)
