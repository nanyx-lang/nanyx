using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// Completion on a script's <c>::install</c> and <c>::host</c> lines: the packages the index lists and the compiler
/// ships, each written with a space after it, which asks for its versions next, newest first.
/// </summary>
public sealed class ScriptPackageCompletionTests : LanguageServerTestBase
{
    /// <summary>
    /// Restarts the server with a package index on disk that lists acme.core at 1.0.0 and 1.2.0 and acme.web.host at
    /// 0.1.0, and the packages the compiler ships.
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
        List("acme.web.host", "0.1.0");
        var user = NyxCompiler.SeededPackages.user();
        await RestartWithAsync(TestSettings with { Packages = () => new NyxCompiler.PackageStore(user.Cache, index, user.GitHub, user.Seed) });
    }

    private async Task<DocumentUri> OpenScript(string text)
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("script.nyx"));
        Open(uri, text);
        await NextPublished(uri);
        return uri;
    }

    [Fact]
    public async Task An_install_line_offers_the_packages_the_index_lists_and_the_compiler_ships_but_no_hosts()
    {
        await WithIndex();
        var uri = await OpenScript("::install acme.c\n");

        var items = await CompletionsAt(uri, 0, 16);
        var core = Assert.Single(items, item => item.Label == "acme.core");
        // The name and a space, where its version goes, which the editor is asked to complete next.
        Assert.Equal(("acme.core ", new Range(0, 10, 0, 16)), (core.TextEdit?.TextEdit?.NewText, core.TextEdit?.TextEdit?.Range));
        Assert.Equal("editor.action.triggerSuggest", core.Command?.Name);
        Assert.Contains(items, item => item.Label == "nanyx.lint");
        Assert.DoesNotContain(items, item => item.Label.EndsWith(".host"));
    }

    [Fact]
    public async Task A_host_line_offers_only_hosts()
    {
        await WithIndex();
        var uri = await OpenScript("::host \n");

        var labels = (await CompletionsAt(uri, 0, 7)).Select(item => item.Label).ToList();
        Assert.Contains("acme.web.host", labels);
        Assert.Contains("nanyx.cli.host", labels);
        Assert.All(labels, label => Assert.EndsWith(".host", label));
    }

    [Fact]
    public async Task After_the_package_and_a_space_its_versions_are_offered_newest_first()
    {
        await WithIndex();
        var uri = await OpenScript("::install acme.core \n");

        var items = await CompletionsAt(uri, 0, 20);
        Assert.Equal(["1.2.0", "1.0.0"], items.Select(item => item.Label));
        Assert.Equal("acme.core, newest", items[0].Detail);
    }
}
