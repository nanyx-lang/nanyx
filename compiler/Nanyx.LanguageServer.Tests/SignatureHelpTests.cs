using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// Signature help (#3515): the signature of what a call calls while its arguments are written, as hover writes it, with
/// its defaults and <c>?</c>, the parameter the cursor is in, and the named parameters still to give, those with no
/// default first.
/// </summary>
public sealed class SignatureHelpTests : LanguageServerTestBase
{
    private const string Definitions =
        "def join: (list(string), sep: string = \", \", title?: string) -> string = { items, sep, title -> string.join(items, sep) }\r\n" +
        "type Options = (url: string, timeout: int = 30, repository?: string)\r\n";

    private async Task<SignatureHelp?> SignatureHelpAt(DocumentUri uri, int line, int character) =>
        await _client.TextDocument.RequestSignatureHelp(
            new SignatureHelpParams { TextDocument = new TextDocumentIdentifier(uri), Position = new Position(line, character) },
            _cancellation.Token);

    /// <summary>Opens <paramref name="calls"/> after the definitions once they type-check, so the last good compile has them.</summary>
    private async Task<DocumentUri> OpenWith(string name, string calls)
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath(name));
        Open(uri, Definitions);
        Assert.Empty((await NextPublished(uri)).Diagnostics!);
        Change(uri, 2, Definitions + calls);
        await NextPublished(uri);
        return uri;
    }

    [Fact]
    public void Server_advertises_signature_help_opened_by_a_bracket()
    {
        var options = _client.ServerSettings.Capabilities.SignatureHelpProvider;
        Assert.NotNull(options);
        Assert.Contains("(", options.TriggerCharacters!);
    }

    [Fact]
    public async Task A_calls_signature_shows_its_defaults_and_the_parameter_the_cursor_is_in()
    {
        var uri = await OpenWith("signature-call.nyx", "def a = join([\"x\"], ");
        var help = await SignatureHelpAt(uri, 2, 20);
        var signature = Assert.Single(help!.Signatures);
        Assert.Equal("join: (list(string), sep: string = \", \", title?: string) -> string", signature.Label);
        Assert.Equal(3, signature.Parameters!.Count());
        // Past the one positional parameter, the cursor is in the first named one still to give.
        Assert.Equal(1, help.ActiveParameter);
        Assert.Equal("Still to give: `sep: string = \", \"`, `title?: string`", signature.Documentation?.MarkupContent?.Value);
    }

    [Fact]
    public async Task A_named_argument_being_written_is_the_active_parameter_and_is_not_still_to_give()
    {
        var uri = await OpenWith("signature-named.nyx", "def a = join([\"x\"], title = ");
        var help = await SignatureHelpAt(uri, 2, 28);
        Assert.Equal(2, help!.ActiveParameter);
        Assert.Equal("Still to give: `sep: string = \", \"`", Assert.Single(help.Signatures).Documentation?.MarkupContent?.Value);
    }

    [Fact]
    public async Task A_constructors_signature_lists_the_fields_with_no_default_first()
    {
        var uri = await OpenWith("signature-constructor.nyx", "def o = Options(timeout = 5, ");
        var help = await SignatureHelpAt(uri, 2, 29);
        var signature = Assert.Single(help!.Signatures);
        Assert.Equal("Options(url: string, timeout: int = 30, repository?: string)", signature.Label);
        Assert.Equal("Still to give: `url: string`, `repository?: string`", signature.Documentation?.MarkupContent?.Value);
    }

    [Fact]
    public async Task A_piped_value_is_the_first_argument()
    {
        var uri = await OpenWith("signature-pipe.nyx", "def a = [\"x\"] \\join(");
        var help = await SignatureHelpAt(uri, 2, 21);
        Assert.Equal(1, help!.ActiveParameter);
    }

    [Fact]
    public async Task Outside_a_call_there_is_no_signature()
    {
        var uri = await OpenWith("signature-none.nyx", "def a = 1 + ");
        Assert.Null(await SignatureHelpAt(uri, 2, 12));
    }

    [Fact]
    public async Task A_call_through_an_imports_alias_and_a_call_of_a_context_member_show_their_signatures()
    {
        // Neither is a name in scope written as it is: one is qualified by an import's alias, and the other is a member
        // of a context the def's signature requires (#3623).
        var directory = Directory.CreateTempSubdirectory("nanyx-signature-help-");
        try
        {
            WritePackageManifest(directory.FullName);
            File.WriteAllText(Path.Combine(directory.FullName, "shapes.nyx"), """
                module shapes

                export type Shape =
                  | #circle(float)
                  | #square(float)

                export context Logger = (log: string -> ())

                export def area: Shape -> float = { s ->
                  match s
                    | #circle(radius) -> 3.14 * radius * radius
                    | #square(side) -> side * side
                }

                """.ReplaceLineEndings("\n"));
            var uri = DocumentUri.FromFileSystemPath(Path.Combine(directory.FullName, "main.nyx"));
            Open(uri, """
                module main

                import shapes as shapes & (Shape, Logger)

                def shout: [Logger] int -> () = { n -> log("n is {n}") }

                def n = shapes.area(#circle(2.0))

                """.ReplaceLineEndings("\n"));
            Assert.Empty((await NextPublished(uri)).Diagnostics!);

            var area = await SignatureHelpAt(uri, 6, 20);
            var signature = Assert.Single(area!.Signatures);
            Assert.Equal("shapes.area: Shape -> float", signature.Label);
            Assert.Equal(0, area.ActiveParameter);

            var log = await SignatureHelpAt(uri, 4, 43);
            signature = Assert.Single(log!.Signatures);
            Assert.Equal("log: string -> ()", signature.Label);
            Assert.Equal(0, log.ActiveParameter);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
