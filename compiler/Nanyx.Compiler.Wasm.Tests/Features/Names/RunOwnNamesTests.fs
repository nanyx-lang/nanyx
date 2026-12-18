/// A program's own definitions and imports named like a definition the library exports (#3221): the program's code calls
/// its own, or its import's, and the library's code and the host's keep calling the library's. An own definition that
/// shadows one of the library's is named after its module in the backend, and the program's own imports are inlined
/// under qualified names, as other packages' are (see `CheckedModule.OwnRenames`, `ModuleLinking.inlinedRenames`).
module TranspilerWasmTests.Features.Names.OwnNames

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``A script's own def named like a prelude function the host calls runs, and the host calls the prelude's`` () =
    // The console host ends with `ignore(provide(entry))`, the prelude's `ignore`.
    runSource "def ignore = { s: string -> s ++ \"!\" }\n\nprintln(ignore(\"hi\"))\n" |> assertRan "hi!\n"

[<Fact>]
let ``A prelude function that calls another keeps calling the prelude's, beside a def of the callee's name`` () =
    // The prelude's `orCrash` calls its `crash`.
    runSource "def crash = { s: string -> \"crashed: \" ++ s }\n\nprintln(#some(5) \\orCrash(\"none\"))\nprintln(crash(\"y\"))\n"
    |> assertRan "5\ncrashed: y\n"

[<Fact>]
let ``An import's function named like a prelude function is the one called, with none of the prelude's contexts`` () =
    // The prelude's `ignore` takes any value and its `memory` requires `Memory`: neither is what the program calls.
    let utils = "module utils\n\nexport def ignore: string -> string = { s -> s ++ \"?\" }\n\nexport def memory: string -> string = { s -> s ++ \"#\" }\n"
    let main = "module main\n\nimport utils\n\n@entry\ndef main = {\n  println(ignore(\"x\"))\n  println(memory(\"y\"))\n}\n"
    let ran, _ = nanyxOnPackage [ "utils.nyx", utils; "main.nyx", main ] [ "run"; "{package}" ]
    Assert.Equal("", ran.StandardError)
    Assert.Equal("x?\ny#\n", ran.StandardOutput)

[<Fact>]
let ``A module the program imports may define a name the prelude exports, and its own code calls its own`` () =
    let shapes = "module shapes\n\ndef crash = { s: string -> \"bent: \" ++ s }\n\nexport def describe: int -> string = { n -> crash(\"{n}\") }\n"
    let main = "module main\n\nimport shapes as (describe)\n\n@entry\ndef main = {\n  println(describe(3))\n  println(#some(1) \\orCrash(\"none\"))\n}\n"
    let ran, _ = nanyxOnPackage [ "shapes.nyx", shapes; "main.nyx", main ] [ "run"; "{package}" ]
    Assert.Equal("", ran.StandardError)
    Assert.Equal("bent: 3\n1\n", ran.StandardOutput)

[<Fact>]
let ``A context member named like a def of an imported module is the one its code calls`` () =
    // `effects` is inlined with its defs renamed, and the `answered` that `Random`'s member calls is the context's, which
    // `Answered` supplies, not the def of that name (#3804).
    let effects =
        """module effects

import nanyx/random as (Random)

export context Answered = (answered: string -> ())

def answered: int, int -> int = { a, b -> a + b }

export def withEffects: [Answered] ([Random] () -> int) -> int = { body ->
  use Random(
    bits = { _ ->
      answered("Random.bits() = 4")
      4
    }
  )
  body()
}

export def sum: int, int -> int = { a, b -> answered(a, b) }
"""
    let main =
        """module main

import effects as (Answered, sum, withEffects)

@entry
def main = {
  use Answered(answered = { line -> println(line) })
  println(withEffects({ bits() + 1 }))
  println(sum(1, 2))
}
"""
    let ran, _ = nanyxOnPackage [ "effects.nyx", effects; "main.nyx", main ] [ "run"; "{package}" ]
    Assert.Equal("", ran.StandardError)
    Assert.Equal("Random.bits() = 4\n5\n3\n", ran.StandardOutput.ReplaceLineEndings "\n")