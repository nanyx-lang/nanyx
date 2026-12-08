module Nanyx.Compiler.Tests.Features.InstanceMemberContexts

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// An instance built from a type's attached definitions may have a definition that requires more contexts than its
// member's type declares, as a `loop` that requires `Memory` does for `Iterable`'s `loop: [k] ...`. Those contexts are
// required where the instance is found, as a call to the definition would require them (#3997).

let private cells =
    """type Cells = protected (items: list(int))

def Cells.loop: [Memory, k] Cells, ([k] int -> #continue | r) -> #done | r = { c, f -> list.loop(c.items, f) }

def firstOf: [Iterable(c, elem = int)] c -> int = { xs ->
  match loop(xs, { x -> #found(x) })
    | #found(x) -> x
    | #done -> 0
}
"""

let private stream =
    """type Stream(a) = [k] protected (next: [k] () -> #next(a, Stream(a)) | #done)

def Stream.loop: [c, k] ([c] Stream(a)), ([k] a -> #continue | r) -> #done | r = { s, f ->
  match s.next()
    | #next(x, rest) ->
      match f(x)
        | #continue -> Stream.loop(rest, f)
        | stopped -> stopped
    | #done -> #done
}

def firstOf: [Iterable(c, elem = int)] c -> int = { xs ->
  match loop(xs, { x -> #found(x) })
    | #found(x) -> x
    | #done -> 0
}
"""

[<Fact>]
let ``a scoped context an instance's definition requires is required where the instance is found`` () =
    let source = cells + "\ndef pureLooking: Cells -> int = { c -> firstOf(c) }\n"
    let code, message, at = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Contains("'firstOf' requires the scoped context 'Memory', which 'pureLooking' does not declare", message)
    Assert.Equal("firstOf", at)

[<Fact>]
let ``a def that declares the instance's context, or is inferred, may find it`` () =
    let types =
        definedTypes (
            cells
            + """
def declared: [Memory] Cells -> int = { c -> firstOf(c) }

def inferred = { (c: Cells) -> firstOf(c) }

def inBlock: Cells -> int = { c -> memory { firstOf(c) } }
"""
        )
    Assert.Equal("[Memory] Cells -> int", Unifier.tyToString types.["inferred"])

[<Fact>]
let ``a for loop over a collection whose loop requires a context requires it, naming the loop`` () =
    let source = cells + "\ndef walk: Cells -> () = { c ->\n  for c | x -> ()\n}\n"
    let code, message, _ = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Contains("'Cells.loop' requires the scoped context 'Memory', which 'walk' does not declare", message)

[<Fact>]
let ``the contexts a type generic in contexts carries are required where its instance is found`` () =
    let source = stream + "\ndef sneaky: ([Console] Stream(int)) -> int = { s -> firstOf(s) }\n"
    let code, message, at = onlyDiagnostic source
    Assert.Equal(DiagnosticCodes.UndeclaredContext.Code, code)
    Assert.Contains("'firstOf' requires the context 'Console', which 'sneaky' does not declare", message)
    Assert.Equal("firstOf", at)

[<Fact>]
let ``a pure value of a type generic in contexts requires nothing where its instance is found`` () =
    definedTypes (
        stream
        + """
def pureStream: Stream(int) = Stream(next = { #done })

def first: Stream(int) -> int = { s -> firstOf(s) }

def loud: [Console] ([Console] Stream(int)) -> int = { s -> firstOf(s) }
"""
    )
    |> ignore
