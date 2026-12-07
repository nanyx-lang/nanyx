/// A type whose field is declared at a dimension alone, `timeout: Time`, is generic in that field's storage, as in a
/// parameter it doesn't write: each value of it has a storage of its own, in its own module and in one that imports it,
/// and it is written with the storage only where a context names it (#3984).
module Nanyx.Compiler.Tests.Features.DimensionFields

open System.IO
open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private opts =
    normalized """module opts

export type W = (url: string, timeout: Time)

export def mk = W(url = "a", timeout = 1s)
"""

/// The diagnostics compiling `main`, beside the `opts` module, gives: each one's code and message.
let private compiledWithOpts (main: string) =
    let mutable result = []
    withTempDir (fun dir ->
        let mainPath = Path.Combine(dir, "main.nyx")
        File.WriteAllText(Path.Combine(dir, "opts.nyx"), opts)
        File.WriteAllText(mainPath, main)
        result <- (Compiler.compileFile mainPath).Diagnostics |> List.map (fun diagnostic -> diagnostic.Code, diagnostic.Message))
    result

/// The type of each top-level def of `source`, as `nanyx check` writes it, with the contexts it requires.
let private writtenTypes (source: string) =
    let result = Compiler.compile (normalized source)
    Assert.Empty(result.Diagnostics)
    TypeHints.topLevelTypes Ascii "" result |> Seq.map (fun hint -> hint.Name, hint.Type) |> Map.ofSeq

[<Fact>]
let ``An imported type with a field of a dimension alone is made at a storage of each value's own`` () =
    let main =
        normalized """module main

import opts as (W, mk)

def quick = W(url = "x", timeout = 3s)
def slow = W(url = "y", timeout = 1.5s)
def made: W = mk
"""
    Assert.Empty(compiledWithOpts main)

[<Fact>]
let ``A function that prints such a field is generic in its storage, which it writes only there`` () =
    let types =
        writtenTypes "type W = (url: string, timeout: Time)\n\ndef o = W(url = \"x\", timeout = 3s)\ndef show = { w: W -> \"{w.timeout}\" }\ndef keep = { w: W -> w }\n"
    Assert.Equal("W", types.["o"])
    Assert.Equal("[ToString(a)] W(a) -> string", types.["show"])
    Assert.Equal("W -> W", types.["keep"])

[<Fact>]
let ``A function written with the storage and its context checks`` () =
    compileClean "type W = (url: string, timeout: Time)\n\ndef show: [ToString(a)] W(a) -> string = { w -> \"{w.timeout}\" }\nprintln(show(W(url = \"x\", timeout = 3s)))\n"
    |> ignore

[<Fact>]
let ``A function that writes the type without the storage it prints says to write it`` () =
    let source = "type W = (url: string, timeout: Time)\n\ndef show: W -> string = { w -> \"{w.timeout}\" }\n"
    let code, message, _ = onlyDiagnostic (normalized source)
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, code)
    Assert.Contains("write it in the type of 'show', as `W(a)`, and add [ToString(a)] to that type", message)
