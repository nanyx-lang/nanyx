using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// The code actions that fill in what a record literal or a call leaves out (#3515): where it leaves out a field it must
/// give, quick fixes that write those, and the others' defaults too; where it leaves out only fields with defaults, a
/// refactoring that writes those out.
/// </summary>
public sealed class FillInFieldsTests : LanguageServerTestBase
{
    private const string Options = "type Options = (url: string, timeout: int = 30, repository?: string)\r\n";

    [Fact]
    public async Task A_call_missing_a_field_it_must_give_offers_fixes_that_fill_in_the_fields()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("fill-fixes.nyx"));
        Open(uri, Options + "def o = Options(timeout = 5)\r\n");
        Assert.Single((await NextPublished(uri)).Diagnostics!);

        var actions = await CodeActionsIn(uri, new Range(1, 10, 1, 10));
        var fill = actions.Single(action => action.Title == "Fill in the fields");
        Assert.Equal(", url = ???", Assert.Single(fill.Edit!.Changes![uri]).NewText);
        var withDefaults = actions.Single(action => action.Title == "Fill in the fields, with their defaults");
        Assert.Equal(", url = ???, repository? = #none", Assert.Single(withDefaults.Edit!.Changes![uri]).NewText);
    }

    [Fact]
    public async Task A_call_that_leaves_out_only_defaults_offers_to_write_them_out()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("fill-defaults.nyx"));
        Open(uri, Options + "def o = Options(url = \"x\")\r\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var actions = await CodeActionsIn(uri, new Range(1, 10, 1, 10), [CodeActionKind.Refactor]);
        var write = actions.Single(action => action.Title == "Write out the defaults");
        Assert.Equal(", timeout = 30, repository? = #none", Assert.Single(write.Edit!.Changes![uri]).NewText);
    }
}