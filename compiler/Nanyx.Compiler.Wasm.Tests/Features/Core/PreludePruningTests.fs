/// Linking keeps the prelude's definitions a module reaches (see `ModuleLinking.reachedItems`). A member access `x.m`
/// keeps every `X.m`, since what `x` is isn't known there, but for one the type checker read as a record's field
/// (#3634).
module TranspilerWasmTests.Features.Core.PreludePruning

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Reading a record's field keeps no definition of the field's name`` () =
    let wat =
        transpileWat (
            withFinalNewline
                """def main = {
  def r = (10, middle = 20, last = 30, next = 40)
  r.0 + r.middle + r.last + r.next
}"""
        )
    for name in [ "$seq_last"; "$list_last"; "$int_next"; "$char_next"; "$bool_next"; "$I8_maxValue" ] do
        Assert.DoesNotContain($"(func {name}", wat)

[<Fact>]
let ``An access of a value's attached definition keeps it, beside a field of the same name`` () =
    let source =
        withFinalNewline
            """def size = { (xs: list(int)) -> xs.length }

def main = {
  def r = (length = 5)
  r.length + size([1, 2, 3])
}"""
    Assert.Contains("(func $nanyx/prelude:list_length", transpileWat source)
    runSource (source + "println(main())\n") |> assertRan "8\n"
