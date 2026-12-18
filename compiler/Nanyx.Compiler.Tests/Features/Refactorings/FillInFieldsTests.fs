/// Filling in what a record literal or a call leaves out (#3515): where it leaves out a field or parameter it must give,
/// the mismatch has a fix that writes those, `x = ???`, and one that writes the others' defaults too; where it leaves
/// out only ones with defaults, a refactoring writes those out.
module Nanyx.Compiler.Tests.Features.Refactorings.FillInFields

open Xunit
open NyxCompiler
open NyxCompiler.Refactorings
open Nanyx.Compiler.Tests.TestSupport

let private options = "type Options = (url: string, timeout: int = 30, repository?: string)\n"

/// The fixes of the one diagnostic `source` has, each with the source it makes.
let private fixesOf (source: string) =
    let diagnostic = Assert.Single((Compiler.compile source).Diagnostics)
    diagnostic.Fixes |> List.map (fun fix -> fix.Title, applyFix source fix)

[<Fact>]
let ``A constructor call that leaves out a field it must give has fixes that fill in the fields`` () =
    let source = options + "def o = Options(timeout = 5)\n"
    Assert.Equal<(string * string) list>(
        [ "Fill in the fields", options + "def o = Options(timeout = 5, url = ???)\n"
          "Fill in the fields, with their defaults", options + "def o = Options(timeout = 5, url = ???, repository? = #none)\n" ],
        fixesOf source)

[<Fact>]
let ``An empty constructor call is filled in without a comma`` () =
    let source = options + "def o = Options()\n"
    Assert.Equal(options + "def o = Options(url = ???)\n", fixesOf source |> List.head |> snd)

[<Fact>]
let ``A literal of a named type that leaves out a field it must give has the fixes too`` () =
    let source = options + "def o: Options = (timeout = 5)\n"
    Assert.Equal(options + "def o: Options = (timeout = 5, url = ???)\n", fixesOf source |> List.head |> snd)

[<Fact>]
let ``A type with no defaults has the fix that fills in its fields`` () =
    let source = "type Point = (x: int, y: int)\ndef p = Point(x = 1)\n"
    Assert.Equal<(string * string) list>([ "Fill in the fields", "type Point = (x: int, y: int)\ndef p = Point(x = 1, y = ???)\n" ], fixesOf source)

[<Fact>]
let ``A call that leaves out only fields with defaults can have them written out`` () =
    let source = options + "def o = Options(url = \"x\")\n"
    let result = Compiler.compile source
    Assert.Empty(result.Diagnostics)
    match WriteDefaults.at source result (source.IndexOf "Options(url") with
    | Some (Available refactoring) ->
        Assert.Equal("Write out the defaults", refactoring.Title)
        Assert.Equal(options + "def o = Options(url = \"x\", timeout = 30, repository? = #none)\n", applyEdits source refactoring.Edits)
    | other -> failwith $"Expected the refactoring, got %A{other}"

[<Fact>]
let ``A def's call that leaves out defaulted parameters can have them written out`` () =
    let source = "def join: (list(string), sep: string = \", \") -> string = { items, sep -> string.join(items, sep) }\ndef s = join([\"a\"])\n"
    let result = Compiler.compile source
    match WriteDefaults.at source result (source.IndexOf "join([") with
    | Some (Available refactoring) -> Assert.Equal(source.Replace("join([\"a\"])", "join([\"a\"], sep = \", \")"), applyEdits source refactoring.Edits)
    | other -> failwith $"Expected the refactoring, got %A{other}"