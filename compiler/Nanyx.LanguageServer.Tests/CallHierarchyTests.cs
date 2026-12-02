using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>The call hierarchy: the calls into and out of a def.</summary>
public sealed class CallHierarchyTests : LanguageServerTestBase
{
    private async Task<CallHierarchyItem?> ItemAt(DocumentUri uri, int line, int character) =>
        (await _client.TextDocument.RequestCallHierarchyPrepare(
            new CallHierarchyPrepareParams { TextDocument = new TextDocumentIdentifier(uri), Position = new Position(line, character) },
            _cancellation.Token))?.SingleOrDefault();

    private async Task<List<(string Name, Range[] Ranges)>> IncomingOf(CallHierarchyItem item) =>
        ((await _client.TextDocument.RequestCallHierarchyIncoming(new CallHierarchyIncomingCallsParams { Item = item }, _cancellation.Token)) ?? [])
        .Select(call => (call.From.Name, call.FromRanges.ToArray()))
        .ToList();

    private async Task<List<(string Name, Range[] Ranges)>> OutgoingOf(CallHierarchyItem item) =>
        ((await _client.TextDocument.RequestCallHierarchyOutgoing(new CallHierarchyOutgoingCallsParams { Item = item }, _cancellation.Token)) ?? [])
        .Select(call => (call.To.Name, call.FromRanges.ToArray()))
        .ToList();

    /// <summary>
    /// A package of two files: <c>shapes</c> exports <c>double</c> and <c>area</c>, and <c>main</c> calls them, through a
    /// pipe and by passing <c>double</c> as a value. <c>main</c> is open; <c>shapes</c> is read from disk.
    /// </summary>
    private async Task<(DocumentUri Main, DocumentUri Shapes)> OpenPackage()
    {
        File.WriteAllText(TempPath("app.nyxp"), """
            (package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]))
            """.ReplaceLineEndings("\n"));
        var shapes = TempPath("src", "shapes.nyx");
        File.WriteAllText(shapes, """
            module shapes

            export def double: int -> int = { n -> n * 2 }
            export def area: int, int -> int = { w, h -> w * h }
            """.ReplaceLineEndings("\n"));
        var mainText = """
            module main

            import app/shapes

            def quad = { n: int -> n \double \double }
            def all = { xs: list(int) -> xs \map(double) }
            def report = { ->
              def side = quad(1)
              area(side, 2)
            }
            """.ReplaceLineEndings("\n");
        File.WriteAllText(TempPath("src", "main.nyx"), mainText);
        var main = DocumentUri.FromFileSystemPath(TempPath("src", "main.nyx"));
        Open(main, mainText);
        Assert.Empty((await NextPublished(main)).Diagnostics!);
        return (main, DocumentUri.FromFileSystemPath(shapes));
    }

    [Fact]
    public void Server_advertises_the_call_hierarchy()
    {
        Assert.NotNull(_client.ServerSettings.Capabilities.CallHierarchyProvider);
    }

    [Fact]
    public async Task A_defs_incoming_calls_are_the_defs_that_call_it_in_each_file_of_the_package_through_a_pipe_or_as_a_value()
    {
        var (main, shapes) = await OpenPackage();

        // From a call of it, in another file than its declaration.
        var item = await ItemAt(main, 4, 26);
        Assert.NotNull(item);
        Assert.Equal(("double", shapes, "int -> int"), (item.Name, item.Uri, item.Detail));
        Assert.Equal(new Range(2, 0, 2, 46), item.Range);
        Assert.Equal(new Range(2, 11, 2, 17), item.SelectionRange);

        var incoming = await IncomingOf(item);
        Assert.Equal(
            [
                ("quad", new[] { new Range(4, 26, 4, 32), new Range(4, 34, 4, 40) }),
                ("all", new[] { new Range(5, 37, 5, 43) })
            ],
            incoming.Select(call => (call.Name, call.Ranges)).ToList(),
            new CallsComparer());
    }

    [Fact]
    public async Task A_defs_outgoing_calls_are_the_defs_its_body_calls_and_a_local_functions_calls_are_its_own()
    {
        var (main, _) = await OpenPackage();

        var report = await ItemAt(main, 6, 5);
        Assert.NotNull(report);
        // `side` holds a value, not a function, so its call of `quad` is `report`'s.
        Assert.Equal(
            [
                ("quad", new[] { new Range(7, 13, 7, 17) }),
                ("area", new[] { new Range(8, 2, 8, 6) })
            ],
            await OutgoingOf(report),
            new CallsComparer());

        var all = await ItemAt(main, 5, 5);
        Assert.NotNull(all);
        // The standard library's `list.map` is an item, though its own calls aren't looked for.
        var outgoing = await OutgoingOf(all);
        Assert.Equal(["list.map", "double"], outgoing.Select(call => call.Name));
        var map = (await _client.TextDocument.RequestCallHierarchyOutgoing(new CallHierarchyOutgoingCallsParams { Item = all }, _cancellation.Token))!
            .First().To;
        Assert.Empty(await IncomingOf(map));
        Assert.Empty(await OutgoingOf(map));
    }

    [Fact]
    public async Task A_name_that_is_not_a_def_has_no_call_hierarchy()
    {
        var (main, _) = await OpenPackage();

        // `n`, a parameter.
        Assert.Null(await ItemAt(main, 4, 13));
    }

    /// <summary>Compares calls by name and ranges, so a failure prints both.</summary>
    private sealed class CallsComparer : IEqualityComparer<(string Name, Range[] Ranges)>
    {
        public bool Equals((string Name, Range[] Ranges) x, (string Name, Range[] Ranges) y) =>
            x.Name == y.Name && x.Ranges.SequenceEqual(y.Ranges);

        public int GetHashCode((string Name, Range[] Ranges) obj) => obj.Name.GetHashCode();
    }
}
