/// Defaults on a record type's fields, `timeout: int = 30` (#3387), and a constructor's arguments that start with a
/// spread.
module Nanyx.Formatter.Tests.Features.Types.FieldDefaults

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A field's default is written after its type, with a space each side of its =`` () =
    unchanged "type Options = (url: string, timeout: int = 30, tags: list(string) = [])\n"
    "type Options = (url: string, timeout: int=30)\n" |> formatsTo "type Options = (url: string, timeout: int = 30)"

[<Fact>]
let ``A record type too long for a line keeps each field's default on its line`` () =
    unchanged
        """type Options = (
  url: string
  timeout: Time(int) = 30s
  headers: list(string) = ["accept: text/plain", "user-agent: nanyx", "cache-control: no-cache"]
)
"""

[<Fact>]
let ``A positional field's default is written after its type`` () =
    unchanged "type P = (int = 0, label: string)\n"
    unchanged "type P = (string, int = 0)\n"

[<Fact>]
let ``A constructor's arguments that start with a spread are written as a record with spreads`` () =
    unchanged "def s = Options(...o, timeout = 5)\n"
