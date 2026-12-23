using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// Inlay hints that name the parameter before an argument of a direct call (#3570): only for a literal, a tag without
/// a payload or <c>()</c>, only where the called def's lambda names the parameter with more than a letter, and only when
/// asked for (<see cref="ServerSettings.ParameterNameHints"/>).
/// </summary>
public sealed class ParameterNameHintsTests : LanguageServerTestBase
{
    private static readonly string Source = """
        def pad: string, int, string -> string = { text, width, fill -> text }
        def one: int -> int = { count -> count }
        def short: int, int -> int = { a, b -> a + b }
        def mode: (#fast | #slow), int -> int = { speed, times -> times }
        def none: (), int -> int = { nothing, times -> times }
        def same: string, int, string -> string = pad
        def text = "x"
        def width = 8

        def a = pad("x", 8, "-")
        def b = pad(text, width, "-")
        def c = one(5)
        def d = short(1, 2)
        def e = "x" \pad(8, "-")
        def f = mode(#fast, 3)
        def g = none((), 3)
        def h = 1 + 2
        def i = same("x", 8, "-")
        def j = list.take([1, 2], 1)
        def k = {
          def twice = { amount, label -> amount * 2 }
          twice(3, "x")
        }
        def upTo: list(int), int -> int = {
          | [], _ -> 0
          | [x, ..._], count -> x + count
        }
        def l = upTo([], 5)
        def mixed: int, int -> int = {
          | 0, first -> first
          | _, second -> second
        }
        def m = mixed(1, 2)

        """.ReplaceLineEndings("\n");

    /// <summary>Each parameter-name hint in the document, by its line and column, as <c>name:</c>.</summary>
    private async Task<List<(int Line, int Character, string? Label)>> NameHints(DocumentUri uri) =>
        (await InlayHintsIn(uri, new Range(0, 0, 35, 0)))
            .Where(hint => hint.Kind == InlayHintKind.Parameter && hint.Label.String?.EndsWith(':') == true)
            .Select(hint => (hint.Position.Line, hint.Position.Character, hint.Label.String))
            .ToList();

    private async Task<List<(int Line, int Character, string? Label)>> NameHintsWithTheSettingOn(string file)
    {
        await RestartWithAsync(TestSettings with { ParameterNameHints = true });
        var uri = DocumentUri.FromFileSystemPath(TempPath(file));
        Open(uri, Source);
        Assert.Empty((await NextPublished(uri)).Diagnostics!);
        return await NameHints(uri);
    }

    [Fact]
    public async Task No_parameter_name_is_shown_unless_asked_for()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("parameter-names-off.nyx"));
        Open(uri, Source);
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        Assert.Empty(await NameHints(uri));
    }

    [Fact]
    public async Task An_argument_of_a_def_written_as_arms_is_named_by_the_name_its_arms_agree_on()
    {
        var hints = await NameHintsWithTheSettingOn("parameter-names-arms.nyx");

        Assert.Equal([(27, 17, "count:")], hints.Where(hint => hint.Line == 27));
        // The arms name it differently, so it has no name to show.
        Assert.Empty(hints.Where(hint => hint.Line == 32));
    }

    [Fact]
    public async Task A_literal_argument_is_named_by_its_parameter()
    {
        var hints = await NameHintsWithTheSettingOn("parameter-names-literals.nyx");

        Assert.Equal([(9, 12, "text:"), (9, 17, "width:"), (9, 20, "fill:")], hints.Where(hint => hint.Line == 9));
        // A tag without a payload, and `()`.
        Assert.Equal([(14, 13, "speed:"), (14, 20, "times:")], hints.Where(hint => hint.Line == 14));
        Assert.Equal([(15, 13, "nothing:"), (15, 17, "times:")], hints.Where(hint => hint.Line == 15));
        // A local def's, and the standard library's, whose names its compile recorded.
        Assert.Equal([(21, 8, "amount:"), (21, 11, "label:")], hints.Where(hint => hint.Line == 21));
        Assert.Equal([(18, 26, "count:")], hints.Where(hint => hint.Line == 18));
    }

    [Fact]
    public async Task A_name_as_argument_gets_no_hint_even_when_it_is_the_parameters_name()
    {
        var hints = await NameHintsWithTheSettingOn("parameter-names-names.nyx");

        Assert.Equal([(10, 25, "fill:")], hints.Where(hint => hint.Line == 10));
    }

    [Fact]
    public async Task A_def_of_one_parameter_one_named_by_a_letter_or_one_with_no_lambda_gets_no_hints()
    {
        var hints = await NameHintsWithTheSettingOn("parameter-names-skipped.nyx");

        Assert.DoesNotContain(hints, hint => hint.Line is 11 or 12 or 17);
    }

    [Fact]
    public async Task The_value_a_pipe_passes_and_an_operators_operands_get_no_hints()
    {
        var hints = await NameHintsWithTheSettingOn("parameter-names-pipes.nyx");

        Assert.Equal([(13, 17, "width:"), (13, 20, "fill:")], hints.Where(hint => hint.Line == 13));
        Assert.DoesNotContain(hints, hint => hint.Line == 16);
    }
}
