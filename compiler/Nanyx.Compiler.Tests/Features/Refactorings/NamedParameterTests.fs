module Nanyx.Compiler.Tests.Features.Refactorings.NamedParameter

open System.IO
open Xunit
open NyxCompiler
open NyxCompiler.Refactorings
open Nanyx.Formatter
open Nanyx.Compiler.Tests.TestSupport

// Make a parameter named or positional, in the signature, the lambda and every call.

/// The offers at `$$` in `marked`, a module in no package, and the source without the mark.
let private offersAt (marked: string) =
    let source, offset = unmarked marked
    let result = Compiler.compile source
    Assert.True(result.Diagnostics.IsEmpty, sprintf "%A" result.Diagnostics)
    let recompile (texts: (string * string) list) = texts |> List.map (snd >> Compiler.compile)
    source, NamedParameter.at Formatter.Options.defaults "" source result offset (fun () -> None) recompile |> List.map Offer.decided

/// The text after the offer titled `title` at `$$`, checked to compile and to be formatted.
let private rewrittenBy (title: string) (marked: string) =
    let source, offers = offersAt marked
    match offers |> List.tryPick (function Available refactoring when refactoring.Title = title -> Some refactoring | _ -> None) with
    | Some refactoring -> refactoredText source refactoring
    | None -> failwithf "expected %s, got %A" title offers

/// The reason the offer titled `title` at `$$` is refused.
let private refusal (title: string) (marked: string) =
    let _, offers = offersAt marked
    match offers |> List.tryPick (function Refused(t, RefactoringKind.Rewrite, reason) when t = title -> Some reason | _ -> None) with
    | Some reason -> reason
    | None -> failwithf "expected %s to be refused, got %A" title offers

[<Fact>]
let ``The last positional parameter becomes named, and every call passes it by name`` () =
    Assert.Equal(
        withFinalNewline
            """def weave: (string, string, glue: string) -> string = { s, pattern, glue ->
  s ++ pattern ++ glue
}

def a = weave("x", "y", glue = "z")
def b = "x" \weave("y", glue = "z")""",
        rewrittenBy
            "Make `glue` named"
            """def weave: string, string, string -> string = { s, pattern, glue$$ ->
  s ++ pattern ++ glue
}

def a = weave("x", "y", "z")
def b = "x" \weave("y", "z")
""")

[<Fact>]
let ``A parameter is made named from its type in the signature`` () =
    Assert.Equal(
        withFinalNewline
            """def greet: (string, name: string) -> string = { greeting, name ->
  greeting ++ name
}

def a = greet("Hello ", name = "Ada")""",
        rewrittenBy
            "Make `name` named"
            """def greet: string, str$$ing -> string = { greeting, name ->
  greeting ++ name
}

def a = greet("Hello ", "Ada")
""")

[<Fact>]
let ``Refused for a def's only parameter`` () =
    Assert.Equal(
        "It is the only parameter of `greet`, and a lambda's only parameter takes the whole of a record of named ones",
        refusal "Make `name` named" "def greet: string -> string = { name$$ -> name }\n\ndef a = greet(\"Ada\")\n")

[<Fact>]
let ``A named parameter becomes positional, after the positional ones`` () =
    Assert.Equal(
        withFinalNewline
            """def weave: (string, string, glue: string) -> string = { s, pattern, glue ->
  s ++ pattern ++ glue
}

def a = weave("x", "y", glue = "z")""",
        rewrittenBy
            "Make `pattern` positional"
            """def weave: (string, pattern$$: string, glue: string) -> string = { s, pattern, glue ->
  s ++ pattern ++ glue
}

def a = weave("x", pattern = "y", glue = "z")
""")

[<Fact>]
let ``The lambda's parameter and each call's argument move to its new position`` () =
    Assert.Equal(
        withFinalNewline
            """def weave: (string, string, pattern: string) -> string = { s, glue, pattern ->
  s ++ pattern ++ glue
}

def a = weave("x", "z", pattern = "y")
def b = "x" \weave("z", pattern = "y")""",
        rewrittenBy
            "Make `glue` positional"
            """def weave: (string, pattern: string, glue: string) -> string = { s, pattern, glue$$ ->
  s ++ pattern ++ glue
}

def a = weave("x", pattern = "y", glue = "z")
def b = "x" \weave(pattern = "y", glue = "z")
""")

[<Fact>]
let ``A local def's calls change too`` () =
    Assert.Equal(
        withFinalNewline
            """def main = {
  def add: (int, by: int) -> int = { n, by ->
    n + by
  }

  add(1, by = 2)
}""",
        rewrittenBy
            "Make `by` named"
            """def main = {
  def add: int, int -> int = { n, by$$ ->
    n + by
  }

  add(1, 2)
}
""")

[<Fact>]
let ``Refused for a parameter followed by positional ones`` () =
    Assert.Equal(
        "The parameters after it are positional, and a signature lists its positional parameters first: make them named first",
        refusal "Make `pattern` named" "def weave: string, string, string -> string = { s, pattern$$, glue -> s }\n")

[<Fact>]
let ``Refused where a pipe passes the parameter`` () =
    Assert.Equal(
        "A pipe passes `s`, and a pipe's value is positional",
        refusal "Make `s` named" "def exclaim: (string, mark: string) -> string = { s$$, mark -> s ++ mark }\n\ndef a = \"hi\" \\exclaim(mark = \"!\")\n")

[<Fact>]
let ``Refused where the def is passed as a value`` () =
    Assert.Equal(
        "`scale` is passed as a value, and its type would change for whatever takes it",
        refusal "Make `k` named" "def scale: int, int -> int = { n, k$$ -> n * k }\n\ndef a = scale\n")

[<Fact>]
let ``Refused for a named parameter with a default value`` () =
    Assert.Equal(
        "It has a default value, which only a named parameter can have",
        refusal "Make `by` positional" "def add: (int, by: int = 1) -> int = { n, by$$ -> n + by }\n\ndef a = add(1, by = 2)\n")

[<Fact>]
let ``Refused where an argument would move past one that calls a function that requires a context`` () =
    Assert.Equal(
        "A call's arguments would run in another order, and one of them calls a function that requires a context",
        refusal
            "Make `glue` positional"
            """context Log = (next: () -> int)

def weave: (int, pattern: int, glue: int) -> int = { s, pattern, glue$$ -> s + pattern + glue }

def total: [Log] () -> int = { () -> weave(1, pattern = next(), glue = next()) }
""")

[<Fact>]
let ``Refused for a def with no signature`` () =
    Assert.Equal(
        "`add` has no signature to name it in: write its type first",
        refusal "Make `by` named" "def add = { n, by$$ -> n + by }\n\ndef a = add(1, 2)\n")

[<Fact>]
let ``Refused where a call passes it as a trailing lambda`` () =
    Assert.Equal(
        "A call passes `f` as a trailing lambda",
        refusal "Make `f` named" "def apply: int, (int -> int) -> int = { n, f$$ -> f(n) }\n\ndef a = apply(1) { x -> x + 1 }\n")

[<Fact>]
let ``Nothing is offered away from a parameter`` () =
    let _, offers = offersAt "def add: int, int -> int = { n, by -> n +$$ by }\n"
    Assert.Empty(offers)

// A top-level def in a package: its calls in the other files change too.

let private manifest = """(package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]))"""

let private text =
    withFinalNewline """module text

export def pad: string, int -> string = { s, width ->
  s
}"""

[<Fact>]
let ``Another file of the package passes it by name`` () =
    let main =
        withFinalNewline """module main

import app/text

def a = pad("x", 3)"""
    use package = new TempPackage([ "app.nyxp", manifest; "src/text.nyx", text; "src/main.nyx", main ])
    let path = Path.GetFullPath(package.Path "src/text.nyx")
    let compile (readFile: string -> string) =
        (Package.compilePackageReading (SeededPackages.user ()) readFile path).Value
        |> List.map (fun (file, result) -> { Rename.Path = Path.GetFullPath file; Rename.Source = readFile file; Rename.Result = result })
    let files = compile File.ReadAllText
    for file in files do
        Assert.True(file.Result.Diagnostics.IsEmpty, sprintf "%A" file.Result.Diagnostics)
    let recompile (texts: (string * string) list) =
        let changed = Map.ofList texts
        let compiled = compile (fun file -> changed |> Map.tryFind (Path.GetFullPath file) |> Option.defaultWith (fun () -> File.ReadAllText file))
        texts |> List.map (fun (path, _) -> (compiled |> List.find (fun file -> file.Path = path)).Result)
    let home = files |> List.find (fun file -> file.Path = path)
    let offset = offsetOf home.Source "width ->" 0 0
    let offers = NamedParameter.at Formatter.Options.defaults path home.Source home.Result offset (fun () -> Some files) recompile |> List.map Offer.decided
    match offers |> List.find (fun offer -> fst (Offer.titleAndKind offer) = "Make `width` named") with
    | Available refactoring ->
        let texts = files |> List.map (fun file -> Path.GetFileName file.Path, refactoring.Edits |> List.filter (fun edit -> edit.Span.File = file.Path) |> applyEdits file.Source) |> Map.ofList
        Assert.Equal(
            withFinalNewline """module text

export def pad: (string, width: int) -> string = { s, width ->
  s
}""",
            texts["text.nyx"])
        Assert.Equal(
            withFinalNewline """module main

import app/text

def a = pad("x", width = 3)""",
            texts["main.nyx"])
    | other -> failwithf "%A" other
