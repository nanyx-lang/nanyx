/// A host may provide a context with type arguments to the functions of its entry: a function the program passes in its
/// entry's record, which requires it at the program's own types, is given the host's instance where the host calls it,
/// as one that requires a context with none is (#3703).
module TranspilerWasmTests.Features.Hosts.HostGenericContext

open System.IO
open Xunit
open TranspilerWasmTestHelpers

/// A host, acme.queue.host, whose entry is a record of a model, an `update` that may queue messages for itself with
/// `later`, its first message, and what to exit with: it gives `update` each message in turn, and exits with what
/// `result` makes of the last model. `Later(a)` is its context, at the type of the program's messages.
let private writeHost (directory: TempDirectory) =
    directory.Write
        "host/acme.queue.host.nyxp"
        """(package = (name = "acme.queue.host", version = "0.1.0", host = (root = "queue.host", prelude = "queue.prelude")))
"""
    directory.Write
        "host/queue.prelude.nyx"
        """export module queue.prelude

export queue.host (Later, later)
"""
    directory.Write
        "host/queue.host.nyx"
        """export module queue.host

import nanyx/host

@extern("wasi_snapshot_preview1", "proc_exit")
def exitWith: [HostRuntime] Int32 -> ()

--| Queues a message for `update`.
export context Later(a) = (startLater: (() -> a) -> ())

--| Queues what `work` gives for `update`.
export def later: [Later(a)] (() -> a) -> () = { work -> startLater(work) }

--| The host's side of `Later`: the next message queued, if there is one.
context Queued(a) = (nextQueued: () -> #some(a) | #none)

def drain: [Later(a), Queued(a)] m, ([Later(a)] (m, a) -> m) -> m = { model, update ->
  match nextQueued()
    | #some(message) -> drain(update(model, message), update)
    | #none -> model
}

export def run
  : [HostRuntime]
    (init: m, update: [Later(a)] (m, a) -> m, first: a, result: m -> int) -> ()
  = { app ->
    memory {
      mut queued = [app.first]

      use Later(startLater = { work -> queued := queued ++ [work()] })

      use Queued(
        nextQueued = { _ ->
          match queued
            | [message, ...rest] ->
              queued := rest
              #some(message)
            | [] -> #none
        }
      )

      def last = drain(app.init, app.update)

      match int.toInt32(app.result(last))
        | #some(code) -> exitWith(code)
        | #outOfRange -> exitWith(Int32.fromInt(1))
    }
  }
"""

/// What `nanyx run` gives for the app whose source is `main`, under the queue host.
let private runApp (main: string) =
    use directory = new TempDirectory()
    writeHost directory
    directory.Write
        "app/app.nyxp"
        """(package = (name = "app", version = "0.1.0"), host = (package = "acme.queue.host", from = #path("../host")))
"""
    directory.Write "app/main.nyx" main
    nanyxIn (Path.Combine(directory.Path, "app")) [ "run" ]

[<Fact>]
let ``A function of the entry that requires the host's Later(Msg) is given the host's instance`` () =
    let outcome =
        runApp
            """module main

type Msg = #start | #add(int)

def update: [Later(Msg)] int, Msg -> int = { total, msg ->
  match msg
    | #start ->
      later({ #add(2) })
      later({ #add(3) })
      total
    | #add(n) -> total + n
}

@entry
def main = (init = 10, update = update, first = #start, result = { total -> total })
"""
    Assert.Equal("", outcome.StandardError)
    // 10, and the 2 and the 3 the first message queued.
    Assert.Equal(15, outcome.ExitCode)

[<Fact>]
let ``A use of Later in the program is found where its function is named, as before`` () =
    let outcome =
        runApp
            """module main

type Msg = #start | #add(int)

def update: [Later(Msg)] int, Msg -> int = { total, msg ->
  match msg
    | #start ->
      later({ #add(2) })
      total
    | #add(n) -> total + n
}

--| The entry, whose `update` is named where the program's own `Later`, which drops what is queued, is in scope.
def entry = { _ ->
  use Later(startLater = { _ -> () })
  (init = 10, update = update, first = #start, result = { total -> total })
}

@entry
def main = entry()
"""
    Assert.Equal("", outcome.StandardError)
    Assert.Equal(10, outcome.ExitCode)
