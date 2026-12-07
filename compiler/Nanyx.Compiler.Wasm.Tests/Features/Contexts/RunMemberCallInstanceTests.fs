/// A member of a context required at several type variables, called by its own name, is the member of the instance
/// its arguments fit, as if it were written `C(T).member(...)` (#3609).
module TranspilerWasmTests.Features.Contexts.RunMemberCallInstances

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - a member of a context required at two type variables calls each instance's`` () =
    let source =
        """context Show(a) = (show: a -> string)

def both: [Show(p), Show(v)] p, v -> string = { x, y -> show(x) ++ " " ++ show(y) ++ " " ++ show(x) }

def hashBoth: [Hash(p), Hash(v)] p, v -> int = { x, y -> hash(x) + hash(y) }

def hashOne: [Hash(a)] a -> int = { x -> hash(x) }

println(use Show(int)(show = { n -> "int {n}" }) in use Show(string)(show = { s -> "string {s}" }) in both(1, "a"))
println(hashBoth(1, "a") == hashOne(1) + hashOne("a"))
"""
    runSource (source.ReplaceLineEndings "\n") |> assertRan "int 1 string a int 1\ntrue\n"
