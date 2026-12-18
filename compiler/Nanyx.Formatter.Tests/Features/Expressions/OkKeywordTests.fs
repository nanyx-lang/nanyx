/// The formatter writes `#some()` as `ok`, the reserved word for it, in a value, a pattern and a type.
module Nanyx.Formatter.Tests.OkKeywordTests

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``ok is kept as it is written`` () = unchanged (normalized "def done: ok | #failed = ok")

[<Fact>]
let ``#some() is written as ok in a value and a type`` () =
    formatsTo "def done: ok | #failed = ok" "def done: #some() | #failed = #some()"

[<Fact>]
let ``#some() in a pattern is written as ok`` () =
    formatsTo "match r\n  | ok -> 1\n  | _ -> 0" "match r\n  | #some() -> 1\n  | _ -> 0"

[<Fact>]
let ``A tag other than #some keeps its empty brackets`` () = unchanged (normalized "def finished = #done()")
