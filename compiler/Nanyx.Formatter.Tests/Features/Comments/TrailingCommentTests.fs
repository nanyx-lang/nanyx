/// Comments at the end of a line, after code (#1633).
module Nanyx.Formatter.Tests.TrailingCommentTests

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A one-line def's comment stays on its first line when its body goes on lines of its own`` () =
    formatsTo
        """context Tx = (commit: () -> ())

def viaTx: [Tx] () -> () = { -- a Tx serves
  commit()
}"""
        """context Tx = (commit: () -> ())

def viaTx: [Tx] () -> () = { commit() } -- a Tx serves"""

[<Fact>]
let ``A comment after a lambda's { or -> stays there`` () =
    unchanged
        """def viaTx: [Tx] () -> () = { -- a Tx serves
  commit()
}
"""
    unchanged
        """def m = { x -> -- why
  x + 1
}
"""

[<Fact>]
let ``A comment after a def that stays on one line, or after the } of one written over lines, stays where it is`` () =
    unchanged
        """def h = 1 -- short

def k = { x -> x + 1 } -- stays
"""
    unchanged
        """def g = {
  1
} -- after g
"""

[<Fact>]
let ``A type's comment stays on its first line when the layout breaks it, and formatting again changes nothing`` () =
    formatsTo
        """type Pixel = -- each channel in 0..1
  (red: float, green: float, blue: float, alpha: float, depth: float, extra: float, more: int)

println("ok")"""
        """type Pixel = (red: float, green: float, blue: float, alpha: float, depth: float, extra: float, more: int) -- each channel in 0..1

println("ok")"""

[<Fact>]
let ``A def's comment stays on its first line when the layout breaks it in an expression, and formatting again changes nothing`` () =
    formatsTo
        """def answer = { total(1000000000000, 2000000000000, 3000000000000) + -- 21
    total(4000000000000, 5000000000000, 6)
}

println(answer())"""
        """def answer = { total(1000000000000, 2000000000000, 3000000000000) + total(4000000000000, 5000000000000, 6) } -- 21

println(answer())"""

[<Fact>]
let ``A comment after an opening bracket, on its line, stays there`` () =
    unchanged (lines [ "def xs = [ -- the first three"; "  1"; "  2"; "  3"; "]" ])
    unchanged (lines [ "def p = point( -- the origin"; "  x = 0"; "  y = 0"; ")" ])
    unchanged (lines [ "type Pixel = ( -- each channel in 0..1"; "  red: float"; "  green: float"; ")" ])

[<Fact>]
let ``A def's comment that the layout puts after an opening bracket is formatted the same the second time`` () =
    let source = "def examplePerfect1 = { use Move(move = perfect) in game(7) } -- alice\n"
    let once = formatWith 40 source
    Assert.Contains("-- alice", once)
    Assert.Equal(once, formatWith 40 once)
