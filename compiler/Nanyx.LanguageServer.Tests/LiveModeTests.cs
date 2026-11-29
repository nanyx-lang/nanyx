using Nanyx.LanguageServer.Handlers;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// <c>nanyx/liveMode</c>: a document's entry point and the contexts it requires, which the extension's Live mode view
/// shows (#2055). Which entry points there are is <c>LiveMode</c>'s, tested in the compiler's tests.
/// </summary>
public sealed class LiveModeTests : LanguageServerTestBase
{
    private async Task<LiveModeResult> LiveMode(string name, string text)
    {
        var uri = DocumentUri.From($"untitled:{name}");
        Open(uri, text);
        await NextPublished(uri);
        return await _client
            .SendRequest(LiveModeHandler.Method, new LiveModeParams { TextDocument = new TextDocumentIdentifier(uri) })
            .Returning<LiveModeResult>(_cancellation.Token);
    }

    [Fact]
    public async Task A_script_that_prints_is_an_entry_point_that_needs_Console()
    {
        var live = await LiveMode("prints.nyx", "println(\"hi\")\n");

        Assert.Equal("statements", live.Entry);
        Assert.Equal(["Console"], live.Contexts);
    }

    [Fact]
    public async Task A_script_that_reads_its_arguments_needs_Env()
    {
        var live = await LiveMode("arguments.nyx", "println(\"{args()}\")\n");

        Assert.Contains("Env", live.Contexts);
    }

    [Fact]
    public async Task A_file_with_nothing_to_run_has_no_entry_point()
    {
        var live = await LiveMode("nothing.nyx", "def answer = 42\n");

        Assert.Null(live.Entry);
        Assert.Empty(live.Contexts);
    }
}
