/// Comments among a tuple literal's items (#4013).
module Nanyx.Formatter.Tests.TupleCommentTests

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A comment after an item of a def's tuple stays after the item, the tuple broken over lines`` () =
    formatsTo
        """def b = (
  1 -- first
  2
)

println(b.1)"""
        """def b = (1, -- first
  2)
println(b.1)"""

[<Fact>]
let ``A comment after each item of a tuple stays after it`` () =
    formatsTo
        """def b = (
  1 -- first
  2 -- second
  3 -- third
)"""
        """def b = (1, -- first
  2, -- second
  3 -- third
)"""

[<Fact>]
let ``A comment in a local def's tuple stays after its item`` () =
    formatsTo
        """def b = {
  def c = (
    1 -- first
    2
  )

  c
}"""
        """def b = {
  def c = (1, -- first
    2)
  c
}"""
