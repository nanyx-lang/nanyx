using Nanyx.LanguageServer.Handlers;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// <c>nanyx/libraryModules</c> and <c>nanyx/libraryModule</c>: the standard library's modules and what each exports; and
/// <c>nanyx/addImport</c>, which imports one.
/// </summary>
public sealed class LibraryRequestTests : LanguageServerTestBase
{
    private async Task<IReadOnlyList<LibraryModuleItem>> Modules() =>
        await _client
            .SendRequest(LibraryModulesHandler.Method, new LibraryModulesParams())
            .Returning<IReadOnlyList<LibraryModuleItem>>(_cancellation.Token);

    private async Task<IReadOnlyList<LibraryExportItem>?> Exports(string module) =>
        await _client
            .SendRequest(LibraryModuleHandler.Method, new LibraryModuleParams { Name = module })
            .Returning<IReadOnlyList<LibraryExportItem>?>(_cancellation.Token);

    [Fact]
    public async Task Every_module_is_listed_the_prelude_first_with_its_doc_comment()
    {
        var modules = await Modules();

        Assert.Equal("nanyx/prelude", modules[0].Name);
        var text = Assert.Single(modules, module => module.Name == "nanyx/string");
        Assert.False(string.IsNullOrWhiteSpace(text.Documentation));
        Assert.Equal(modules.Count, modules.Select(module => module.Name).Distinct().Count());
    }

    [Fact]
    public async Task Only_the_modules_a_program_imports_are_listed()
    {
        var names = (await Modules()).Select(module => module.Name).ToList();

        Assert.Contains("nanyx/collections", names);
        Assert.Contains("nanyx/collections.mutable", names);
        Assert.Contains("nanyx/host", names);
        Assert.DoesNotContain("nanyx/marray", names);
        Assert.DoesNotContain("nanyx/stack", names);
        Assert.DoesNotContain("nanyx/host.memory", names);
    }

    [Fact]
    public async Task A_module_lists_what_it_re_exports_with_its_own_import_and_its_place()
    {
        var exports = await Exports("nanyx/collections");

        var fromList = Assert.Single(exports!, export => export.Name == "Stack.fromList");
        Assert.Equal("import nanyx/collections", fromList.Import);
        Assert.False(string.IsNullOrWhiteSpace(fromList.Documentation));
        Assert.NotNull(fromList.Location);
        Assert.EndsWith("stack.nyx", fromList.Location.Uri.Path);
        Assert.Contains(exports!, export => export.Name == "Trie");
        Assert.Contains(await Exports("nanyx/collections.mutable") ?? [], export => export.Name == "MArray.init");
    }

    [Fact]
    public async Task A_nominal_type_or_context_is_marked_protected_or_private()
    {
        var prelude = await Exports("nanyx/prelude");

        Assert.Equal(
            [("Memory", "protected"), ("Instant", "private"), ("NotIso", null)],
            new[] { "Memory", "Instant", "NotIso" }.Select(name => (name, Assert.Single(prelude!, export => export.Name == name).Nominal)));
        Assert.Equal("private", Assert.Single(await Exports("nanyx/collections.mutable") ?? [], export => export.Name == "MArray").Nominal);
        Assert.All(prelude!.Where(export => export.Kind is "function" or "value"), export => Assert.Null(export.Nominal));
    }

    [Fact]
    public async Task A_module_a_public_one_re_exports_is_not_listed_on_its_own()
    {
        Assert.Null(await Exports("nanyx/marray"));    }

    [Fact]
    public async Task An_attached_definition_has_its_type_its_signature_its_doc_its_import_and_its_place()
    {
        var exports = await Exports("nanyx/string");

        var trim = Assert.Single(exports!, export => export.Name == "string.trim");
        Assert.Equal("attached", trim.Kind);
        Assert.Equal("string", trim.AttachedTo);
        Assert.Equal("def string.trim: string -> string", trim.Signature);
        Assert.False(string.IsNullOrWhiteSpace(trim.Documentation));
        Assert.Equal("import nanyx/string", trim.Import);
        Assert.NotNull(trim.Location);
        Assert.EndsWith("string.nyx", trim.Location.Uri.Path);
        Assert.Equal(187, trim.Location.Range.Start.Line);
    }

    [Fact]
    public async Task The_prelude_s_exports_need_no_import_and_leave_out_reserved_names()
    {
        var exports = await Exports("nanyx/prelude");

        var eq = Assert.Single(exports!, export => export.Name == "Eq");
        Assert.Equal("context", eq.Kind);
        Assert.Null(eq.Import);
        Assert.Contains(exports!, export => export.Kind == "function");
        Assert.DoesNotContain(exports!, export => export.Name.StartsWith("__", StringComparison.Ordinal));
    }

    private async Task<IReadOnlyList<TextEdit>?> AddImport(DocumentUri uri, string module) =>
        await _client
            .SendRequest(AddImportHandler.Method, new AddImportParams { TextDocument = new TextDocumentIdentifier(uri), Module = module })
            .Returning<IReadOnlyList<TextEdit>?>(_cancellation.Token);

    [Fact]
    public async Task Adding_an_import_puts_it_after_the_last_import_and_not_twice()
    {
        var uri = DocumentUri.From("untitled:imports.nyx");
        Open(uri, "import nanyx/math\n\nprintln(\"hi\")\n");
        await NextPublished(uri);

        var edit = Assert.Single((await AddImport(uri, "nanyx/string"))!);
        Assert.Equal(new Range(1, 0, 1, 0), edit.Range);
        Assert.Equal("import nanyx/string\n", edit.NewText);
        Assert.Empty((await AddImport(uri, "nanyx/math"))!);
    }

    [Fact]
    public async Task Adding_an_import_to_a_document_that_does_not_parse_gives_nothing()
    {
        var uri = DocumentUri.From("untitled:broken.nyx");
        Open(uri, "def = \n");
        await NextPublished(uri);

        Assert.Null(await AddImport(uri, "nanyx/string"));
    }

    [Fact]
    public async Task A_name_that_is_no_module_finds_nothing()
    {
        Assert.Null(await Exports("nanyx/missing"));
        Assert.Null(await Exports("text"));
    }

    private async Task<LibrarySearchResult> Search(string query) =>
        await _client
            .SendRequest(LibrarySearchHandler.Method, new LibrarySearchParams { Query = query })
            .Returning<LibrarySearchResult>(_cancellation.Token);

    [Fact]
    public async Task A_search_by_type_finds_the_export_with_its_import_and_its_place()
    {
        var result = await Search("string -> list(string)");

        Assert.Null(result.Error);
        var lines = Assert.Single(result.Matches, found => found.Name == "string.lines");
        Assert.Equal("import nanyx/string", lines.Import);
        Assert.Empty(lines.Needs);
        Assert.NotNull(lines.Location);
        Assert.EndsWith("string.nyx", lines.Location.Uri.Path);
    }

    [Fact]
    public async Task A_search_lists_the_contexts_a_match_still_needs()
    {
        var result = await Search("a -> string");

        var toString = Assert.Single(result.Matches, found => found.Name == "ToString(a).toString");
        Assert.Equal(["ToString(a)"], toString.Needs);
    }

    [Fact]
    public async Task A_query_that_is_not_a_type_gives_its_error_and_no_matches()
    {
        var result = await Search("bool ->");

        Assert.Empty(result.Matches);
        Assert.StartsWith("`bool ->` is not a type", result.Error);
    }
}
