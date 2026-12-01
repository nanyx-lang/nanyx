/// A default or `?` on a lambda's parameter (#3514).
module Nanyx.Formatter.Tests.Features.Lambdas.LambdaDefaults

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A lambda's parameters are written with their defaults and ?`` () =
    unchanged "def connect = { url, timeout?, retries = 3, (tries: int = 1), (wait?: int) -> url }\n"
    "def connect = { url, retries=3 -> url }\n" |> formatsTo "def connect = { url, retries = 3 -> url }"