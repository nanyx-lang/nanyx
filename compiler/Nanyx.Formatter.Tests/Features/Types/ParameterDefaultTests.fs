/// Defaults and `?` on a def's named parameters, in its signature (#3514).
module Nanyx.Formatter.Tests.Features.Types.ParameterDefaults

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A parameter's default and a parameter marked optional are written in the signature`` () =
    unchanged "def join: (list(string), sep: string = \", \") -> string = f\n"
    unchanged "def greet: (string, title?: string) -> string = f\n"
    "def twice: (int, by: int=2) -> int = f\n" |> formatsTo "def twice: (int, by: int = 2) -> int = f"