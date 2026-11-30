module Nanyx.Compiler.Tests.Features.ImportedContextNames

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// An imported context named like one the host's prelude brings in, `Clock`, replaces it, as an imported type replaces
// the prelude's of its name (#3290).

let private cal = """module cal

export context Clock = (today: () -> int)

export def day: [Clock] () -> int = { _ -> today() }
"""

let private compiled (main: string) = compileImportingAll [ "cal.nyx", normalized cal ] (normalized main)

[<Fact>]
let ``A use of an imported context named like the host's is of the imported one`` () =
    let result =
        compiled """import cal

def main: [Console] () -> () = { _ ->
  use Clock(today = { 3 })
  println(day())
}
"""
    Assert.Empty(result.Diagnostics)

[<Fact>]
let ``A signature's imported context named like the host's is the imported one`` () =
    let result =
        compiled """import cal

def twice: [Clock] () -> int = { _ -> today() * 2 }

def main: [Console] () -> () = { _ ->
  use Clock(today = { 3 })
  println(twice() + day())
}
"""
    Assert.Empty(result.Diagnostics)

[<Fact>]
let ``The host doesn't provide an imported context named like its own`` () =
    let result =
        compiled """import cal

def main: [Console] () -> () = { _ -> println(day()) }
"""
    let diagnostic = Assert.Single(result.Diagnostics)
    Assert.Equal(DiagnosticCodes.MissingContextMembers.Code, diagnostic.Code)
    Assert.Equal("'day' requires the context 'Clock', which is not available here", diagnostic.Message)
