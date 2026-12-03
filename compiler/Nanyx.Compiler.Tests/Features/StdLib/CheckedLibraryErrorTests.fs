/// The build of the compiler writes the checked standard library, and a library with errors is not written: the build
/// reports them and fails (#3659). Before, a private name two `@partial` files of the prelude both defined was only found
/// when the shipped packages were packed against the library, at the span of a package's manifest.
module Nanyx.Compiler.Tests.Features.StdLib.CheckedLibraryErrors

open Xunit
open NyxCompiler
open Parser.Program

[<Fact>]
let ``A standard library error is written as MSBuild writes an error, with the place it relates to`` () =
    let result =
        Compiler.compile """def loopFrom = 1
def loopFrom = 2"""
    let duplicate = Assert.Single(result.Diagnostics)
    let duplicate =
        { duplicate with
            Span = duplicate.Span |> Option.map (fun span -> { span with File = "nanyx/prelude-intervals.nyx" })
            Related = duplicate.Related |> List.map (fun (span, label) -> { span with File = "nanyx/prelude-arrays.nyx" }, label) }
    Assert.Equal(
        "nanyx/prelude-intervals.nyx(2,5): error NYX0113: The name 'loopFrom' is already defined in this module ('loopFrom' is first defined here: nanyx/prelude-arrays.nyx(1,5))",
        Compiler.checkedLibraryError duplicate
    )
