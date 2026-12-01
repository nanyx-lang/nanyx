using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// Completion of named arguments and fields (#3515): first in a call's brackets or a literal's of a named type, or after a
/// comma there, the named parameters or fields not given yet, as <c>x = </c>, those with no default first, then those
/// with one, with their defaults, then those marked optional, as <c>x = </c> and <c>x? = </c>, before any name.
/// </summary>
public sealed class NamedArgumentCompletionTests : LanguageServerTestBase
{
    private const string Definitions =
        "def join: (list(string), sep: string = \", \", title?: string) -> string = { items, sep, title -> string.join(items, sep) }\r\n" +
        "type Options = (url: string, timeout: int = 30, repository?: string)\r\n";

    /// <summary>Opens the definitions and <paramref name="uses"/>, once the definitions type-check.</summary>
    private async Task<DocumentUri> OpenWith(string name, string uses, bool typeChecks = false)
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath(name));
        Open(uri, typeChecks ? Definitions + uses : Definitions);
        Assert.Empty((await NextPublished(uri)).Diagnostics!);
        if (!typeChecks)
        {
            Change(uri, 2, Definitions + uses);
            await NextPublished(uri);
        }

        return uri;
    }

    /// <summary>The named arguments offered, in the order they are sorted, with what each notes.</summary>
    private static List<(string Label, string? Detail)> Offered(List<CompletionItem> items) =>
        items.Where(item => item.Label.EndsWith(" =")).OrderBy(item => item.SortText).Select(item => (item.Label, item.Detail)).ToList();

    [Fact]
    public async Task A_calls_named_parameters_not_given_are_offered_with_their_defaults()
    {
        var uri = await OpenWith("named-call.nyx", "def a = join([\"x\"], ");
        var items = await CompletionsAt(uri, 2, 20);
        Assert.Equal(
            [("sep =", "sep: string = \", \""), ("title =", "string"), ("title? =", "#some(string) | #none")],
            Offered(items));
        Assert.Equal("sep = ", items.Single(item => item.Label == "sep =").InsertText);
        // They come before any name.
        Assert.StartsWith("!", items.OrderBy(item => item.SortText).First().SortText);
    }

    [Fact]
    public async Task A_constructors_fields_with_no_default_come_first_and_those_given_are_left_out()
    {
        var uri = await OpenWith("named-constructor.nyx", "def o = Options(timeout = 5, ");
        Assert.Equal(
            [("url =", "string"), ("repository =", "string"), ("repository? =", "#some(string) | #none")],
            Offered(await CompletionsAt(uri, 2, 29)));
    }

    [Fact]
    public async Task A_literal_of_a_named_type_is_offered_its_fields()
    {
        var uri = await OpenWith("named-literal.nyx", "def o: Options = (url = \"x\", timeout = 1)\r\n", typeChecks: true);
        // After the comma before `timeout`, with the cursor where a name goes.
        Assert.Contains(("repository =", "string"), Offered(await CompletionsAt(uri, 2, 30)));
    }

    [Fact]
    public async Task Inside_an_argument_no_named_argument_is_offered()
    {
        var uri = await OpenWith("named-inside.nyx", "def a = join([\"x\"], sep = ");
        Assert.Empty(Offered(await CompletionsAt(uri, 2, 26)));
    }
}