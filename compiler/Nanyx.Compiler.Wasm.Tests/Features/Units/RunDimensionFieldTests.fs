/// A type whose field is declared at a dimension alone, `timeout: Time`, is generic in that field's storage: values of
/// it are made, given and printed at storages of their own from a module that imports it, and a function written with
/// the storage and its context prints the field (#3984).
module TranspilerWasmTests.Features.Units.RunDimensionField

open System.IO
open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - an imported type with a field of a dimension alone is made at each value's storage`` () =
    use directory = new TempDirectory()
    directory.Write "opts.nyx" """module opts

export type W = (url: string, timeout: Time)

export def mk = W(url = "a", timeout = 1s)
"""
    directory.Write "main.nyx" """import opts as (W, mk)

def quick = W(url = "x", timeout = 3s)
def slow = W(url = "y", timeout = 1.5s)
def made: W = mk

def show: [ToString(a)] W(a) -> string = { w -> "{w.url} {w.timeout}" }

println(quick.timeout)
println(slow.timeout)
println(made.timeout)
println(show(made))
"""
    runFile (Path.Combine(directory.Path, "main.nyx")) |> assertRan "3s\n1500ms\n1s\na 1000000000ns\n"
