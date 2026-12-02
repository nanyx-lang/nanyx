/// A field marked optional, `repository?: string` (#3513), given as `repository = v`, as `repository? = o`, or left out.
module TranspilerWasmTests.Features.Records.RunOptionalFields

open Xunit
open TranspilerWasmTestHelpers

let private package =
    """type Package = (name: string, repository?: string)

def show: Package -> string = { p ->
  match p.repository
    | #some(r) -> "{p.name} at {r}"
    | #none -> "{p.name} nowhere"
}
"""

[<Fact>]
let ``Run - an optional field is given a value, an option as it is, or nothing`` () =
    let source =
        normalized (
            package
            + """
def found = #some("acme/found")
def missing = #none

println(show(Package(name = "a", repository = "acme/web")))
println(show(Package(name = "b", repository? = found)))
println(show(Package(name = "c", repository? = missing)))
println(show(Package(name = "d")))
"""
        )
    runSource source |> assertRan "a at acme/web\nb at acme/found\nc nowhere\nd nowhere\n"

[<Fact>]
let ``Run - literals annotated with the type, nested in a list, and spread in the constructor fill in optional fields`` () =
    let source =
        normalized (
            package
            + """
def p: Package = (name = "a", repository = "acme/a")
def all: list(Package) = [(name = "b"), (name = "c", repository = "acme/c")]
def moved = Package(...p, repository = "acme/moved")
def cleared = Package(...p, repository? = #none)

println(show(p))
for all | each -> println(show(each))
println(show(moved))
println(show(cleared))
println(show(p with (repository = #some("acme/with"))))
"""
        )
    runSource source |> assertRan "a at acme/a\nb nowhere\nc at acme/c\na at acme/moved\na nowhere\na at acme/with\n"

[<Fact>]
let ``Run - an optional field whose type is itself an option is wrapped once more`` () =
    let source =
        normalized
            """type Setting = (name: string, value?: #some(int) | #none)

def show: Setting -> string = { s -> "{s.name} {s.value}" }

println(show(Setting(name = "a", value = #some(1))))
println(show(Setting(name = "b", value = #none)))
println(show(Setting(name = "c", value? = #some(#none))))
println(show(Setting(name = "d")))
"""
    runSource source |> assertRan "a #some(#some(1))\nb #some(#none)\nc #some(#none)\nd #none\n"
