module TranspilerWasmTests.Features.Packages.BlockStatementImports

open Xunit
open TranspilerWasmTestHelpers

let private run (main: string) =
    let files =
        [ "csv.nyx", "module csv\n\nexport def parse = { s: string -> s.length }\n"
          "json.nyx", "module json\n\nexport def parse = { s: string -> \"json {s}\" }\n"
          "main.nyx", main ]
        |> List.map (fun (path, text) -> path, text.ReplaceLineEndings "\n")
    fst (nanyxOnPackage files [ "run"; "{package}" ])

[<Fact>]
let ``Run - functions that import the same name from different modules each call their own`` () =
    run """
module main

def fromCsv = { s: string ->
  import csv
  parse(s)
}

def fromJson = { s: string ->
  import json as j
  j.parse(s)
}

@entry
def main = { println("{fromCsv("abc")} {fromJson("x")}") }
"""
    |> assertRan "3 json x\n"

[<Fact>]
let ``Run - a type an import in a function brings in is written there`` () =
    runSource """
def count = { ->
  import nanyx/memory

  memory {
    def counter: MRef(int) = MRef.new(41)
    MRef.update(counter, { n -> n + 1 })
    MRef.get(counter)
  }
}

println(count())
"""
    |> assertRan "42\n"
