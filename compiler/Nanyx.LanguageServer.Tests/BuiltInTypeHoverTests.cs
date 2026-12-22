using OmniSharp.Extensions.LanguageServer.Protocol;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// Hover on a built-in type's name written in a type (#2876): what the type is, and its other name where it has one, as
/// <c>int</c> is <c>Int64</c>.
/// </summary>
public sealed class BuiltInTypeHoverTests : LanguageServerTestBase
{
    private const string SizedNumbers = "See [Sized numbers](https://nanyx.dev/docs/language-guide/sized-numbers).";
    private const string Types = "See [Types](https://nanyx.dev/docs/tour/types).";

    private const string Int =
        "```nanyx\ntype int = Int64\n```\n\n`int` is another name for `Int64`, a 64-bit signed integer on every target: an `int` is an `Int64`, not converted to one. "
        + SizedNumbers;

    private const string Float =
        "```nanyx\ntype float = Float64\n```\n\n`float` is another name for `Float64`, a 64-bit floating-point number: a `float` is a `Float64`. " + SizedNumbers;

    private const string Char = "```nanyx\ntype char\n```\n\nOne Unicode scalar value, written `'a'`. " + Types;

    private const string List =
        "```nanyx\ntype list(a) = List(a)\n```\n\n`list` is another name for `List`, the built-in list type: `list(int)` is `List(int)`. " + Types;

    [Fact]
    public async Task A_built_in_type_in_a_signature_says_what_it_is()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("hover-builtin-signature.nyx"));
        Open(uri, "def half: int -> float = { _ -> 1.0 }\n\ndef first: char -> Int64 = { _ -> 1 }\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var intHover = await HoverAt(uri, 0, 11);
        Assert.Equal(Int, intHover?.Contents.MarkupContent?.Value);
        Assert.Equal(new Range(0, 10, 0, 13), intHover?.Range);

        var floatHover = await HoverAt(uri, 0, 19);
        Assert.Equal(Float, floatHover?.Contents.MarkupContent?.Value);
        Assert.Equal(new Range(0, 17, 0, 22), floatHover?.Range);

        Assert.Equal(Char, (await HoverAt(uri, 2, 12))?.Contents.MarkupContent?.Value);

        // `Int64` is `int`, so it says the same.
        var int64 = await HoverAt(uri, 2, 21);
        Assert.Equal(Int, int64?.Contents.MarkupContent?.Value);
        Assert.Equal(new Range(2, 19, 2, 24), int64?.Range);
    }

    [Fact]
    public async Task A_sized_number_type_says_what_it_is_by_its_name()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("hover-builtin-sized.nyx"));
        Open(uri, "def small: UInt8 = 200\n\ndef ratio: Float32 = 0.5\n\ndef wide: Float64 = 0.5\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var small = await HoverAt(uri, 0, 12);
        Assert.Equal("```nanyx\ntype UInt8\n```\n\nAn 8-bit unsigned integer, also written `byte`. " + SizedNumbers, small?.Contents.MarkupContent?.Value);
        Assert.Equal(new Range(0, 11, 0, 16), small?.Range);
        Assert.Equal("```nanyx\ntype Float32\n```\n\nA 32-bit floating-point number. " + SizedNumbers, (await HoverAt(uri, 2, 13))?.Contents.MarkupContent?.Value);
        // `Float64` is `float`, so it says the same.
        Assert.Equal(Float, (await HoverAt(uri, 4, 12))?.Contents.MarkupContent?.Value);
    }

    [Fact]
    public async Task A_built_in_type_in_a_type_argument_says_what_it_is()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("hover-builtin-argument.nyx"));
        Open(uri, "def xs: List(int) = [1, 2]\n\ndef ys: list(float) = [1.0]\n\ndef zs: list(Int64) = []\n\ndef cs: List(char) = []\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var list = await HoverAt(uri, 0, 9);
        Assert.Equal(List, list?.Contents.MarkupContent?.Value);
        Assert.Equal(new Range(0, 8, 0, 12), list?.Range);
        Assert.Equal(Int, (await HoverAt(uri, 0, 14))?.Contents.MarkupContent?.Value);
        Assert.Equal(List, (await HoverAt(uri, 2, 9))?.Contents.MarkupContent?.Value);
        Assert.Equal(Float, (await HoverAt(uri, 2, 15))?.Contents.MarkupContent?.Value);
        Assert.Equal(Int, (await HoverAt(uri, 4, 14))?.Contents.MarkupContent?.Value);
        Assert.Equal(Char, (await HoverAt(uri, 6, 14))?.Contents.MarkupContent?.Value);
    }

    [Theory]
    [InlineData("byte", "UInt8")]
    [InlineData("int", "Int64")]
    [InlineData("float", "Float64")]
    [InlineData("bool", "Boolean")]
    [InlineData("string", "Utf8String")]
    [InlineData("list(int)", "List(a)")]
    [InlineData("array(int)", "Array(a)")]
    [InlineData("seq(int)", "Sequence(a)")]
    public async Task A_shorthand_says_what_it_stands_for(string written, string standsFor)
    {
        var name = written.Split('(')[0];
        var uri = DocumentUri.FromFileSystemPath(TempPath($"hover-shorthand-{name}.nyx"));
        Open(uri, $"def same: {written} -> int = {{ _ -> 1 }}\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var hover = await HoverAt(uri, 0, 11);
        var declared = standsFor.EndsWith("(a)") ? $"{name}(a)" : name;
        Assert.StartsWith($"```nanyx\ntype {declared} = {standsFor}\n```\n\n`{name}` is another name for ", hover?.Contents.MarkupContent?.Value);
        Assert.Equal(new Range(0, 10, 0, 10 + name.Length), hover?.Range);
    }

    [Fact]
    public async Task A_shorthand_before_a_dot_says_what_it_stands_for()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("hover-shorthand-qualifier.nyx"));
        Open(uri, "def byte.next = { b: byte -> b + 1 }\ndef a = byte.next(1)\ndef b = a \\byte.toInt\ndef c = byte.toInt\ndef d = { byte: (size: int) -> byte.size }\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        foreach (var (line, column) in new[] { (0, 4), (1, 8), (2, 11), (3, 8) })
        {
            var hover = await HoverAt(uri, line, column + 1);
            Assert.StartsWith("```nanyx\ntype byte = UInt8\n```", hover?.Contents.MarkupContent?.Value);
            Assert.Equal(new Range(line, column, line, column + 4), hover?.Range);
        }

        // The definition after the dot is still the definition, and a value named `byte` is the value.
        Assert.Contains("toInt", (await HoverAt(uri, 2, 17))?.Contents.MarkupContent?.Value);
        Assert.Equal("```nanyx\nbyte: (size: int)\n```", (await HoverAt(uri, 4, 32))?.Contents.MarkupContent?.Value);
    }

    [Fact]
    public async Task Ok_says_it_is_some_with_nothing_in_a_type_a_value_and_a_pattern()
    {
        const string note = "\n```\n\n`ok` is another name for `#some()`: success, with nothing to give. See [Tags](https://nanyx.dev/docs/tour/tags).";
        var uri = DocumentUri.FromFileSystemPath(TempPath("hover-shorthand-ok.nyx"));
        Open(uri, "def check: int -> ok | #negative = { n -> if n < 0 then #negative else ok }\ndef worked = { n: int ->\n  match check(n)\n    | ok -> true\n    | #negative -> false\n}\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var inType = await HoverAt(uri, 0, 19);
        Assert.Equal("```nanyx\ntype ok = #some()" + note, inType?.Contents.MarkupContent?.Value);
        Assert.Equal(new Range(0, 18, 0, 20), inType?.Range);
        Assert.Equal("```nanyx\nok = #some()" + note, (await HoverAt(uri, 0, 71))?.Contents.MarkupContent?.Value);
        Assert.Equal("```nanyx\nok = #some()" + note, (await HoverAt(uri, 3, 7))?.Contents.MarkupContent?.Value);
        Assert.DoesNotContain("#some()", (await HoverAt(uri, 4, 8))?.Contents.MarkupContent?.Value ?? "");
    }

    [Fact]
    public async Task A_type_the_module_defines_is_that_type_and_an_expression_still_shows_its_type()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("hover-builtin-own.nyx"));
        Open(uri, "type Set(a) = (items: list(a))\n\ndef s: Set(int) = (items = [1])\n\ndef n = 1\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        Assert.StartsWith("```nanyx\ntype Set(a)", (await HoverAt(uri, 2, 8))?.Contents.MarkupContent?.Value);
        Assert.Equal("```nanyx\ndef n: int\n```", (await HoverAt(uri, 4, 4))?.Contents.MarkupContent?.Value);
    }
}
