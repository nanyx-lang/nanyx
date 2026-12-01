/// A field marked optional, `repository?: string` (#3513): of type `#some(string) | #none` wherever it is read, given
/// as `repository = v`, which is wrapped in `#some`, or `repository? = o`, an option as it is, and `#none` when left out.
module Nanyx.Compiler.Tests.Features.Types.OptionalFields

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private package = "type Package = (name: string, repository?: string)\n"

[<Fact>]
let ``A field marked optional is an option wherever it is read`` () =
    let types = typeOf (package + "def r = Package(name = \"a\").repository\n")
    Assert.Equal("#some(string) | #none", types "r")

[<Fact>]
let ``A value of the field's type is wrapped, and an option given with ? is taken as it is`` () =
    compileClean (package + "def m = #some(\"m\")\ndef a = Package(name = \"a\", repository = \"r\")\ndef b = Package(name = \"b\", repository? = m)\ndef c: Package = (name = \"c\", repository? = #none)\n")
    |> ignore

[<Fact>]
let ``An option given without ? is a value of the field's type, so it is a mismatch`` () =
    let code, at = singleError (package + "def p = Package(name = \"a\", repository = #some(\"r\"))\n")
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Equal("Package(name = \"a\", repository = #some(\"r\"))", at)

[<Fact>]
let ``An option given with ? to a field that isn't optional is an error at it`` () =
    let code, at = singleError (package + "def p = Package(name? = #some(\"a\"))\n")
    Assert.Equal(DiagnosticCodes.NotAnOptionalField.Code, code)
    Assert.Equal("#some(\"a\")", at)

[<Fact>]
let ``An option given with ? to a record of no type is an error at it`` () =
    let code, _ = singleError "def r = (x? = #none)\n"
    Assert.Equal(DiagnosticCodes.NotAnOptionalField.Code, code)

[<Fact>]
let ``A with that sets an optional field to a value that isn't an option is an error that says both fixes`` () =
    let code, message, at = onlyDiagnostic (package + "def p = Package(name = \"a\")\ndef q = p with (repository = \"x\")\n")
    Assert.Equal(DiagnosticCodes.OptionalFieldInWith.Code, code)
    Assert.Contains("`repository = #some(...)`", message)
    Assert.Contains("`Package(...p, repository = ...)`", message)
    Assert.Equal("\"x\"", at)

[<Fact>]
let ``A with sets an optional field to an option`` () =
    compileClean (package + "def p = Package(name = \"a\")\ndef m = #some(\"m\")\ndef q = p with (repository = #some(\"x\"))\ndef r = p with (repository = m)\n")
    |> ignore

[<Fact>]
let ``A field may be marked optional only where a default may be`` () =
    let code, message, at = onlyDiagnostic "type T = (inner: (x?: int))\n"
    Assert.Equal(DiagnosticCodes.DefaultWithoutTypeName.Code, code)
    Assert.Contains("marked optional", message)
    Assert.Equal("int", at)

[<Fact>]
let ``A def's parameter can't be marked optional yet`` () =
    let code, message, _ = onlyDiagnostic "def f: (x?: int) -> int = { x -> 1 }\n"
    Assert.Equal(DiagnosticCodes.DefaultWithoutTypeName.Code, code)
    Assert.Contains("A parameter can't be marked optional", message)
