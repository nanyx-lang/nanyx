module Nanyx.Compiler.Tests.Features.BlockStatementImports

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

let private modules =
    [ "csv.nyx", "module csv\n\nexport def parse = { s: string -> 1 }\nexport type Row = (cells: int)"
      "json.nyx", "module json\n\nexport def parse = { s: string -> \"json\" }" ]

let private compile (source: string) = compileImportingAll modules (normalized source)

let private assertClean (result: CompileResult) =
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``An import in a function's body brings its names in there`` () =
    let result =
        compile """module main

def read = { s: string ->
  import csv
  parse(s)
}"""
    assertClean result
    Assert.Equal("string -> int", Unifier.tyToString result.Typed.Value.Types["read"])

[<Fact>]
let ``An import in a block brings in its types there`` () =
    compile """module main

def row = { ->
  import csv as (Row)
  def r: Row = Row(cells = 2)
  r.cells
}"""
    |> assertClean

[<Fact>]
let ``An import in a block under an alias brings its names in under it`` () =
    compile """module main

def read = { s: string ->
  import csv as c
  c.parse(s)
}"""
    |> assertClean

[<Fact>]
let ``A name an import in a block brings in is not in scope after the block`` () =
    let source =
        normalized """module main

def read = { s: string ->
  import csv
  parse(s)
}

def other = { s: string -> parse(s) }"""
    let code, message, at = onlyDiagnosticIn source (compileImportingAll modules source)
    Assert.Equal(DiagnosticCodes.OutsideLocalImport.Code, code)
    Assert.Equal("'parse' is imported only by the import at line 4, which reaches to the end of its block: import it here too", message)
    Assert.Equal("parse(s)", at)

[<Fact>]
let ``A type an import in a block brings in is not in scope after the block`` () =
    let source =
        normalized """module main

def row = { ->
  import csv as (Row)
  Row(cells = 2).cells
}

def other: Row = Row(cells = 3)"""
    let result = compileImportingAll modules source
    Assert.NotEmpty(result.Diagnostics)
    Assert.All(result.Diagnostics, fun diagnostic -> Assert.Equal(DiagnosticCodes.OutsideLocalImport.Code, diagnostic.Code))

[<Fact>]
let ``Two functions that import the same name from different modules each mean their own`` () =
    let result =
        compile """module main

def fromCsv = { s: string ->
  import csv
  parse(s)
}

def fromJson = { s: string ->
  import json
  parse(s)
}"""
    assertClean result
    Assert.Equal("string -> int", Unifier.tyToString result.Typed.Value.Types["fromCsv"])
    Assert.Equal("string -> string", Unifier.tyToString result.Typed.Value.Types["fromJson"])

[<Fact>]
let ``An import in a block means its own definitions over the module's import of the same name`` () =
    let result =
        compile """module main

import csv

def fromJson = { s: string ->
  import json
  parse(s)
}

def fromCsv = { s: string -> parse(s) }"""
    assertClean result
    Assert.Equal("string -> string", Unifier.tyToString result.Typed.Value.Types["fromJson"])
    Assert.Equal("string -> int", Unifier.tyToString result.Typed.Value.Types["fromCsv"])
