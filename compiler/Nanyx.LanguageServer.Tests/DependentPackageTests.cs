using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>Find references and rename in the workspace's packages that depend on a document's package.</summary>
public sealed class DependentPackageTests : LanguageServerTestBase
{
    private const string Strings = """
        export module strings

        export def shout: string -> string = { s -> s ++ "!" }
        export def twice: string -> string = { s -> shout(shout(s)) }
        """;

    private const string Main = """
        module main

        import acme.util/strings

        def loud = shout("hi")
        """;

    /// <summary>
    /// A workspace of three packages: <c>acme.util</c>, which exports <c>shout</c>; <c>app</c>, which depends on it by
    /// path and calls it; and <c>other</c>, which depends on neither and has a <c>shout</c> of its own. The workspace is
    /// opened on their folder, and <c>acme.util</c>'s file is open.
    /// </summary>
    private async Task<(DocumentUri Strings, DocumentUri Main, DocumentUri Other)> OpenWorkspace()
    {
        File.WriteAllText(TempPath("util", "util.nyxp"), """
            (package = (name = "acme.util", version = "0.1.0"))
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(TempPath("util", "strings.nyx"), Strings.ReplaceLineEndings("\n"));
        File.WriteAllText(TempPath("app", "app.nyxp"), """
            (
              package = (name = "app", version = "0.1.0")
              dependencies = [(package = "acme.util", from = #path("../util"))]
            )
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(TempPath("app", "main.nyx"), Main.ReplaceLineEndings("\n"));
        File.WriteAllText(TempPath("other", "other.nyxp"), """
            (package = (name = "other", version = "0.1.0"))
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(TempPath("other", "loud.nyx"), """
            module loud

            def shout = { s: string -> s }
            def quiet = shout("hi")
            """.ReplaceLineEndings("\n"));

        await RestartInFolderAsync(Path.GetDirectoryName(TempPath("util.nyxp"))!);
        var strings = DocumentUri.FromFileSystemPath(TempPath("util", "strings.nyx"));
        Open(strings, Strings.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(strings)).Diagnostics!);
        return (strings, DocumentUri.FromFileSystemPath(TempPath("app", "main.nyx")), DocumentUri.FromFileSystemPath(TempPath("other", "loud.nyx")));
    }

    [Fact]
    public async Task References_to_an_export_are_found_in_the_packages_that_depend_on_its_package()
    {
        var (strings, main, _) = await OpenWorkspace();

        var references = await ReferencesAt(strings, 2, 13, includeDeclaration: true);
        Assert.Equal(
            [
                (strings, new Range(2, 11, 2, 16)),
                (strings, new Range(3, 44, 3, 49)),
                (strings, new Range(3, 50, 3, 55)),
                (main, new Range(4, 11, 4, 16))
            ],
            references.Select(location => (location.Uri, location.Range)));
    }

    [Fact]
    public async Task Renaming_an_export_edits_its_uses_in_the_packages_that_depend_on_its_package()
    {
        var (strings, main, other) = await OpenWorkspace();

        var edit = await _client.TextDocument.RequestRename(
            new RenameParams { TextDocument = new TextDocumentIdentifier(strings), Position = new Position(2, 13), NewName = "yell" },
            _cancellation.Token);

        Assert.Equal([strings, main], edit!.Changes!.Keys.OrderBy(uri => uri.ToString().Contains("/app/")));
        Assert.Equal(Strings.ReplaceLineEndings("\n").Replace("shout", "yell"), Applied(Strings.ReplaceLineEndings("\n"), edit.Changes[strings]));
        Assert.Equal(Main.ReplaceLineEndings("\n").Replace("shout", "yell"), Applied(Main.ReplaceLineEndings("\n"), edit.Changes[main]));
        // A package that doesn't depend on it keeps its own `shout`.
        Assert.False(edit.Changes.ContainsKey(other));
    }

    [Fact]
    public async Task An_exports_incoming_calls_include_the_defs_that_call_it_in_the_packages_that_depend_on_its_package()
    {
        var (strings, main, _) = await OpenWorkspace();

        var item = (await _client.TextDocument.RequestCallHierarchyPrepare(
            new CallHierarchyPrepareParams { TextDocument = new TextDocumentIdentifier(strings), Position = new Position(2, 13) },
            _cancellation.Token))!.Single();
        var incoming = await _client.TextDocument.RequestCallHierarchyIncoming(new CallHierarchyIncomingCallsParams { Item = item }, _cancellation.Token);

        Assert.Equal(
            [
                ("twice", strings, new[] { new Range(3, 44, 3, 49), new Range(3, 50, 3, 55) }),
                ("loud", main, new[] { new Range(4, 11, 4, 16) })
            ],
            incoming!.Select(call => (call.From.Name, call.From.Uri, call.FromRanges.ToArray())).ToList(),
            new CallComparer());
    }

    /// <summary>Compares incoming calls by their def, its file and their ranges, so a failure prints both.</summary>
    private sealed class CallComparer : IEqualityComparer<(string Name, DocumentUri Uri, Range[] Ranges)>
    {
        public bool Equals((string Name, DocumentUri Uri, Range[] Ranges) x, (string Name, DocumentUri Uri, Range[] Ranges) y) =>
            x.Name == y.Name && x.Uri == y.Uri && x.Ranges.SequenceEqual(y.Ranges);

        public int GetHashCode((string Name, DocumentUri Uri, Range[] Ranges) obj) => obj.Name.GetHashCode();
    }
}
