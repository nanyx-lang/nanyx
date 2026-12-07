module Nanyx.Compiler.Tests.Features.MemberCallInstances

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A member of a context required at several type variables, called by its own name, is the member of the instance its
// arguments fit (#3609).

[<Fact>]
let ``A member of a context required at two type variables is called at each by its argument's type`` () =
    compileClean "def both: [Hash(p), Hash(v)] p, v -> int = { x, y -> hash(x) + hash(y) }\n" |> ignore

[<Fact>]
let ``A member of a module's own context required at two type variables is called at each`` () =
    let source = """context Show(a) = (show: a -> string)

def both: [Show(p), Show(v)] p, v -> string = { x, y -> show(x) ++ show(y) ++ show(x) }
"""
    compileClean source |> ignore
