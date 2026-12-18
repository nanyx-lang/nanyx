/// Defaults on the named fields of a `type` (#3387): a literal whose expected type is the type, and a call of its
/// constructor, fill in each field with a default they leave out, at the type the field is declared at.
module Nanyx.Compiler.Tests.Features.Types.FieldDefaults

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private options = "type Options = (url: string, timeout: int = 30, tags: list(string) = [])\n"

[<Fact>]
let ``A constructor call that leaves out defaulted fields makes the whole type`` () =
    let types = typeOf (options + "def o = Options(url = \"x\")\n")
    Assert.Equal("Options", types "o")

[<Fact>]
let ``A literal in a def annotated with the type is filled in`` () =
    compileClean (options + "def o: Options = (url = \"x\", timeout = 5)\n") |> ignore

[<Fact>]
let ``A literal nested where the type is expected is filled in`` () =
    let source =
        options
        + """type Config = (main: Options, others: list(Options), picked: #some(Options) | #none)

def c: Config = (main = (url = "m"), others = [(url = "n"), (url = "o", tags = ["t"])], picked = #some((url = "p")))
"""
    compileClean source |> ignore

[<Fact>]
let ``A literal on the lines under a def's equals sign is filled in as one on its line is`` () =
    compileClean (options + "def os: list(Options) =\n  [(url = \"x\"), (url = \"y\", timeout = 5)]\n") |> ignore

[<Fact>]
let ``A spread in the constructor gives its fields, and the defaults fill in the rest`` () =
    compileClean (options + "def partial = (url = \"x\")\ndef o = Options(...partial, timeout = 5)\n") |> ignore

[<Fact>]
let ``A field without a default must still be given`` () =
    let code, at = singleError (options + "def o = Options(timeout = 5)\n")
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Equal("Options(timeout = 5)", at)

[<Fact>]
let ``A record that exists already is never filled in`` () =
    let code, at = singleError (options + "def x = (url = \"a\")\ndef o: Options = x\n")
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Equal("x", at)

[<Fact>]
let ``A literal of another name for the structure is not filled in`` () =
    let code, _ = singleError (options + "type Bare = (url: string, timeout: int, tags: list(string))\ndef o: Bare = (url = \"a\")\n")
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)

[<Fact>]
let ``A default of the wrong type is a mismatch at the default`` () =
    let code, at = singleError "type Options = (url: string, timeout: int = \"soon\")\n"
    Assert.Equal(DiagnosticCodes.TypeMismatch.Code, code)
    Assert.Equal("\"soon\"", at)

[<Fact>]
let ``A default that needs a context is an error at it`` () =
    let code, message, at = onlyDiagnostic "type Options = (url: string, done: () = println(\"x\"))\n"
    Assert.Equal(DiagnosticCodes.FieldDefaultNeedsContext.Code, code)
    Assert.Contains("'Console'", message)
    Assert.Equal("println", at)

[<Fact>]
let ``A default on a positional field is an error at it`` () =
    let code, at = singleError "type P = (int = 0, label: string)\n"
    Assert.Equal(DiagnosticCodes.PositionalFieldDefault.Code, code)
    Assert.Equal("0", at)

[<Fact>]
let ``A default in a record type a def's annotation writes is an error at it`` () =
    let code, at = singleError "def p: (url: string, timeout: int = 30) = (url = \"a\", timeout = 1)\n"
    Assert.Equal(DiagnosticCodes.DefaultWithoutTypeName.Code, code)
    Assert.Equal("30", at)

[<Fact>]
let ``A default on a field of a record type inside a type's field is an error at it`` () =
    let code, at = singleError "type T = (inner: (x: int = 1))\n"
    Assert.Equal(DiagnosticCodes.DefaultWithoutTypeName.Code, code)
    Assert.Equal("1", at)

[<Fact>]
let ``A default on a field of a type declared in a block is an error at it`` () =
    let code, message, at = onlyDiagnostic "def g = {\n  type L = (x: int = 1)\n  L(x = 2)\n}\n"
    Assert.Equal(DiagnosticCodes.DefaultWithoutTypeName.Code, code)
    Assert.Contains("declared in a block", message)
    Assert.Equal("1", at)

[<Fact>]
let ``A default may call a private def of its module, from a module that imports the type`` () =
    let moduleSource =
        """def base = 25

def bump: int -> int = { n -> n + base }

export type Options = (url: string, timeout: int = bump(5))
"""
    let result = compileImporting moduleSource "import \"./mod\" as m\n\ndef o: m.Options = (url = \"x\")\n"
    Assert.Empty(result.Diagnostics)

[<Fact>]
let ``A literal of a type an imported type is made of has its defaults and optional fields filled in`` () =
    // `Inner` is named in `Outer` by its own name, which the import's alias doesn't bring into scope.
    let moduleSource =
        """export type Inner = (a: int, b: int = 2, c?: string)

export type Outer = (inner: Inner, d: list(Inner) = [])
"""
    let result = compileImporting moduleSource "import \"./mod\" as m\n\ndef o: m.Outer = (inner = (a = 1), d = [(a = 3, c = \"x\")])\n"
    Assert.Empty(result.Diagnostics)

[<Fact>]
let ``A default of a field typed with a dimension alone settles its storage where it is filled in`` () =
    // The storage is what the default's literal would be written there, so printing the field needs `ToString(Time(int))`,
    // not one of a storage nothing settles (#3532).
    let source = "type W = (url: string, timeout: Time = 30s)\n\ndef o = W(url = \"x\")\nprintln(o.timeout)\n"
    let result = Compiler.compile source
    Assert.Empty(result.Diagnostics)
    Assert.Equal("Time(int)", Unifier.tyToString (result.Typed.Value.Types.["o"] |> fun ty -> match Unifier.unalias ty with TyRecord(fields, _) -> fields.["timeout"] | other -> other))
