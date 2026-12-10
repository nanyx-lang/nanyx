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
    runFile (Path.Combine(directory.Path, "main.nyx")) |> assertRan "3s\n1500ms\n1s\na 1s\n"

[<Fact>]
let ``Run - an inferred function generic in a measured storage, or a type's, prints the value`` () =
    // The backend found no type for the ToString member such a function is passed: it didn't read the storage, `a` in
    // `Time(a)` or `W(a)`, of the function's inferred type (#3986).
    let source =
        normalized """type W = (url: string, timeout: Time)

def show = { t: Time -> "{t}" }
def twice = { t: Time -> "{t} {t + t}" }
def showW = { w: W -> "{w.url} {w.timeout}" }

println(show(3s))
println(twice(2.5ms))
println(showW(W(url = "x", timeout = 3s)))
println(showW(W(url = "y", timeout = 1.5s)))
"""
    runSource source |> assertRan "3s\n2500us 5ms\nx 3s\ny 1500ms\n"
