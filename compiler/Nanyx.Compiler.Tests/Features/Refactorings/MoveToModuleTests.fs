module Nanyx.Compiler.Tests.Features.Refactorings.MoveToModule

open System.IO
open Xunit
open NyxCompiler
open NyxCompiler.Refactorings
open Nanyx.Formatter
open Nanyx.Compiler.Tests.TestSupport

// Move a def or a type to another module of its package, mending the imports of every file it touches (#1823).

let private manifest = """(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]))"""

/// The offer titled `title` on the `occurrence`th `name` in the file `file`, of a package of `files` (each a name and a
/// text, in `src`), with the text of each file after it, by name, each checked to compile with the others and to be
/// formatted; or why it is refused.
let private movedIn (files: (string * string) list) (file: string) (name: string) (occurrence: int) (title: string) =
    use package = new TempPackage(("app.nyxp", manifest) :: (files |> List.map (fun (name, text) -> $"src/{name}", text)))
    let path = Path.GetFullPath(package.Path $"src/{file}")
    let compile (readFile: string -> string) =
        (Package.compilePackageReading (SeededPackages.user ()) readFile path).Value
        |> List.map (fun (file, result) -> { Rename.Path = Path.GetFullPath file; Rename.Source = readFile file; Rename.Result = result })
    let compiled = compile File.ReadAllText
    for file in compiled do
        Assert.True(file.Result.Diagnostics.IsEmpty, sprintf "%s: %A" file.Path file.Result.Diagnostics)
    let readingTexts (texts: (string * string) list) =
        let changed = Map.ofList texts
        compile (fun file -> changed |> Map.tryFind (Path.GetFullPath file) |> Option.defaultWith (fun () -> File.ReadAllText file))
    let recompile (texts: (string * string) list) =
        let again = readingTexts texts
        texts |> List.map (fun (path, _) -> (again |> List.find (fun file -> file.Path = path)).Result)
    let modules () =
        match Package.modulesFor (SeededPackages.user ()) path with
        | Ok (Some modules) -> modules.Modules |> Map.toList |> List.map (fun (name, files) -> name, Path.GetFullPath files.Head)
        | _ -> []
    let home = compiled |> List.find (fun file -> file.Path = path)
    let offset = offsetOf home.Source name occurrence 0
    let offers = MoveToModule.at Formatter.Options.defaults path home.Source home.Result offset modules (fun () -> Some compiled) recompile |> List.map Offer.decided
    match offers |> List.tryFind (fun offer -> fst (Offer.titleAndKind offer) = title) with
    | Some (Available refactoring) ->
        Assert.Equal(RefactoringKind.Move, refactoring.Kind)
        let texts = compiled |> List.map (fun file -> file.Path, refactoring.Edits |> List.filter (fun edit -> edit.Span.File = file.Path) |> applyEdits file.Source)
        for file in readingTexts texts do
            Assert.True(file.Result.Diagnostics.IsEmpty, sprintf "%s: %A" file.Path file.Result.Diagnostics)
        for path, text in texts do
            match FormatCommand.formatText Formatter.Options.defaults path text with
            | FormatCommand.Formatting.Formatted formatted -> Assert.Equal(formatted, text)
            | other -> failwithf "%A" other
        Ok (texts |> List.map (fun (path, text) -> Path.GetFileName path, text) |> Map.ofList)
    | Some (Refused(_, _, reason)) -> Error reason
    | Some (Deferred _) -> failwith "the offer was not decided"
    | None -> failwithf "expected %s, got %A" title (offers |> List.map Offer.titleAndKind)

/// The texts after `movedIn`, which must not be refused.
let private textsAfter files file name occurrence title =
    match movedIn files file name occurrence title with
    | Ok texts -> texts
    | Error reason -> failwith reason

/// Why `movedIn` is refused.
let private refusedWith files file name occurrence title =
    match movedIn files file name occurrence title with
    | Ok texts -> failwithf "expected a refusal, got %A" texts
    | Error reason -> reason

let private geometry =
    withFinalNewline """module geometry

-- Twice a number.
export def double: int -> int = { n ->
  n * 2
}

export def half: int -> int = { n ->
  n - 2
}"""

let private shapes = withFinalNewline """module shapes

export def area: int -> int = { n ->
  n * n
}"""

[<Fact>]
let ``A def moves with its doc comment, and the file that used it imports it from its new module`` () =
    let main =
        withFinalNewline """module main

import geometry

def twice = double(2)
def halved = half(4)"""
    let texts = textsAfter [ "geometry.nyx", geometry; "shapes.nyx", shapes; "main.nyx", main ] "geometry.nyx" "double" 0 "Move `double` to `shapes`"
    Assert.Equal(withFinalNewline """module geometry

export def half: int -> int = { n ->
  n - 2
}""", texts["geometry.nyx"])
    Assert.Equal(
        withFinalNewline """module shapes

export def area: int -> int = { n ->
  n * n
}

-- Twice a number.
export def double: int -> int = { n ->
  n * 2
}""",
        texts["shapes.nyx"]
    )
    Assert.Equal(
        withFinalNewline """module main

import (
  geometry
  shapes as (double)
)

def twice = double(2)
def halved = half(4)""",
        texts["main.nyx"]
    )

[<Fact>]
let ``An import that selected the def selects it from its new module instead, and goes when it selects nothing else`` () =
    let main =
        withFinalNewline """module main

import geometry as (double)
import shapes as (area)

def twice = double(2)
def squared = area(3)"""
    let texts = textsAfter [ "geometry.nyx", geometry; "shapes.nyx", shapes; "main.nyx", main ] "geometry.nyx" "double" 0 "Move `double` to `shapes`"
    Assert.Equal(
        withFinalNewline """module main

import shapes as (area, double)

def twice = double(2)
def squared = area(3)""",
        texts["main.nyx"]
    )

[<Fact>]
let ``The moved def imports what it used of its old module, and the imports of its old module it used`` () =
    let numbers =
        withFinalNewline """module numbers

import strings as (shout)

export def twice: int -> int = { n ->
  n * 2
}

export def loud: int -> string = { n ->
  shout("{twice(n)}")
}"""
    let strings = withFinalNewline """module strings

export def shout: string -> string = { s ->
  s ++ "!"
}"""
    let texts = textsAfter [ "numbers.nyx", numbers; "strings.nyx", strings; "shapes.nyx", shapes ] "numbers.nyx" "loud" 0 "Move `loud` to `shapes`"
    Assert.Equal(
        withFinalNewline """module shapes

import (
  numbers as (twice)
  strings as (shout)
)

export def area: int -> int = { n ->
  n * n
}

export def loud: int -> string = { n ->
  shout("{twice(n)}")
}""",
        texts["shapes.nyx"]
    )

[<Fact>]
let ``The old module imports the def from its new module where it still uses it`` () =
    let numbers =
        withFinalNewline """module numbers

export def twice: int -> int = { n ->
  n * 2
}

def four = twice(2)"""
    let texts = textsAfter [ "numbers.nyx", numbers; "shapes.nyx", shapes ] "numbers.nyx" "twice" 0 "Move `twice` to `shapes`"
    Assert.Equal(withFinalNewline """module numbers

import shapes as (twice)

def four = twice(2)""", texts["numbers.nyx"])

[<Fact>]
let ``A type moves with the definitions attached to it, and its users select it from its new module`` () =
    let points =
        withFinalNewline """module points

export type Point = (x: int, y: int)

export def Point.show: Point -> string = { p ->
  "{p.x}, {p.y}"
}

export def origin: Point = (x = 0, y = 0)"""
    let main =
        withFinalNewline """module main

import points as (Point, origin)

def text = Point.show(origin)"""
    let texts = textsAfter [ "points.nyx", points; "shapes.nyx", shapes; "main.nyx", main ] "points.nyx" "Point" 0 "Move `Point` to `shapes`"
    Assert.Equal(
        withFinalNewline """module shapes

export def area: int -> int = { n ->
  n * n
}

export type Point = (x: int, y: int)

export def Point.show: Point -> string = { p ->
  "{p.x}, {p.y}"
}""",
        texts["shapes.nyx"]
    )
    Assert.Equal(withFinalNewline """module points

import shapes as (Point)

export def origin: Point = (x = 0, y = 0)""", texts["points.nyx"])
    Assert.Equal(
        withFinalNewline """module main

import (
  points as (origin)
  shapes as (Point)
)

def text = Point.show(origin)""",
        texts["main.nyx"]
    )

[<Fact>]
let ``An offer is listed for each other module of the package`` () =
    use package = new TempPackage([ "app.nyxp", manifest; "src/geometry.nyx", geometry; "src/shapes.nyx", shapes; "src/main.nyx", "module main\n" ])
    let path = Path.GetFullPath(package.Path "src/geometry.nyx")
    let result = (Package.compilePackageReading (SeededPackages.user ()) File.ReadAllText path).Value |> List.find (fun (file, _) -> Path.GetFullPath file = path) |> snd
    let modules () = [ "geometry", path; "main", Path.GetFullPath(package.Path "src/main.nyx"); "shapes", Path.GetFullPath(package.Path "src/shapes.nyx") ]
    let offers = MoveToModule.at Formatter.Options.defaults path geometry result (offsetOf geometry "double" 0 2) modules (fun () -> None) (fun _ -> [])
    Assert.Equal<string list>([ "Move `double` to `main`"; "Move `double` to `shapes`" ], offers |> List.map (Offer.titleAndKind >> fst))
    Assert.Empty(MoveToModule.at Formatter.Options.defaults path geometry result (offsetOf geometry "n * 2" 0 0) modules (fun () -> None) (fun _ -> []))

[<Fact>]
let ``Refused for a file in no package`` () =
    let source = "def double: int -> int = { n ->
  n * 2
}\n"
    let result = Compiler.compile source
    match MoveToModule.at Formatter.Options.defaults "" source result 5 (fun () -> []) (fun () -> None) (fun _ -> []) with
    | [ Refused("Move `double` to another module", RefactoringKind.Move, reason) ] ->
        Assert.Equal("The file is in no package, so there is no other module to move it to", reason)
    | other -> failwithf "%A" other

[<Fact>]
let ``Refused for a definition attached to a type of its module, which moves only with the type`` () =
    let points =
        withFinalNewline """module points

export type Point = (x: int, y: int)

export def Point.show: Point -> string = { p ->
  "point"
}"""
    Assert.Equal(
        "`Point.show` is attached to `Point`, and moves only with it: move the type",
        refusedWith [ "points.nyx", points; "shapes.nyx", shapes ] "points.nyx" "Point.show" 0 "Move `Point.show` to another module"
    )

[<Fact>]
let ``Refused where the def uses a def its module doesn't export`` () =
    let numbers =
        withFinalNewline """module numbers

def helper: int -> int = { n ->
  n + 1
}

export def next: int -> int = { n ->
  helper(n)
}"""
    Assert.Equal(
        "`next` uses `helper`, which `numbers` doesn't export: export it, or move it first",
        refusedWith [ "numbers.nyx", numbers; "shapes.nyx", shapes ] "numbers.nyx" "next" 0 "Move `next` to `shapes`"
    )

[<Fact>]
let ``Refused where the other module has the name already`` () =
    let numbers = withFinalNewline """module numbers

export def area: int -> int = { n ->
  n + 1
}"""
    Assert.Equal("`shapes` has a `area` already", refusedWith [ "numbers.nyx", numbers; "shapes.nyx", shapes ] "numbers.nyx" "area" 0 "Move `area` to `shapes`")

[<Fact>]
let ``Refused where the old module still uses a def it doesn't export`` () =
    let numbers =
        withFinalNewline """module numbers

def twice: int -> int = { n ->
  n * 2
}

export def four = twice(2)"""
    Assert.Equal(
        "`numbers` still uses `twice`, which would have to be exported from `shapes`: export it first",
        refusedWith [ "numbers.nyx", numbers; "shapes.nyx", shapes ] "numbers.nyx" "twice" 0 "Move `twice` to `shapes`"
    )

[<Fact>]
let ``Refused where a file uses the def through an alias of its old module`` () =
    let main = withFinalNewline """module main

import geometry as g

def twice = g.double(2)"""
    Assert.Equal(
        "main.nyx uses `double` through the alias `g` of `geometry`: import it by name there first",
        refusedWith [ "geometry.nyx", geometry; "shapes.nyx", shapes; "main.nyx", main ] "geometry.nyx" "double" 0 "Move `double` to `shapes`"
    )

[<Fact>]
let ``Refused where the move would make the imports a cycle`` () =
    let numbers =
        withFinalNewline """module numbers

export def one = 1

export def two = one + one

def three = two + one"""
    let sums = withFinalNewline """module sums

import numbers as (two)

export def four = two + two"""
    let reason = refusedWith [ "numbers.nyx", numbers; "sums.nyx", sums ] "numbers.nyx" "two" 0 "Move `two` to `sums`"
    Assert.Equal("The imports would make a cycle: `sums` imports `numbers` imports `sums`", reason)
