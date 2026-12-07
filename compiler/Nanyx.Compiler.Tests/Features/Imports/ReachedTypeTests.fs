/// A type an imported function's type names that its module doesn't export, as one it imports itself or a private one of
/// its own, reaches the importer through the function: a definition derived for it there, as the `ToString` that
/// `println` requires, names it, though the importer's own code can't (#3484).
module Nanyx.Compiler.Tests.Features.ReachedTypes

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private shapes =
    normalized """export module shapes

export type Shape =
  | #circle(int)
  | #square(int)
"""

let private api =
    normalized """export module api

import shapes as shapes & (Shape)

type Hidden = #hidden(int)

export def make: int -> Shape = { n -> #circle(n) }

export def hide: int -> Hidden = { n -> #hidden(n) }
"""

/// The diagnostics compiling `main`, beside the `shapes` and `api` modules, gives: each one's code and message.
let private compiled (main: string) =
    let mutable result = []
    withTempDir (fun dir ->
        let mainPath = Path.Combine(dir, "main.nyx")
        File.WriteAllText(Path.Combine(dir, "shapes.nyx"), shapes)
        File.WriteAllText(Path.Combine(dir, "api.nyx"), api)
        File.WriteAllText(mainPath, main)
        result <- (Compiler.compileFile mainPath).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, diagnostic.Message))
    result

[<Fact>]
let ``A type an import's function gives that the import doesn't export is printed`` () =
    Assert.Empty(compiled (normalized "module main\n\nimport api as api\n\nprintln(api.make(2))\nprintln(api.hide(3))\n"))

[<Fact>]
let ``A type an import's function gives that the import doesn't export still can't be written`` () =
    let errors = compiled (normalized "module main\n\nimport api as api\n\ndef s: Shape = api.make(2)\n")
    Assert.Equal<string list>([ DiagnosticCodes.UnknownType.Code ], errors |> List.map fst)
