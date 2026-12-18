using OmniSharp.Extensions.LanguageServer.Protocol;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// Hover and completion in a <c>.nyxp</c> manifest: a field's name says what the field is, and where a field's name
/// goes, the fields the record there may have are offered, a host's settings in its <c>settings</c>, and the tags where
/// a tag goes.
/// </summary>
public sealed class ManifestEditingTests : LanguageServerTestBase
{
    /// <summary>Opens <paramref name="text"/> as a manifest and waits for its check, which the requests come after.</summary>
    private async Task<DocumentUri> OpenManifest(string text)
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("demo", "demo.nyxp"));
        Open(uri, text.ReplaceLineEndings("\n"));
        await NextPublished(uri);
        return uri;
    }

    [Fact]
    public async Task Hover_on_a_field_shows_its_type_and_the_doc_comment_nanyx_manifest_gives_it()
    {
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            dependencies = [(package = "acme.core", from = #path("../core"))]
            """);

        var name = await HoverAt(uri, 0, 13);
        Assert.StartsWith("```nanyx\npackage.name: string\n```\n\n---\n\nThe package's name, lower case", name?.Contents.MarkupContent?.Value);
        Assert.Contains("import acme.web/http", name?.Contents.MarkupContent?.Value);
        Assert.Equal(new Range(0, 11, 0, 15), name?.Range);
        // A record's field, which `nanyx/manifest` declares a type of its own.
        Assert.StartsWith("```nanyx\npackage: Package\n```", (await HoverAt(uri, 0, 3))?.Contents.MarkupContent?.Value);

        var path = await HoverAt(uri, 1, 41);
        Assert.StartsWith("```nanyx\ndependencies.from: Source\n```", path?.Contents.MarkupContent?.Value);
        Assert.Contains("relative to the manifest", path?.Contents.MarkupContent?.Value);
    }

    [Fact]
    public async Task Hover_on_a_value_or_a_field_the_manifest_has_no_place_for_shows_nothing()
    {
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0", colour = "red")
            """);

        Assert.Null(await HoverAt(uri, 0, 20));
        Assert.Null(await HoverAt(uri, 0, 47));
    }

    [Fact]
    public async Task Completion_in_package_offers_the_fields_it_does_not_have_yet_with_their_types()
    {
        var uri = await OpenManifest("""
            package = (name = "demo", )
            """);

        var items = await CompletionsAt(uri, 0, 26);
        Assert.Equal(["version", "sources", "tests", "description", "license", "repository", "nanyx", "host", "hostLibrary", "linter"], items.Select(item => item.Label));
        // Each with its type, as `nanyx/manifest` declares it.
        Assert.Equal(("HostDeclaration", "list(string)"), (items.Single(item => item.Label == "host").Detail, items.Single(item => item.Label == "tests").Detail));
    }

    [Fact]
    public async Task Completion_on_a_new_line_of_the_manifest_offers_its_fields_and_replaces_what_is_typed()
    {
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            dep
            """);

        var items = await CompletionsAt(uri, 1, 3);
        Assert.Equal(["dependencies", "modules", "linters", "lint", "host", "formatter"], items.Select(item => item.Label));
        Assert.Equal(new Range(1, 0, 1, 3), items[0].TextEdit?.TextEdit?.Range);
    }

    [Fact]
    public async Task Completion_in_a_hosts_settings_offers_the_settings_the_host_declares_with_their_defaults()
    {
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            host = (package = "nanyx.http.host", settings = ())
            """);

        var items = await CompletionsAt(uri, 1, 49);
        Assert.Equal([("port", "port = 3000"), ("client", "client = \"\"")], items.Select(item => (item.Label, item.Detail)));
    }

    [Fact]
    public async Task Completion_where_a_severity_goes_offers_the_tags()
    {
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            lint = (unusedAllows = #)
            """);

        var items = await CompletionsAt(uri, 1, 24);
        Assert.Equal(["#error", "#warning", "#info", "#hint", "#off"], items.Select(item => item.Label));
        Assert.Equal(new Range(1, 23, 1, 24), items[0].TextEdit?.TextEdit?.Range);
    }

    /// <summary>
    /// Restarts the server with a package index that lists acme.core at 1.0.0 and 1.2.0 and acme.lint at 0.1.0, and the
    /// packages the compiler ships.
    /// </summary>
    private async Task WithIndex()
    {
        var config = TempPath("index", "config.json");
        var index = Path.GetDirectoryName(config)!;
        File.WriteAllText(config, """{ "format": 1, "index": "index/" }""");
        void List(string name, params string[] versions)
        {
            var listing = Path.Combine(index, "index", "acme", $"{name}.json");
            Directory.CreateDirectory(Path.GetDirectoryName(listing)!);
            var entries = versions.Select(version => $$"""{ "version": "{{version}}", "url": "{{version}}.nyxpkg", "sha256": "0", "dependencies": {} }""");
            File.WriteAllText(listing, $$"""{ "name": "{{name}}", "versions": [{{string.Join(", ", entries)}}] }""");
        }

        List("acme.core", "1.0.0", "1.2.0");
        List("acme.lint", "0.1.0");
        var user = NyxCompiler.SeededPackages.user();
        await RestartWithAsync(TestSettings with { Packages = () => new NyxCompiler.PackageStore(user.Cache, index, user.GitHub, user.Seed) });
    }

    [Fact]
    public async Task Completion_in_a_dependencys_version_offers_the_versions_the_index_lists_newest_first_as_strings()
    {
        await WithIndex();
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            dependencies = [(package = "acme.core", from = #version())]
            """);

        var items = await CompletionsAt(uri, 1, 56);
        Assert.Equal(["\"1.2.0\"", "\"1.0.0\""], items.Select(item => item.Label));
        Assert.Equal(("\"1.2.0\"", new Range(1, 56, 1, 56)), (items[0].TextEdit?.TextEdit?.NewText, items[0].TextEdit?.TextEdit?.Range));
        Assert.Equal("acme.core, newest", items[0].Detail);
    }

    [Fact]
    public async Task Completion_after_the_opening_quote_of_a_version_replaces_the_string()
    {
        await WithIndex();
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            dependencies = [(package = "acme.core", from = #version("1."))]
            """);

        var items = await CompletionsAt(uri, 1, 59);
        Assert.Equal(["\"1.2.0\"", "\"1.0.0\""], items.Select(item => item.Label));
        Assert.Equal(new Range(1, 56, 1, 60), items[0].TextEdit?.TextEdit?.Range);
    }

    [Fact]
    public async Task Completion_in_a_linters_version_offers_the_version_the_compiler_ships_first()
    {
        await WithIndex();
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            linters = [(package = "acme.lint", from = #version()), (package = "nanyx.lint", from = #version())]
            """);

        Assert.Equal(["\"0.1.0\""], (await CompletionsAt(uri, 1, 51)).Select(item => item.Label));
        // nanyx.lint, which the compiler ships and this index doesn't list.
        var shipped = NyxCompiler.PackageStoreModule.seededCopy(NyxCompiler.SeededPackages.user(), "nanyx.lint")!.Value.Version;
        var item = Assert.Single(await CompletionsAt(uri, 1, 96));
        Assert.Equal(($"\"{shipped}\"", "nanyx.lint, shipped with the compiler"), (item.Label, item.Detail));
    }

    [Fact]
    public async Task Completion_in_a_tables_from_cell_offers_the_versions_of_the_rows_package()
    {
        await WithIndex();
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            dependencies = [
              | package     | from             |
              | "acme.lint" | #path("../lint") |
              | "acme.core" | #version()       |
            ]
            """);

        Assert.Equal(["\"1.2.0\"", "\"1.0.0\""], (await CompletionsAt(uri, 4, 27)).Select(item => item.Label));
        // Not in the package column.
        Assert.Empty(await CompletionsAt(uri, 4, 6));
    }

    [Fact]
    public async Task Completion_in_the_version_of_a_package_the_index_does_not_list_offers_nothing()
    {
        await WithIndex();
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            dependencies = [(package = "acme.missing", from = #version())]
            """);

        Assert.Empty(await CompletionsAt(uri, 1, 59));
    }

    [Fact]
    public async Task Completion_in_a_string_offers_nothing()
    {
        var uri = await OpenManifest("""
            package = (name = "demo", version = "0.1.0")
            """);

        Assert.Empty(await CompletionsAt(uri, 0, 21));
    }
}
