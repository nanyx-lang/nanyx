using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>Highlighting the occurrences of the name under the cursor.</summary>
public sealed class DocumentHighlightTests : LanguageServerTestBase
{
    private async Task<List<(Range, DocumentHighlightKind)>> HighlightsAt(DocumentUri uri, int line, int character) =>
        ((await _client.TextDocument.RequestDocumentHighlight(
            new DocumentHighlightParams { TextDocument = new TextDocumentIdentifier(uri), Position = new Position(line, character) },
            _cancellation.Token)) ?? [])
        .Select(highlight => (highlight.Range, highlight.Kind))
        .ToList();

    [Fact]
    public void Server_advertises_document_highlights()
    {
        Assert.NotNull(_client.ServerSettings.Capabilities.DocumentHighlightProvider);
    }

    [Fact]
    public async Task A_name_shadowed_by_another_of_the_same_name_highlights_only_its_own_uses()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("shadowed.nyx"));
        Open(uri, """
            def f = { n ->
              def g = { n -> n * 2 }
              g(n) + n
            }
            """.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var outer = new List<(Range, DocumentHighlightKind)>
        {
            (new Range(0, 10, 0, 11), DocumentHighlightKind.Write),
            (new Range(2, 4, 2, 5), DocumentHighlightKind.Read),
            (new Range(2, 9, 2, 10), DocumentHighlightKind.Read)
        };
        Assert.Equal(outer, await HighlightsAt(uri, 2, 9));
        Assert.Equal(outer, await HighlightsAt(uri, 0, 10));
        Assert.Equal(
            [(new Range(1, 12, 1, 13), DocumentHighlightKind.Write), (new Range(1, 17, 1, 18), DocumentHighlightKind.Read)],
            await HighlightsAt(uri, 1, 17));
    }

    [Fact]
    public async Task A_field_highlights_that_types_field_and_not_another_types_field_of_the_same_name()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("fields.nyx"));
        Open(uri, """
            type Point = (x: int, y: int)
            type Size = (x: int, h: int)
            def p = Point(x = 1, y = 2)
            def s = Size(x = 3, h = 4)
            def sum = p.x + s.x
            """.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        Assert.Equal(
            [
                (new Range(0, 14, 0, 15), DocumentHighlightKind.Write),
                (new Range(2, 14, 2, 15), DocumentHighlightKind.Write),
                (new Range(4, 12, 4, 13), DocumentHighlightKind.Read)
            ],
            await HighlightsAt(uri, 4, 12));
    }

    [Fact]
    public async Task A_cells_assignments_are_writes_and_its_reads_reads()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("cell.nyx"));
        Open(uri, """
            def count = { ->
              memory {
                mut total = 0
                total := total + 1
                total
              }
            }
            """.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        Assert.Equal(
            [
                (new Range(2, 8, 2, 13), DocumentHighlightKind.Write),
                (new Range(3, 4, 3, 9), DocumentHighlightKind.Write),
                (new Range(3, 13, 3, 18), DocumentHighlightKind.Read),
                (new Range(4, 4, 4, 9), DocumentHighlightKind.Read)
            ],
            await HighlightsAt(uri, 4, 4));
    }

    [Fact]
    public async Task A_tag_highlights_that_tag_and_not_a_def_of_the_same_name()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("tags.nyx"));
        Open(uri, """
            type Colour = #red | #green
            def red = 1
            def name: Colour -> string = { c ->
              match c
                | #red -> "red"
                | #green -> "green"
            }
            def c: Colour = #red
            """.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        Assert.Equal(
            [
                (new Range(0, 14, 0, 18), DocumentHighlightKind.Write),
                (new Range(4, 6, 4, 10), DocumentHighlightKind.Read),
                (new Range(7, 16, 7, 20), DocumentHighlightKind.Read)
            ],
            await HighlightsAt(uri, 7, 17));
    }

    [Fact]
    public async Task While_another_item_does_not_compile_highlights_come_from_the_last_good_compile_moved_to_the_text()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("edited.nyx"));
        Open(uri, "def twice = { n -> n * 2 }\ndef four = twice(2)\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        Change(uri, 2, "def broken = (\n\ndef twice = { n -> n * 2 }\ndef four = twice(2)\n");
        Assert.NotEmpty((await NextPublished(uri)).Diagnostics!);

        Assert.Equal(
            [(new Range(2, 4, 2, 9), DocumentHighlightKind.Write), (new Range(3, 11, 3, 16), DocumentHighlightKind.Read)],
            await HighlightsAt(uri, 3, 12));
        // Nothing in the item being edited.
        Assert.Empty(await HighlightsAt(uri, 0, 5));
    }
}
