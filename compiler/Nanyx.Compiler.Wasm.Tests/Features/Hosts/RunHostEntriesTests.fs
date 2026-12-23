/// Programs under a host that names several attributes, whose marked defs `run` takes as a record (#4339).
module TranspilerWasmTests.Features.Hosts.RunHostEntries

open Xunit
open TranspilerWasmTestHelpers

/// A host, `acme.loop.host`, that writes the view of its app's model after an update, and then calls its `finish`, if it
/// has one.
let private writeHost (directory: TempDirectory) =
    directory.Write
        "host/acme.loop.host.nyxp"
        """package = (
  name = "acme.loop.host"
  version = "0.1.0"
  host = (root = "loop.host", prelude = "loop.prelude", entries = (model = #one, update = #one, view = #one, finish = #optional))
)
dependencies = [(package = "nanyx.cli"), (package = "nanyx.cli.host")]
"""
    directory.Write "host/loop.prelude.nyx" "export module loop.prelude\n\nexport nanyx.cli/console (Console, println)\n"
    directory.Write
        "host/loop.host.nyx"
        """export module loop.host

import nanyx/host
import nanyx.cli/console as (Console, println)
import nanyx.cli.host/cli.host as console

export type App(m) = (model: m, update: ([Console] m -> m), view: (m -> string), finish?: ([Console] () -> ()))

export def run: [HostRuntime] App(m) -> () = { app ->
  console.run({ ->
    println(app.view(app.update(app.model)))
    match app.finish
      | #some(finish) -> finish()
      | #none -> ()
  })
}
"""
    directory.Write
        "app/app.nyxp"
        "(package = (name = \"app\", version = \"0.1.0\", sources = [\"src/*.nyx\"]), host = (package = \"acme.loop.host\", from = #path(\"../host\")))\n"

/// The app's model, its update, which infers that it requires `Console`, and its view, each in a module of its own, and
/// none of the three exported.
let private writeParts (directory: TempDirectory) =
    directory.Write
        "app/src/state.nyx"
        "module state\n\nexport type State = private (count: int)\n\n@model\ndef start: State = (count = 1)\n\nexport def next: State -> State = { state -> (count = state.count + 1) }\n\nexport def shown: State -> string = { state -> \"count {state.count}\" }\n"
    directory.Write "app/src/step.nyx" "module step\n\nimport state\n\n@update\ndef step = { model ->\n  println(\"updating\")\n  next(model)\n}\n"
    directory.Write "app/src/draw.nyx" "module draw\n\nimport state\n\n@view\ndef draw = { model -> shown(model) }\n"

[<Fact>]
let ``A program whose marked defs are in different modules runs`` () =
    use directory = new TempDirectory()
    writeHost directory
    writeParts directory
    let outcome = nanyxIn (System.IO.Path.Combine(directory.Path, "app")) [ "run" ]
    Assert.Equal("", outcome.StandardError)
    Assert.Equal("updating\ncount 2\n", outcome.StandardOutput)
    Assert.Equal(0, outcome.ExitCode)

[<Fact>]
let ``An optional part is passed when it is marked, in a release build too`` () =
    use directory = new TempDirectory()
    writeHost directory
    writeParts directory
    directory.Write "app/src/finish.nyx" "module finish\n\n@finish\ndef end = { -> println(\"done\") }\n"
    let app = System.IO.Path.Combine(directory.Path, "app")
    Assert.Equal("updating\ncount 2\ndone\n", (nanyxIn app [ "run" ]).StandardOutput)
    let built = nanyxIn app [ "build"; "--release" ]
    Assert.Equal("", built.StandardError)
    Assert.Equal(0, built.ExitCode)

[<Fact>]
let ``With nothing marked, run and build name the host's attributes`` () =
    use directory = new TempDirectory()
    writeHost directory
    directory.Write "app/src/a.nyx" "module a\n\nexport def one = 1\n"
    let app = System.IO.Path.Combine(directory.Path, "app")
    Assert.Contains("It has no `@model`, `@update`, `@view` or `@finish`, so there is nothing to run", (nanyxIn app [ "run" ]).StandardError)
    Assert.Contains("it has no @model, @update, @view or @finish, so no program was written", (nanyxIn app [ "build" ]).StandardOutput)
