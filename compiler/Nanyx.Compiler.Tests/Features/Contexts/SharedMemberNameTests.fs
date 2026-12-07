module Nanyx.Compiler.Tests.Features.SharedMemberNames

open Xunit
open NyxCompiler
open Nanyx.Compiler.Tests.TestSupport

// A call that requires a context without parameters whose member is in scope by its name as another context's, where
// both are available, is an error for now: the backend passes such a member by its name alone, so it would pass the
// other's (#3480).

let private sock = """context Sock = (
  write: (int, string) -> ()
  close: int -> ()
)
"""

let private sharedMember (result: CompileResult) =
    result.Diagnostics |> List.filter (fun diagnostic -> diagnostic.Code = DiagnosticCodes.ContextsShareMember.Code)

[<Fact>]
let ``A call that requires a context declared beside another with a member of the same name is an error naming both`` () =
    let source = sock + """
def go: [Console, Sock] () -> () = { _ ->
  write(1, "x")
  println("done")
}
"""
    let result = Compiler.compile source
    let diagnostic = Assert.Single(result.Diagnostics)
    Assert.Equal(DiagnosticCodes.ContextsShareMember.Code, diagnostic.Code)
    Assert.Contains("'println' requires the context 'Console', but 'write' here is the member of 'Sock'", diagnostic.Message)

[<Fact>]
let ``A call under a use of a context with a member of the host's context's name is an error`` () =
    let source = sock + """
def go: [Console, Sock] () -> () = { _ -> close(1) }

@entry
def main = {
  use Sock(write = { n, s -> () }, close = { _ -> () })
  go()
}
"""
    let result = compileWithConsoleCore source
    let diagnostic = Assert.Single(sharedMember result)
    Assert.Contains("'go' requires the context 'Console'", diagnostic.Message)

[<Fact>]
let ``A context with no member of another's name beside it is no error`` () =
    let source = """context Sock = (send: (int, string) -> ())

def go: [Console, Sock] () -> () = { _ ->
  send(1, "x")
  println("done")
}
"""
    compileClean source |> ignore

[<Fact>]
let ``A context whose members another in scope has, where it is not available itself, is still served by them`` () =
    let source = """context Say = (say: string -> ())
context Speak = (say: string -> ())

def needSay: [Say] () -> () = { say("x") }

def viaSpeak: [Speak] () -> () = { needSay() }
"""
    Assert.Empty(sharedMember (Compiler.compile source))
