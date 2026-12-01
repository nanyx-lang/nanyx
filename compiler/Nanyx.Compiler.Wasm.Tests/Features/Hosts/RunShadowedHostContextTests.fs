/// A program's own context named like one its host provides, `Clock`, `Random` or `Console`, is the program's where it
/// writes the name, and the host's is the host's where the host's code and the standard library's name it: the two are
/// two contexts in the backend too (#3415).
module TranspilerWasmTests.Features.Hosts.ShadowedHostContext

open Xunit
open TranspilerWasmTestHelpers

[<Fact>]
let ``Run - an entry point's own Clock, beside the host's`` () =
    let source =
        """context Clock = (today: () -> int)

def day: [Clock] () -> int = { _ -> today() }

@entry
def main = {
  use Clock(today = { 3 })
  println(day())
}
"""
    runSource (normalized source) |> assertRan "3\n"

[<Fact>]
let ``Run - an entry point's own Random and Console, beside the host's`` () =
    let source =
        """context Random = (pick: () -> int)
context Console = (shout: string -> string)

def roll: [Random] () -> int = { _ -> pick() }

@entry
def main = {
  use Random(pick = { 4 })
  use Console(shout = { s -> "{s}!" })
  println(shout("{roll()}"))
}
"""
    runSource (normalized source) |> assertRan "4!\n"

[<Fact>]
let ``Run - an entry point uses its own Clock and the host's`` () =
    let source =
        """context Clock = (today: () -> int)

@entry
def main = {
  def before = ticks()
  use Clock(today = { 3 })
  println(today())
  println(ticks() >= before)
}
"""
    runSource (normalized source) |> assertRan "3\ntrue\n"

[<Fact>]
let ``Run - an imported Clock, beside the host's`` () =
    let cal =
        """module cal

export context Clock = (today: () -> int)

export def day: [Clock] () -> int = { _ -> today() }
"""
    let main =
        """module main

import cal

@entry
def main = {
  use Clock(today = { 3 })
  println(day())
}
"""
    let files = [ "cal.nyx", cal; "main.nyx", main ] |> List.map (fun (path, text) -> path, normalized text)
    let outcome, _ = nanyxOnPackage files [ "run"; "{package}" ]
    assertRan "3\n" outcome
