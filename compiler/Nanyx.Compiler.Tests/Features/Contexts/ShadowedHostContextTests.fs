module Nanyx.Compiler.Tests.Features.ShadowedHostContexts

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A program's own context named like one its host provides, `Clock`, is the program's where it writes the name, and the
// host's is the host's: a reader sees the host's qualified by its module, `nanyx/clock.Clock`, and never the name the
// compiler knows it by (#3415).

let private ownClock = """context Clock = (today: () -> int)

def day: [Clock] () -> int = { _ -> today() }
"""

[<Fact>]
let ``A diagnostic names the host's context qualified by its module`` () =
    let stamp = """
def stamp: [Clock] () -> Instant = { _ -> now() }
"""
    let result = Compiler.compile (normalized (ownClock + stamp))
    let diagnostic = Assert.Single(result.Diagnostics)
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, diagnostic.Code)
    Assert.Equal(Some "nanyx/clock.Clock", diagnostic.Subject)
    Assert.Equal(
        "'now' is a member of the context 'nanyx/clock.Clock', which 'stamp' does not declare: add [nanyx/clock.Clock] to the type of 'stamp', or load an instance with `use`",
        diagnostic.Message
    )
    // A fix can't write the host's context where the program's has its name.
    Assert.DoesNotContain(diagnostic.Fixes, fun fix -> fix.Edits |> List.exists (fun edit -> edit.NewText.Contains "Clock"))

[<Fact>]
let ``Hover shows the program's context by its name and the host's qualified by its module`` () =
    let stamp = """
def stamp = { now() }
"""
    let source = normalized (ownClock + stamp)
    Assert.Equal(Some "def day: [Clock] () -> int", hoverType source "day: [Clock]")
    Assert.Equal(Some "def stamp: [nanyx/clock.Clock] () -> Instant", hoverType source "stamp =")

[<Fact>]
let ``Without a context of its own, the host's is named as it is`` () =
    Assert.Equal(Some "def stamp: [Clock] () -> Instant", hoverType (normalized "def stamp = { now() }\n") "stamp")
