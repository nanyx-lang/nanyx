using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// Defaults and <c>?</c> in the editor (#3515): hover writes a def or a type with them, but for a def used as a value; a
/// field written wrong is reported as a defaulted one it most likely means; and, when asked for, an inlay hint after a
/// literal or a call says what fills in what it leaves out.
/// </summary>
public sealed class DefaultsTests : LanguageServerTestBase
{
    private const string Source =
        "type Options = (url: string, timeout: int = 30, repository?: string)\r\n" +
        "def join: (list(string), sep: string = \", \") -> string = { items, sep -> string.join(items, sep) }\r\n" +
        "def o = Options(url = \"x\")\r\n" +
        "def s = join([\"a\"])\r\n" +
        "def j = join\r\n";

    [Fact]
    public async Task Hover_writes_a_types_and_a_defs_defaults_and_optional_fields()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("defaults-hover.nyx"));
        Open(uri, Source);
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var type = await HoverAt(uri, 2, 9);
        Assert.Contains("type Options = (url: string, timeout: int = 30, repository?: string)", type?.Contents.MarkupContent?.Value);

        var call = await HoverAt(uri, 3, 9);
        Assert.Contains("def join: (list(string), sep: string = \", \") -> string", call?.Contents.MarkupContent?.Value);

        // Used as a value, `join` is given every argument.
        var value = await HoverAt(uri, 4, 9);
        Assert.Contains("def join: (list(string), sep: string) -> string", value?.Contents.MarkupContent?.Value);
    }

    [Fact]
    public async Task A_field_written_wrong_is_reported_as_the_defaulted_field_it_most_likely_means()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("defaults-misspelt.nyx"));
        Open(uri, "type Options = (url: string, timeout: int = 30)\r\ndef o = Options(url = \"x\", timout = 5)\r\n");
        var diagnostic = Assert.Single((await NextPublished(uri)).Diagnostics!);
        Assert.Contains("did you mean 'timeout'?", diagnostic.Message.String);
    }

    [Fact]
    public async Task Inlay_hints_show_what_fills_in_what_a_literal_or_a_call_leaves_out_only_when_asked_for()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("defaults-hints.nyx"));
        Open(uri, Source);
        Assert.Empty((await NextPublished(uri)).Diagnostics!);
        Assert.DoesNotContain((await InlayHintsIn(uri, new Range(0, 0, 5, 0))), hint => hint.Label.String?.Contains(" = ") == true);

        await RestartWithAsync(TestSettings with { DefaultHints = true });
        Open(uri, Source);
        Assert.Empty((await NextPublished(uri)).Diagnostics!);
        var hints = (await InlayHintsIn(uri, new Range(0, 0, 5, 0))).Where(hint => hint.Label.String?.Contains(" = ") == true);
        Assert.Equal(
            [(new Position(2, 26), "timeout = 30, repository? = #none"), (new Position(3, 19), "sep = \", \"")],
            hints.Select(hint => (hint.Position, hint.Label.String)));
    }
}