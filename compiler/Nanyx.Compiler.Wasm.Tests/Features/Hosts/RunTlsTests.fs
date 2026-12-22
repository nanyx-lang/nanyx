/// `tcp.secure` puts TLS over a connection the console host or the HTTP host opened, on the runtime's `nanyx:tcp`,
/// checking the server's certificate as the program says (see docs/src/content/deep-dives/hosts.md).
module TranspilerWasmTests.Features.Hosts.Tls

open System
open System.IO
open System.Net
open System.Net.Security
open System.Net.Sockets
open System.Security.Cryptography
open System.Security.Cryptography.X509Certificates
open Xunit
open TranspilerWasmTestHelpers

/// A certificate for `localhost` that signs itself, with its private key, made once for the tests.
let private certificate =
    lazy
        (use key = ECDsa.Create(ECCurve.NamedCurves.nistP256)
         let request = CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256)
         let names = SubjectAlternativeNameBuilder()
         names.AddDnsName "localhost"
         request.CertificateExtensions.Add(names.Build())
         request.CertificateExtensions.Add(X509BasicConstraintsExtension(true, false, 0, true))
         use made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays -1.0, DateTimeOffset.UtcNow.AddDays 1.0)
         // Loaded again from its PKCS #12 form, as a server on Windows needs to use its key.
         X509CertificateLoader.LoadPkcs12(made.Export X509ContentType.Pkcs12, null))

/// The certificate as PEM text, written as a Nanyx string literal.
let private authority () =
    certificate.Value.ExportCertificatePem().ReplaceLineEndings("\\n")

/// A TLS server on a port of its own on this machine, for as long as it is held, showing `certificate`, that says back
/// each line a connection sends.
type private TestTlsServer() =
    let listener = new TcpListener(IPAddress.Loopback, 0)
    do listener.Start()
    let serve (client: TcpClient) =
        try
            use client = client
            use stream = new SslStream(client.GetStream())
            stream.AuthenticateAsServer(certificate.Value)
            use reader = new StreamReader(stream, Text.Encoding.UTF8)
            use writer = new StreamWriter(stream, Text.UTF8Encoding false, AutoFlush = true)
            let rec answering () =
                match reader.ReadLine() with
                | null -> ()
                | line ->
                    writer.Write $"you said: {line}\n"
                    answering ()
            answering ()
        with _ -> ()
    let accepting =
        Threading.Thread(
            (fun () ->
                try
                    while true do
                        let client = listener.AcceptTcpClient()
                        Threading.Thread((fun () -> serve client), IsBackground = true).Start()
                with _ -> ()),
            IsBackground = true)
    do accepting.Start()

    /// The port it listens on, on `localhost`.
    member _.Port = (listener.LocalEndpoint :?> IPEndPoint).Port

    interface IDisposable with
        member _.Dispose() = listener.Stop()

/// Nanyx that talks to the TLS server on `port` with `talk`, which secures the connection as the server `name`,
/// checking its certificate as `trust` says, then writes a line and reads the reply.
let private talking (port: int) (name: string) (trust: string) =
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
      match tcp.secure(connection, "{name}", {trust})
        | ok ->
          match tcp.write(connection, string.toUtf8(line ++ "\n"))
            | ok ->
              def reply = lineFrom(connection, Array[])
              tcp.close(connection)
              string.trimEnd(reply)
            | e -> "{{e}}"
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
let ``A program secures a connection against an authority it gives, and reads and writes through TLS`` () =
    use server = new TestTlsServer()
    run (talking server.Port "localhost" $"#authority(\"{authority ()}\")" + "\nprintln(talk(\"héllo\"))\nprintln(talk(\"again\"))\n")
    |> assertPrinted "you said: héllo\nyou said: again\n"

[<Fact>]
let ``A certificate the system doesn't trust is #other`` () =
    use server = new TestTlsServer()
    run (talking server.Port "localhost" "#system" + "\nprintln(string.startsWith(talk(\"hi\"), \"#other\"))\n")
    |> assertPrinted "true\n"

[<Fact>]
let ``A certificate for another name is #other, though its authority is trusted`` () =
    use server = new TestTlsServer()
    run (talking server.Port "example.com" $"#authority(\"{authority ()}\")" + "\nprintln(string.startsWith(talk(\"hi\"), \"#other\"))\n")
    |> assertPrinted "true\n"

[<Fact>]
let ``#unchecked encrypts without checking the certificate`` () =
    use server = new TestTlsServer()
    run (talking server.Port "anything" "#unchecked" + "\nprintln(talk(\"hi\"))\n")
    |> assertPrinted "you said: hi\n"

[<Fact>]
let ``Securing a connection to a server that doesn't speak TLS is #other`` () =
    use server = new TestTcpServer(fun _ -> None)
    run (talking server.Port "localhost" "#unchecked" + "\nprintln(string.startsWith(talk(\"hi\"), \"#other\"))\n")
    |> assertPrinted "true\n"

[<Fact>]
let ``A handler's trace of a secured connection replays without the server`` () =
    use directory = new TempDirectory()
    let port = freePort ()
    let traced =
        use server = new TestTlsServer()
        let talk = talking server.Port "localhost" "#unchecked"
        let main =
            $"module main\n\n{talk}\n@entry\ndef main: [Async, Tcp] Request -> Response = {{ request ->\n  Response.text(200, talk(Request.path(request)))\n}}\n"
        writeHttpHostPackage directory.Path port main
        servingWith [] [] directory.Path port (fun client ->
            let response = client.GetAsync("/ada").GetAwaiter().GetResult()
            Assert.Equal("you said: /ada", response.Content.ReadAsStringAsync().GetAwaiter().GetResult()))
        |> ignore
        Nanyx.Runtime.Recording.TraceStore.list directory.Path None
        |> List.find (fun trace -> trace.Header.Start = Nanyx.Runtime.Recording.Request("GET", "/ada"))
    let replayed = nanyxIn directory.Path [ "traces"; "replay"; traced.Path ]
    Assert.True(replayed.ExitCode = 0, replayed.StandardError + replayed.StandardOutput)
    Assert.Contains("you said: /ada", replayed.StandardOutput)
