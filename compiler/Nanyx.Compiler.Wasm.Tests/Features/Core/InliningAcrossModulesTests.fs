module TranspilerWasmTests.Features.Core.InliningAcrossModules

open System.IO
open Xunit
open Transpiler.Wasm.Backend
open TranspilerWasmTestHelpers

// A development build inlines within a source module, so that it can be compiled a module at a time (see Stage 4, in
// The compiler's architecture); a release build inlines across the program. The functions looked at call themselves,
// so that none is inlined away.

let private helpers =
    """export def scale: int -> int = { n ->
  if n > 100 then n * 3 + 7 else if n > 10 then n * 2 + 5 else if n > 1 then n + 3 else n + 1
}

export def bump: int -> int = { n -> n + 1 }

export def each: list(a), (a -> a) -> list(a) = { items, change -> items \ list.map(change) }
"""

let private main =
    """import "./helpers.nyx" as h

def total: int, int -> int = { n, sum ->
  if n == 0 then sum else total(n - 1, sum + h.scale(n) + h.bump(n))
}

def doubled: int, list(int) -> list(int) = { n, items ->
  if n == 0 then items else doubled(n - 1, h.each(items, { x -> x * 2 }))
}

println(total(5, 0))
println(doubled(2, [1, 2, 3]))
"""

/// `main.nyx`, which imports `helpers.nyx` beside it, compiled with `options`.
let private compiled (options: WasmOptions) =
    let directory = Path.Combine(Path.GetTempPath(), "nanyx-inline-" + System.Guid.NewGuid().ToString "N")
    Directory.CreateDirectory directory |> ignore
    try
        File.WriteAllText(Path.Combine(directory, "helpers.nyx"), helpers.ReplaceLineEndings "\n")
        File.WriteAllText(Path.Combine(directory, "main.nyx"), main.ReplaceLineEndings "\n")
        transpileWatFileWith options (Path.Combine(directory, "main.nyx"))
    finally
        Directory.Delete(directory, true)

[<Fact>]
let ``A development build calls a function of another module, and a release build inlines it`` () =
    Assert.Contains("call $script/helpers:scale", functionText "total" (compiled WasmOptions.Default))
    Assert.DoesNotContain("call $script/helpers:scale", functionText "total" (compiled { WasmOptions.Default with Release = true }))

[<Fact>]
let ``A function that is a few instructions and calls nothing is inlined into another module in either build`` () =
    Assert.DoesNotContain("call $script/helpers:bump", functionText "total" (compiled WasmOptions.Default))
    Assert.DoesNotContain("call $script/helpers:bump", functionText "total" (compiled { WasmOptions.Default with Release = true }))

[<Fact>]
let ``A generic function of another module is the asking module's at the types it is used at, and its lambda is inlined`` () =
    let wat = compiled WasmOptions.Default
    // No closure is made for the lambda: it was inlined into the specialisation, and the specialisation into `doubled`.
    Assert.DoesNotContain("$lambda", functionText "doubled" wat)