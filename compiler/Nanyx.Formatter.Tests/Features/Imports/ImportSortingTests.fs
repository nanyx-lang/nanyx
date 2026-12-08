/// How the formatter sorts imports: within each run of them, standard library first, then packages, then paths.
module Nanyx.Formatter.Tests.ImportSortingTests

open Xunit
open Parser.Program
open Nanyx.Formatter
open Nanyx.Formatter.Tests.TestHelpers

let private parse (source: string) =
    match parseModuleWithTrivia "" (normalized source) with
    | Result.Ok parsed -> parsed.Items
    | Result.Error error -> failwith $"Parse failed: {error.Message}"

[<Fact>]
let ``A run of imports out of order is sorted`` () =
    formatsTo
        """import (
  nanyx/console
  nanyx/math
  nanyx/string
)

def a = 1"""
        """import nanyx/string
import nanyx/console
import nanyx/math

def a = 1"""

[<Fact>]
let ``The names in one bracketed import are sorted`` () =
    formatsTo
        """import (
  nanyx/list
  nanyx/string
)"""
        """import (
  nanyx/string
  nanyx/list
)"""

[<Fact>]
let ``Runs separated by a blank line are each sorted, and not merged`` () =
    formatsTo
        """import (
  nanyx/math
  nanyx/string
)

import (
  nanyx/console
  nanyx/list
)"""
        """import nanyx/string
import nanyx/math

import nanyx/list
import nanyx/console"""

[<Fact>]
let ``A comment on a line of its own ends a run and stays where it is`` () =
    formatsTo
        """import (
  nanyx/math
  nanyx/string
  -- for parsing
  nanyx/list
  nanyx/result
)"""
        """import nanyx/string
import nanyx/math
-- for parsing
import nanyx/result
import nanyx/list"""

[<Fact>]
let ``A block comment ends a run and stays where it is`` () =
    formatsTo
        """import (
  nanyx/math
  nanyx/string
  ---
  for parsing
  ---
  nanyx/list
  nanyx/result
)"""
        """import (
  nanyx/string
  nanyx/math
  ---
  for parsing
  ---
  nanyx/result
  nanyx/list
)"""

[<Fact>]
let ``The standard library comes first, then other packages, then paths`` () =
    formatsTo
        """import (
  nanyx/string
  io/file
  json
  "./local.nyx"
)"""
        """import "./local.nyx"
import json
import nanyx/string
import io/file"""

[<Fact>]
let ``Paths are sorted alphabetically among themselves`` () =
    formatsTo
        """import (
  "../b.nyx"
  "./a.nyx"
)"""
        """import "./a.nyx"
import "../b.nyx" """

[<Fact>]
let ``Case is ignored, except to break a tie`` () =
    formatsTo
        """import (
  Alpha
  beta
  Gamma
  gamma
)"""
        """import gamma
import beta
import Gamma
import Alpha"""

[<Fact>]
let ``The alias does not affect the order`` () =
    formatsTo
        """import (
  nanyx/math as z
  nanyx/string as a
)"""
        """import nanyx/string as a
import nanyx/math as z"""

[<Fact>]
let ``A comment at the end of an import's line moves with it`` () =
    formatsTo
        """import (
  nanyx/math -- for sqrt
  nanyx/string -- for padding
)"""
        """import nanyx/string -- for padding
import nanyx/math -- for sqrt"""
    formatsTo
        """import (
  nanyx/list
  nanyx/math -- for sqrt
  nanyx/string
)"""
        """import (
  nanyx/string
  nanyx/math -- for sqrt
  nanyx/list
)"""

[<Fact>]
let ``Duplicate imports are kept`` () =
    formatsTo
        """import (
  nanyx/math
  nanyx/string
  nanyx/string
)"""
        """import nanyx/string
import nanyx/math
import nanyx/string"""

[<Fact>]
let ``Imports in a module block are sorted too`` () =
    formatsTo
        """module m =
  import (
    nanyx/math
    nanyx/string
  )

  def a = 1"""
        """module m =
  import nanyx/string
  import nanyx/math
  def a = 1"""

[<Fact>]
let ``The safety check compares against the original with its imports sorted`` () =
    let original = parse """import nanyx/string
import nanyx/math"""
    let sorted = parse """import (
  nanyx/math
  nanyx/string
)"""
    let dropped = parse "import nanyx/math"
    let duplicated = parse """import (
  nanyx/math
  nanyx/math
  nanyx/string
)"""
    Assert.True(Syntax.same original sorted)
    Assert.False(Syntax.same original dropped)
    Assert.False(Syntax.same original duplicated)
