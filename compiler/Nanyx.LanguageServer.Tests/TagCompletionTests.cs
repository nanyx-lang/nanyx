using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// Completion after <c>#</c> (#3583): in a match arm's pattern the tags no earlier arm matches, where a value goes the
/// tags of the type expected, each with its payload as a snippet, its union and its doc comment; elsewhere the tags the
/// file writes and its types declare.
/// </summary>
public sealed class TagCompletionTests : LanguageServerTestBase
{
    private static readonly string Shapes = """
        type Shape =
          --| A circle, by its radius.
          | #circle(float)
          | #square(float)
          | #point

        type Event = #moved(x: int, y: int) | #stopped

        def describe: Shape -> string = { s -> "a shape" }

        """;

    /// <summary>Opens <paramref name="text"/>, which checks, then changes it to <paramref name="edited"/>.</summary>
    private async Task<DocumentUri> OpenThenEdit(string name, string text, string edited)
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath(name));
        Open(uri, text.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);
        Change(uri, 2, edited.ReplaceLineEndings("\n"));
        await NextPublished(uri);
        return uri;
    }

    [Fact]
    public async Task A_new_arm_is_offered_the_tags_no_earlier_arm_matches_in_the_unions_order()
    {
        var match = """
            def area: Shape -> float = { s ->
              match s
                | #point -> 0.0
                | _ -> 1.0
            }
            """;
        // The new arm doesn't parse yet: what the match is comes from the last compile that did.
        var uri = await OpenThenEdit(
            "tags-arms.nyx",
            Shapes + match,
            Shapes + match.Replace("    | #point -> 0.0\n", "    | #point -> 0.0\n    | #\n"));

        var items = await CompletionsAt(uri, 12, 7);
        Assert.Equal(["#circle", "#square"], items.Select(item => item.Label));
        var circle = items[0];
        Assert.Equal(("#circle(${1:value})", InsertTextFormat.Snippet), (circle.TextEdit?.TextEdit?.NewText, circle.InsertTextFormat));
        Assert.Equal(new Range(12, 6, 12, 7), circle.TextEdit?.TextEdit?.Range);
        Assert.Equal(("Shape", "(float)"), (circle.Detail, circle.LabelDetails?.Detail));
        Assert.Equal("A circle, by its radius.", circle.Documentation?.MarkupContent?.Value);
    }

    [Fact]
    public async Task An_arm_after_one_that_matches_anything_is_offered_nothing()
    {
        var match = """
            def area: Shape -> float = { s ->
              match s
                | _ -> 1.0
            }
            """;
        var uri = await OpenThenEdit("tags-after-all.nyx", Shapes + match, Shapes + match.Replace("    | _ -> 1.0\n", "    | _ -> 1.0\n    | #\n"));

        Assert.Empty(await CompletionsAt(uri, 12, 7));
    }

    [Fact]
    public async Task A_record_payload_is_a_snippet_that_names_each_field()
    {
        var match = """
            def moved: Event -> int = { e ->
              match e
                | #stopped -> 0
                | _ -> 1
            }
            """;
        var uri = await OpenThenEdit("tags-record.nyx", Shapes + match, Shapes + match.Replace("    | #stopped -> 0\n", "    | #stopped -> 0\n    | #\n"));

        var moved = Assert.Single(await CompletionsAt(uri, 12, 7));
        Assert.Equal(("#moved", "#moved(x = ${1:x}, y = ${2:y})"), (moved.Label, moved.TextEdit?.TextEdit?.NewText));
    }

    [Fact]
    public async Task An_argument_is_offered_the_tags_of_its_parameters_union()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("tags-argument.nyx"));
        Open(uri, (Shapes + "def d = describe(#point)\n").ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var items = await CompletionsAt(uri, 9, 18);
        Assert.Equal(["#circle", "#square", "#point"], items.Select(item => item.Label));
        Assert.Equal(["Shape", "Shape", "Shape"], items.Select(item => item.Detail));
        Assert.Equal(["(float)", "(float)", null], items.Select(item => item.LabelDetails?.Detail));
        Assert.Equal("#point", items[2].TextEdit?.TextEdit?.NewText);
    }

    [Fact]
    public async Task Where_no_type_is_expected_the_tags_the_file_writes_and_its_types_declare_are_offered()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("tags-anywhere.nyx"));
        Open(uri, (Shapes + "def mark = #flagged\n").ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var labels = (await CompletionsAt(uri, 9, 12)).Select(item => item.Label).ToList();
        Assert.Contains("#flagged", labels);
        Assert.Contains("#circle", labels);
        Assert.Contains("#moved", labels);
        Assert.Equal(labels.Count, labels.Distinct().Count());
    }

    [Fact]
    public async Task Nothing_is_offered_after_a_hash_in_a_comment_or_a_string()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("tags-comment.nyx"));
        Open(uri, (Shapes + "-- #c\ndef s = \"#c\"\n").ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        Assert.Empty(await CompletionsAt(uri, 9, 4));
        Assert.Empty(await CompletionsAt(uri, 10, 10));
    }
}
