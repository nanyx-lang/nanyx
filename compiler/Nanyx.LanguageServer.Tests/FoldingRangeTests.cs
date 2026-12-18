using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace Nanyx.LanguageServer.Tests;

/// <summary>Folding ranges.</summary>
public sealed class FoldingRangeTests : LanguageServerTestBase
{
    private async Task<List<(int Start, int End, string? Kind)>> FoldsIn(DocumentUri uri) =>
        (await FoldingRangesIn(uri)).Select(range => (range.StartLine, range.EndLine, range.Kind?.ToString())).ToList();

    private async Task<List<FoldingRange>> FoldingRangesIn(DocumentUri uri) =>
        (await _client.TextDocument.RequestFoldingRange(
            new FoldingRangeRequestParam { TextDocument = new TextDocumentIdentifier(uri) },
            _cancellation.Token))?.ToList() ?? [];

    [Fact]
    public void Server_advertises_folding_ranges()
    {
        Assert.NotNull(_client.ServerSettings.Capabilities.FoldingRangeProvider);
    }

    [Fact]
    public async Task Imports_fold_as_imports_at_the_top_and_in_a_module_block()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("imports.nyx"));

        Open(uri, """
            import nanyx/string as t
            import nanyx/math as m

            def shout = t.string.uppercase("hi")

            module inner =
              import nanyx/string as t2
              import nanyx/math as m2

              def quiet = t2.string.lowercase("HI")
            """.ReplaceLineEndings("\n"));
        await NextPublished(uri);

        var imports = (await FoldsIn(uri)).Where(fold => fold.Kind == "imports").ToList();
        Assert.Equal([(0, 1, "imports"), (6, 7, "imports")], imports);
    }

    [Fact]
    public async Task Doc_comments_and_runs_of_comments_fold_as_comments_a_doc_comment_to_its_first_sentence()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("comments.nyx"));

        Open(uri, """
            -- One comment
            -- and another.
            def one = 1

            -- A comment on its own.
            def two = 2

            --| Adds one. It is
              the successor.
            def next = { n -> n + 1 }
            """.ReplaceLineEndings("\n"));
        await NextPublished(uri);

        var comments = (await FoldingRangesIn(uri)).Where(range => range.Kind == FoldingRangeKind.Comment).ToList();
        Assert.Equal([(0, 1), (7, 8)], comments.Select(range => (range.StartLine, range.EndLine)));
        Assert.Null(comments[0].CollapsedText);
        Assert.Equal("--| Adds one.", comments[1].CollapsedText);
    }

    [Fact]
    public async Task Code_folds_each_def_match_arm_lambda_literal_and_string_of_several_lines()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("code.nyx"));

        Open(uri, """
            type Point = (
              x: int
              y: int
            )

            def describe = { n: int ->
              match n
                | 0 ->
                  "zero"
                | _ -> "some"
            }

            def origin = Point(
              x = 0
              y = 0
            )

            def people = [
              | name    | age |
              | "Alex"  | 22  |
            ]

            def text = "one
            two"
            """.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        Assert.Equal(
            [
                // The type, to the line before its closing bracket.
                (0, 2, "region"),
                // The def, and its lambda, which starts on the same line, as one.
                (5, 9, "region"),
                // The match, and its first arm, which spans two lines; the second arm doesn't.
                (6, 9, "region"),
                (7, 8, "region"),
                // The def, and the record of the call's arguments inside it.
                (12, 14, "region"),
                (13, 14, "region"),
                // The table literal.
                (17, 19, "region"),
                // The string.
                (22, 23, "region")
            ],
            await FoldsIn(uri));
    }

    [Fact]
    public async Task A_text_that_does_not_parse_folds_as_the_last_one_that_did()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("broken.nyx"));
        var text = """
            def total = { a, b ->
              a + b
            }

            def later = 1
            """.ReplaceLineEndings("\n");

        Open(uri, text);
        Assert.Empty((await NextPublished(uri)).Diagnostics!);
        Change(uri, 2, text + "def broken = (\n");
        Assert.NotEmpty((await NextPublished(uri)).Diagnostics!);

        Assert.Equal([(0, 1, "region")], await FoldsIn(uri));
    }
}
