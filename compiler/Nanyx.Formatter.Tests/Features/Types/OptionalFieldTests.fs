/// A field marked optional, `repository?: string`, and an option given to one as it is, `repository? = o` (#3513).
module Nanyx.Formatter.Tests.Features.Types.OptionalFields

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A field marked optional is written with its ? and the type it wraps`` () =
    unchanged "type Package = (name: string, repository?: string)\n"
    "type Package = (name: string, repository?:  string)\n" |> formatsTo "type Package = (name: string, repository?: string)"

[<Fact>]
let ``The union a field may be declared as instead stays as written`` () =
    unchanged "type Package = (name: string, repository: #some(string) | #none = #none)\n"

[<Fact>]
let ``An option given as it is is written with its ?`` () =
    unchanged "def p = Package(name = \"a\", repository? = r)\n"
    "def p = Package(name = \"a\", repository?  =  r)\n" |> formatsTo "def p = Package(name = \"a\", repository? = r)"