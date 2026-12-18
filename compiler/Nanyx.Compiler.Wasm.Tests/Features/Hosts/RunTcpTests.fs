/// The console host and the HTTP host provide `Tcp`, from `nanyx/tcp`, on the runtime's own import `nanyx:tcp`, so a
/// client for a network protocol can be a package (#3428, see docs/src/content/deep-dives/hosts.md).
module TranspilerWasmTests.Features.Hosts.Tcp

open System
open System.IO
open Xunit
open TranspilerWasmTestHelpers

/// A test server's answer: the line it was sent, said back.
let private sayBack (line: string) = Some $"you said: {line}"

/// Nanyx that talks to the server on `port` with `talk`, which writes a line and reads the reply, three bytes at a
/// time, so that a reply takes several reads, until its end of line.
let private talking (port: int) =
    $"""import nanyx/tcp as tcp & (Connection, Tcp)

def textOf: Array(UInt8) -> string = {{ bytes ->
  match string.fromUtf8(bytes)
    | #some(text) -> text
    | #invalidUtf8 -> "?"
}}

--| The line `connection` gives, after `kept`, the bytes read before.
def lineFrom: [Async, Tcp] Connection, Array(UInt8) -> string = {{ connection, kept ->
  if string.contains(textOf(kept), "\n") then textOf(kept) else
    match tcp.read(connection, 3)
      | #some(more) ->
        if array.isEmpty(more)
          then textOf(kept) ++ "(closed)"
          else lineFrom(connection, Array[...kept, ...more])
      | e -> "{{e}}"
}}

def talk: [Async, Tcp] string -> string = {{ line ->
  match tcp.connect("localhost", {port})
    | #some(connection) ->
      match tcp.write(connection, string.toUtf8(line ++ "\n"))
        | #ok ->
          def reply = lineFrom(connection, Array[])
          tcp.close(connection)
          string.trimEnd(reply)
        | e -> "{{e}}"
    | e -> "{{e}}"
}}
"""

/// What `nanyx run` gives for the script `source`, saved as `main.nyx` in a directory of its own.
let private run (source: string) =
    use directory = new TempDirectory()
    File.WriteAllText(Path.Combine(directory.Path, "main.nyx"), source.ReplaceLineEndings "\n")
    let outcome = nanyxIn directory.Path [ "run"; "--check-memory"; "main.nyx" ]
    { outcome with StandardOutput = outcome.StandardOutput.ReplaceLineEndings "\n" }

[<Fact>]
let ``A program under the console host connects to a server, writes a line and reads the reply`` () =
    use server = new TestTcpServer(sayBack)
    run (talking server.Port + "\nprintln(talk(\"héllo\"))\nprintln(talk(\"again\"))\n")
    |> assertPrinted "you said: héllo\nyou said: again\n"

[<Fact>]
let ``A read once the server has closed the connection gives no bytes`` () =
    use server = new TestTcpServer(fun _ -> None)
    run (talking server.Port + "\nprintln(talk(\"bye\"))\n")
    |> assertPrinted "(closed)\n"

[<Fact>]
let ``A connection to a port nothing listens on is #connectionFailed`` () =
    run (talking (freePort ()) + "\nprintln(string.startsWith(talk(\"anyone?\"), \"#connectionFailed\"))\n")
    |> assertPrinted "true\n"

[<Fact>]
let ``Tasks run while a connection waits for its reply`` () =
    use server = new TestTcpServer(sayBack)
    run (
        talking server.Port
        + """
def both: [Async, Console, Tcp] () -> () = { _ ->
  def reply = start({ _ -> talk("first") })
  println("while it waits")
  println(await(reply))
}

both()
"""
    )
    |> assertPrinted "while it waits\nyou said: first\n"

/// A handler that asks the server on `port` what the request's path says back, and answers with its reply.
let private asking (port: int) =
    $"module main\n\n{talking port}\n@entry\ndef main: [Async, Tcp] Request -> Response = {{ request ->\n  Response.text(200, talk(Request.path(request)))\n}}\n"

[<Fact>]
let ``A handler under the HTTP host connects to a server, and its trace replays without the server`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    let traced =
        use server = new TestTcpServer(sayBack)
        writeHttpHostPackage directory.Path port (asking server.Port)
        servingWith [] [] directory.Path port (fun client ->
            let response = client.GetAsync("/ada").GetAwaiter().GetResult()
            Assert.Equal("you said: /ada", response.Content.ReadAsStringAsync().GetAwaiter().GetResult()))
        |> ignore
        Nanyx.Runtime.Recording.TraceStore.list directory.Path None
        |> List.find (fun trace -> trace.Header.Start = Nanyx.Runtime.Recording.Request("GET", "/ada"))
    // The server is gone: what the connection read comes from the trace, through the handler as it is now.
    let main = Path.Combine(directory.Path, "src", "main.nyx")
    File.WriteAllText(main, File.ReadAllText(main).Replace("Response.text(200, talk(", "Response.text(200, \"replayed \" ++ talk("))
    let replayed = nanyxIn directory.Path [ "traces"; "replay"; traced.Path ]
    Assert.True(replayed.ExitCode = 0, replayed.StandardError + replayed.StandardOutput)
    Assert.Contains("replayed you said: /ada", replayed.StandardOutput)
    // A handler that writes something else to the connection than it did diverges there.
    File.WriteAllText(main, File.ReadAllText(main).Replace("talk(Request.path(request))", "talk(\"other\")"))
    let diverged = nanyxIn directory.Path [ "traces"; "replay"; traced.Path ]
    Assert.Equal(1, diverged.ExitCode)
    Assert.Contains("nanyx:tcp.write", diverged.StandardOutput + diverged.StandardError)

[<Fact>]
let ``A component build of a program that requires Tcp is NYX0237, naming it, and a core build isn't`` () =
    use directory = new TempDirectory()
    writeHttpHostPackage directory.Path (freePort ()) (asking 6379)
    let built = nanyxIn directory.Path [ "build"; "--release" ]
    let output = built.StandardOutput + built.StandardError
    Assert.Equal(1, built.ExitCode)
    Assert.Contains("NYX0237", output)
    Assert.Contains("it doesn't provide 'Tcp'", output)
    let core = nanyxIn directory.Path [ "build"; "--release"; "--core" ]
    Assert.True(core.ExitCode = 0, core.StandardError + core.StandardOutput)
