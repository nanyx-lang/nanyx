module Nanyx.Compiler.Tests.Features.StdLib.PublicModules

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A program imports the standard library through its public modules, those declared `export module`; the files they
// re-export are the library's own (docs/src/content/deep-dives/standard-library-implementation.md).

[<Fact>]
let ``Importing a file of the library that isn't public is NYX0025, naming the public module that re-exports it`` () =
    let source = "import nanyx/stack\n\ndbg(1)"
    let diagnostic = single (Compiler.compile source)
    Assert.Equal(DiagnosticCodes.ModuleNotPublic.Code, diagnostic.Code)
    Assert.Equal("nanyx/stack", textAt source (spanOf diagnostic))
    Assert.Equal(
        "The module 'nanyx/stack' is internal to the standard library: import it from 'nanyx/collections', with `import nanyx/collections`",
        diagnostic.Message
    )

[<Fact>]
let ``A public module, and the prelude, can be imported`` () =
    for source in [ "import nanyx/collections\n\ndbg(1)"; "import nanyx/collections.mutable\n\ndbg(1)"; "import nanyx/prelude\n\ndbg(1)" ] do
        let result = Compiler.compile source
        Assert.True(result.TypeChecked, $"%A{result.Diagnostics}")

[<Fact>]
let ``Each file of the library is public or re-exported by a public module`` () =
    let unreachable = StandardLibrary.moduleNames |> List.filter (StandardLibrary.publicModuleOf >> Option.isNone)
    Assert.Equal<string list>([], unreachable)
