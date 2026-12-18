/// Comments at the start of an `if`'s branches, which stay in their branch (#3474).
module Nanyx.Formatter.Tests.IfBranchCommentTests

open Xunit
open Nanyx.Formatter.Tests.TestHelpers

[<Fact>]
let ``A comment at the start of a then branch stays there`` () =
    unchanged
        """def describe = { (n: int) ->
  if n > 0 then
    -- the positive ones
    "positive"
  else "not positive"
}
"""

[<Fact>]
let ``A comment at the start of each branch of an else if chain stays in its branch`` () =
    unchanged
        """def f: int -> int = { n ->
  if n == 1 then
    -- the first branch
    n + 1
  else if n == 2 then
    -- the second branch
    n + 2
  else
    -- the rest
    println("other")
    n
}
"""

[<Fact>]
let ``A comment at the end of a then line stays at its end`` () =
    unchanged
        """def describe = { (n: int) ->
  if n > 0 then -- the positive ones
    "positive"
  else "not positive"
}
"""

[<Fact>]
let ``A comment at the start of a then branch of an if with a pattern stays there`` () =
    unchanged
        """def describe = { (x: #some(int) | #none) ->
  if x is #some(n) then
    -- found one
    n
  else 0
}
"""
