using Xunit;

namespace Nanyx.LanguageServer.Tests;

public sealed class CompletionContextTests
{
    /// <summary>Whether names are offered where <c>|</c> is written in <paramref name="marked"/>.</summary>
    private static bool OffersNamesAt(string marked)
    {
        var cursor = marked.IndexOf('|');
        var text = marked.Remove(cursor, 1);
        return CompletionContext.OffersNames(text, CompletionContext.WordStart(text, cursor));
    }

    [Fact]
    public void The_word_being_typed_starts_after_the_last_character_a_name_cannot_have()
    {
        Assert.Equal(8, CompletionContext.WordStart("def a = fac", 11));
        Assert.Equal(12, CompletionContext.WordStart("def a = fac ", 12));
    }

    [Theory]
    [InlineData("def a = fa|")]
    [InlineData("def a = (fa|")]
    [InlineData("def a = \"x {fa|} y\"")]
    [InlineData("def a = \"x {{ y\"\ndef b = fa|")]
    [InlineData("-- a comment\ndef b = fa|")]
    [InlineData("---\nin a block comment\n---\ndef b = fa|")]
    [InlineData("def a = 'raw {x}'\ndef b = fa|")]
    [InlineData("def a = { x -> x }\ndef b = fa|")]
    public void Names_are_offered_in_code(string marked) => Assert.True(OffersNamesAt(marked));

    [Theory]
    [InlineData("def a = 1 -- fa|")]
    [InlineData("---\nfa|\n---\n")]
    [InlineData("def a = \"fa|")]
    [InlineData("def a = \"x {b} fa|\"")]
    [InlineData("def a = \"x \\\" fa|\"")]
    [InlineData("def a = 'fa|'")]
    [InlineData("def a = point.fa|")]
    [InlineData("def a = #fa|")]
    [InlineData("def a = 12|")]
    [InlineData("def fa|")]
    [InlineData("  rec fa|")]
    public void Names_are_not_offered_outside_code_after_a_dot_or_for_a_new_def(string marked) =>
        Assert.False(OffersNamesAt(marked));

    /// <summary>The path before the dot the word at <c>|</c> in <paramref name="marked"/> follows, dot-separated.</summary>
    private static string? MemberPathAt(string marked)
    {
        var cursor = marked.IndexOf('|');
        var text = marked.Remove(cursor, 1);
        return CompletionContext.MemberPath(text, CompletionContext.WordStart(text, cursor)) is { } path
            ? string.Join('.', path)
            : null;
    }

    [Theory]
    [InlineData("def a = p.|", "p")]
    [InlineData("def a = p.na|", "p")]
    [InlineData("def a = f(p.inner.|", "p.inner")]
    [InlineData("def a = \"{t.String.|}\"", "t.String")]
    public void The_path_before_a_dot_is_the_names_written_there(string marked, string path) =>
        Assert.Equal(path, MemberPathAt(marked));

    [Theory]
    [InlineData("def a = p|")]
    [InlineData("def a = 1.|")]
    [InlineData("def a = 1..|")]
    [InlineData("def a = f(x).|")]
    [InlineData("def a = #tag.|")]
    [InlineData("def a = 1 -- p.|")]
    [InlineData("def a = \"p.|\"")]
    public void There_is_no_path_where_the_word_follows_no_dot_or_no_name(string marked) =>
        Assert.Null(MemberPathAt(marked));

    /// <summary>Whether the word at <c>|</c> in <paramref name="marked"/> follows the dot that starts a shorthand lambda.</summary>
    private static bool StartsShorthandMemberAt(string marked)
    {
        var cursor = marked.IndexOf('|');
        var text = marked.Remove(cursor, 1);
        return CompletionContext.StartsShorthandMember(text, CompletionContext.WordStart(text, cursor));
    }

    [Theory]
    [InlineData("def a = xs \\map { .|")]
    [InlineData("def a = xs \\map {.na|")]
    [InlineData("def a = xs \\filter {  .na| > 18 }")]
    public void A_dot_that_starts_a_lambda_is_a_member_of_its_argument(string marked) =>
        Assert.True(StartsShorthandMemberAt(marked));

    [Theory]
    [InlineData("def a = p.|")]
    [InlineData("def a = { p.|")]
    [InlineData("def a = 1 -- { .|")]
    [InlineData("def a = '{ .|'")]
    public void Any_other_dot_does_not_start_a_shorthand_lambda(string marked) =>
        Assert.False(StartsShorthandMemberAt(marked));

    /// <summary>The names piped into the word at <c>|</c> in <paramref name="marked"/>, dot-separated.</summary>
    private static string? PipedPathAt(string marked)
    {
        var cursor = marked.IndexOf('|');
        var text = marked.Remove(cursor, 1);
        return CompletionContext.PipedPath(text, CompletionContext.WordStart(text, cursor)) is { } path
            ? string.Join('.', path)
            : null;
    }

    [Theory]
    [InlineData("def a = s \\|", "s")]
    [InlineData("def a = s\\tr|", "s")]
    [InlineData("def a = s \\ tr|", "s")]
    [InlineData("def a = p.inner \\|", "p.inner")]
    [InlineData("def a = xs\n  \\|", "xs")]
    [InlineData("def a = f(x) \\|", "")]
    [InlineData("def a = \"s\" \\|", "")]
    [InlineData("def a = 12 \\|", "")]
    public void The_value_piped_is_read_from_the_names_before_the_pipe(string marked, string path) =>
        Assert.Equal(path, PipedPathAt(marked));

    [Theory]
    [InlineData("def a = s|")]
    [InlineData("def a = s \\split(o|")]
    [InlineData("def a = \"s \\|\"")]
    [InlineData("def a = 1 -- s \\|")]
    public void There_is_no_piped_value_where_the_word_follows_no_pipe(string marked) =>
        Assert.Null(PipedPathAt(marked));

    /// <summary>The names of the record a <c>with</c> updates, dot-separated, if a field's name goes at <c>|</c>.</summary>
    private static string? UpdatedPathAt(string marked)
    {
        var cursor = marked.IndexOf('|');
        var text = marked.Remove(cursor, 1);
        return CompletionContext.UpdatedPath(text, CompletionContext.WordStart(text, cursor)) is { } updated
            ? string.Join('.', updated.Path)
            : null;
    }

    [Theory]
    [InlineData("def b = a with (x|", "a")]
    [InlineData("def b = p.inner with (|", "p.inner")]
    [InlineData("def b = a with (x = f(1, 2), y|", "a")]
    [InlineData("def b = a with (\n  x = 1,\n  y|", "a")]
    public void A_fields_name_after_with_is_read_with_the_record_it_updates(string marked, string path) =>
        Assert.Equal(path, UpdatedPathAt(marked));

    [Theory]
    [InlineData("def b = a with |")]
    [InlineData("def b = a with x|")]
    [InlineData("def b = a with x = |")]
    [InlineData("def b = a with (x = |")]
    [InlineData("def b = a with (x = f(1, |")]
    [InlineData("def b = f(a, |")]
    [InlineData("def b = f(x) with |")]
    [InlineData("def b = a -- with |")]
    public void No_record_is_updated_where_a_fields_name_does_not_go(string marked) =>
        Assert.Null(UpdatedPathAt(marked));

    private static ImportPath? ImportPathAt(string marked)
    {
        var cursor = marked.IndexOf('|');
        return CompletionContext.ImportPathAt(marked.Remove(cursor, 1), cursor);
    }

    [Theory]
    [InlineData("import |", false, "")]
    [InlineData("import nan|", false, "nan")]
    [InlineData("import nanyx/te|", false, "nanyx/te")]
    [InlineData("module main\n\nimport nanyx/string.|", false, "nanyx/string.")]
    [InlineData("import (\n  nanyx/console\n  nanyx/|", false, "nanyx/")]
    [InlineData("import (nanyx/console |", false, "")]
    [InlineData("import \"|", true, "")]
    [InlineData("import \"sub/ut|", true, "sub/ut")]
    [InlineData("import (\n  \"../shared/|", true, "../shared/")]
    public void The_import_path_written_up_to_the_cursor_is_read(string marked, bool isFile, string written) =>
        Assert.Equal(new ImportPath(isFile, written), ImportPathAt(marked));

    [Theory]
    [InlineData("def a = nanyx|")]
    [InlineData("imp|")]
    [InlineData("import nanyx/string as t|")]
    [InlineData("import \"util.nyx\"|")]
    [InlineData("import nanyx/string\ndef a = b|")]
    [InlineData("import (\n  nanyx/string\n)\ndef a = b|")]
    [InlineData("import (\n  nanyx/string\n)|")]
    public void There_is_no_import_path_outside_an_imports_items(string marked) =>
        Assert.Null(ImportPathAt(marked));

    private static DirectivePackage? DirectivePackageAt(string marked)
    {
        var cursor = marked.IndexOf('|');
        return CompletionContext.DirectivePackageAt(marked.Remove(cursor, 1), cursor);
    }

    [Theory]
    [InlineData("::install |", false, "")]
    [InlineData("::install nanyx.sur|", false, "nanyx.sur")]
    [InlineData("module main\n\n::install acme|", false, "acme")]
    [InlineData("::host nanyx.cli|", true, "nanyx.cli")]
    public void The_package_a_directive_names_up_to_the_cursor_is_read(string marked, bool isHost, string written) =>
        Assert.Equal(new DirectivePackage(isHost, written), DirectivePackageAt(marked));

    [Theory]
    [InlineData("::install ../regex|")]
    [InlineData("::install nanyx.regex |")]
    [InlineData("::linter nanyx.l|")]
    [InlineData("def a = install|")]
    public void There_is_no_directive_package_but_on_the_first_word_after_an_install_or_host(string marked) =>
        Assert.Null(DirectivePackageAt(marked));

    private static DirectiveVersion? DirectiveVersionAt(string marked)
    {
        var cursor = marked.IndexOf('|');
        return CompletionContext.DirectiveVersionAt(marked.Remove(cursor, 1), cursor);
    }

    [Theory]
    [InlineData("::install nanyx.regex |", "nanyx.regex", "")]
    [InlineData("::install nanyx.regex 0.|", "nanyx.regex", "0.")]
    [InlineData("module main\n\n::install acme.core 1.2|", "acme.core", "1.2")]
    [InlineData("::host nanyx.cli.host 0|", "nanyx.cli.host", "0")]
    public void The_version_a_directive_writes_up_to_the_cursor_is_read(string marked, string package, string written) =>
        Assert.Equal(new DirectiveVersion(package, written), DirectiveVersionAt(marked));

    [Theory]
    [InlineData("::install nanyx.reg|")]
    [InlineData("::install ../regex |")]
    [InlineData("::install nanyx.regex 0.4 |")]
    [InlineData("::linter nanyx.lint |")]
    [InlineData("def a = 1 |")]
    public void There_is_no_directive_version_but_after_a_package_an_install_or_host_names(string marked) =>
        Assert.Null(DirectiveVersionAt(marked));
}
