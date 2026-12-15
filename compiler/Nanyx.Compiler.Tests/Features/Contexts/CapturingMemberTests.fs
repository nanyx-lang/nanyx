module Nanyx.Compiler.Tests.Features.CapturingMembers

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A context's member marked `@resumes(#never | #once | #many)` is a capturing one (#4128, see `Resumes`): its type
// declares its continuation as its last parameter, a call leaves the continuation out, and the handler a `use` gives
// is checked against the declared type, its answer being what the `use` gives.

let private dice =
    """context Dice = (
  answer: type
  @resumes(#many)
  roll: [c] (int, ([c] int -> answer)) -> answer
)

def attack: [Dice] () -> int = {
  roll(20) + roll(6)
}
"""

[<Fact>]
let ``A call of a capturing member leaves its continuation out, and has the type the continuation takes`` () =
    let typed = compileClean (normalized dice)
    Assert.Equal("() -> int", asciiTypeIn typed "attack")

[<Fact>]
let ``A member of each resumption checks, one that takes nothing and one that gives nothing among them`` () =
    let source =
        normalized """context Coroutine = (
  answer: type
  @resumes(#once)
  pause: [c] ((), ([c] () -> answer)) -> answer
  @resumes(#never)
  stop: [c] (string, ([c] () -> answer)) -> answer
  @resumes(#many)
  pick: [c] ([c] bool -> answer) -> answer
)

def run: [Coroutine] int -> int = { n ->
  pause()
  if pick() then stop("done")
  n + 1
}
"""
    Assert.Equal("int -> int", asciiTypeIn (compileClean source) "run")

[<Fact>]
let ``A use gives what its handler does, which the code it handles fixes`` () =
    let source =
        normalized dice
        + normalized """
def faces: int -> list(int) = { sides ->
  seq[1..sides] \seq.toList
}

def highest: () -> string = {
  use Dice(roll = { sides, k -> k(sides) }) in "at most {attack()}"
}

def outcomes: ([Dice] () -> a) -> list(a) = { body ->
  use Dice(roll = { sides, k -> faces(sides) \list.flatMap { n -> k(n) } }) in [body()]
}

def refused: () -> int = {
  use Dice(roll = { sides, k -> 0 })
  attack()
}

def all = outcomes({ attack() })
"""
    let typed = compileClean source
    Assert.Equal("() -> string", asciiTypeIn typed "highest")
    Assert.Equal("([Dice(list(a))] () -> a) -> list(a)", asciiTypeIn typed "outcomes")
    Assert.Equal("() -> int", asciiTypeIn typed "refused")
    Assert.Equal("list(int)", asciiTypeIn typed "all")

[<Fact>]
let ``A handler whose answer isn't what the handled code gives is a type mismatch`` () =
    let source =
        normalized dice
        + normalized """
def wrong: () -> int = {
  use Dice(roll = { sides, k -> "no" }) in attack()
}
"""
    // The instance is checked against the declaration, and the handler again where the `use` is read as calls of the
    // prelude (see `ResumingUses`), so the mismatch is reported at each.
    let diagnostics = (Compiler.compile source).Diagnostics
    Assert.Equal<string list>([ "Dice(roll = { sides, k -> \"no\" })"; "{ sides, k -> \"no\" }" ], diagnostics |> List.map (spanOf >> textAt source))
    Assert.All(diagnostics, fun diagnostic -> Assert.Equal(DiagnosticCodes.TypeMismatch.Code, diagnostic.Code))

[<Fact>]
let ``A call that passes the continuation gives one argument too many`` () =
    let source =
        normalized dice
        + normalized """
def passes: [Dice] () -> int = {
  roll(6, { n -> n })
}
"""
    let code, message, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.ArgumentCount.Code, code)
    Assert.Equal("6, { n -> n }", text)
    Assert.Equal("'roll' takes 1 argument, but this call gives 2", message)

[<Fact>]
let ``A capturing member of an imported context is called without its continuation`` () =
    let declares =
        normalized """export context Dice = (
  answer: type
  @resumes(#many)
  roll: [c] (int, ([c] int -> answer)) -> answer
)
"""
    let calls =
        normalized """import mod

def attack: [Dice] () -> int = {
  roll(20) + roll(6)
}

def highest: () -> int = {
  use Dice(roll = { sides, k -> k(sides) }) in attack()
}
"""
    let result = compileImporting declares calls
    Assert.True(result.Diagnostics.IsEmpty, $"Unexpected diagnostics: %A{result.Diagnostics}")

[<Fact>]
let ``A resumption the attribute does not have is NYX0059 at the attribute`` () =
    let source =
        normalized """context Dice = (
  answer: type
  @resumes(#twice)
  roll: [c] (int, ([c] int -> answer)) -> answer
)
"""
    let code, message, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.UnknownResumption.Code, code)
    Assert.Equal("@resumes(#twice)", text)
    Assert.Equal("It is one of `#never`, `#once`, `#many`", message)

[<Fact>]
let ``The attribute with no resumption is NYX0059`` () =
    let source =
        normalized """context Dice = (
  answer: type
  @resumes
  roll: [c] (int, ([c] int -> answer)) -> answer
)
"""
    let code, _, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.UnknownResumption.Code, code)
    Assert.Equal("@resumes", text)

[<Fact>]
let ``A capturing member whose last parameter isn't a function is NYX0060`` () =
    let source =
        normalized """context Dice = (
  @resumes(#once)
  roll: int -> int
)
"""
    let code, message, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.ResumesMemberType.Code, code)
    Assert.Equal("@resumes(#once)", text)
    Assert.Contains("its last parameter isn't a function", message)

[<Fact>]
let ``A capturing member whose result isn't its continuation's is NYX0060`` () =
    let source =
        normalized """context Dice = (
  answer: type
  @resumes(#once)
  roll: [c] (int, ([c] int -> answer)) -> int
)
"""
    let code, message, _ = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.ResumesMemberType.Code, code)
    Assert.Contains("its result isn't its continuation's", message)

[<Fact>]
let ``The attribute before a def is an unknown attribute`` () =
    let source =
        normalized """@resumes(#once)
def f: int -> int = { x -> x }
"""
    let code, _, _ = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.UnknownAttribute.Code, code)

// A `use` of an instance whose capturing member resumes at most once is read as a block run under a prompt (#4129,
// see `ResumingUses`), which ties the continuation's contexts to those of the code handled.

let private coroutine =
    """context Coroutine = (
  answer: type
  @resumes(#once)
  pause: [c] (string, ([c] () -> answer)) -> answer
)

def work: [Coroutine, Console] () -> int = {
  println("working")
  pause("one")
  5
}
"""

[<Fact>]
let ``A continuation a handler keeps is of a type that requires what the handled code does`` () =
    let source =
        normalized coroutine
        + normalized """
type Step = #paused(string, ([Console] () -> Step)) | #done(int)

def begin: [Console] () -> Step = {
  use Coroutine(pause = { why, k -> #paused(why, { k(()) }) }) in #done(work())
}
"""
    Assert.Equal("() -> Step", asciiTypeIn (compileClean source) "begin")

[<Fact>]
let ``A continuation kept at a type that requires less than the handled code is NYX0227 at its handler`` () =
    let source =
        normalized coroutine
        + normalized """
type Step = #paused(string, (() -> Step)) | #done(int)

def begin: [Console] () -> Step = {
  use Coroutine(pause = { why, k -> #paused(why, { k(()) }) }) in #done(work())
}
"""
    let code, message, text = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.ContextsNotAllowed.Code, code)
    Assert.Equal("{ why, k -> #paused(why, { k(()) }) }", text)
    Assert.Contains("'[Console] () -> Step' is given where '() -> Step' is expected", message)

[<Fact>]
let ``A use statement of a capturing instance handles the rest of its block, whose value is the handler's answer`` () =
    let source =
        normalized coroutine
        + normalized """
def begin: [Console] () -> string = {
  println("before")
  use Coroutine(pause = { why, k -> "{why}, then {k(())}" })
  "{work()}"
}
"""
    Assert.Equal("() -> string", asciiTypeIn (compileClean source) "begin")
