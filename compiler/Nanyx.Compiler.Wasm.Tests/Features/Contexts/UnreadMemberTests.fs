/// A context member nothing in the module reads is lowered as a trap, so nothing it would call is lowered (#3328).
module TranspilerWasmTests.Features.Contexts.UnreadMember

open Xunit
open TranspilerWasmTestHelpers

/// A host's instance, as the console host's `provide` makes: a `use` gives each member a lambda, and `f` is passed them
/// all. `loud` is called only by `shout`'s.
let private provider =
    """
context Greeter = (
  greet: string -> string
  shout: string -> string
)

def loud = { s -> "{s}!" }

def provide: ([Greeter] () -> a) -> a = { f ->
  use Greeter(
    greet = { name -> "hello {name}" }
    shout = { s -> loud(s) }
  )

  f()
}
"""

[<Fact>]
let ``Run - a member nothing reads is not lowered, nor what only it calls`` () =
    let source = (provider + "\nprintln(provide({ _ -> greet(\"ada\") }))\n").ReplaceLineEndings "\n"
    runSource source |> assertRan "hello ada\n"
    // Without inlining, which would leave out `loud` anyway, the closure `provide` passes `f` keeps it.
    Assert.DoesNotContain("(func $script/main:loud", transpileWatNotInlined source)

[<Fact>]
let ``Run - a member read by name is lowered, with what it calls`` () =
    let source = (provider + "\nprintln(provide({ _ -> shout(greet(\"ada\")) }))\n").ReplaceLineEndings "\n"
    runSource source |> assertRan "hello ada!\n"
    Assert.Contains("(func $script/main:loud", transpileWatNotInlined source)

[<Fact>]
let ``Run - a member read only by a definition the program calls is lowered`` () =
    let program =
        """
def excited: [Greeter] string -> string = { name -> shout(greet(name)) }

println(provide({ _ -> excited("ada") }))
"""
    let source = (provider + program).ReplaceLineEndings "\n"
    runSource source |> assertRan "hello ada!\n"
