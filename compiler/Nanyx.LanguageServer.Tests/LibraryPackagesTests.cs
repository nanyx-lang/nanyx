using Nanyx.LanguageServer.Handlers;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// <c>nanyx/libraryPackages</c>, and <c>nanyx/libraryModule</c> for a package's module: the packages the library browser
/// lists beside the standard library, a document's dependencies and the libraries the compiler ships.
/// </summary>
public sealed class LibraryPackagesTests : LanguageServerTestBase
{
    private async Task<IReadOnlyList<LibraryPackageItem>> Packages(DocumentUri? uri) =>
        await _client
            .SendRequest(LibraryPackagesHandler.Method, new LibraryPackagesParams { TextDocument = uri is null ? null : new TextDocumentIdentifier(uri) })
            .Returning<IReadOnlyList<LibraryPackageItem>>(_cancellation.Token);

    private async Task<IReadOnlyList<LibraryExportItem>?> Exports(string module, DocumentUri? uri) =>
        await _client
            .SendRequest(LibraryModuleHandler.Method, new LibraryModuleParams { Name = module, TextDocument = uri is null ? null : new TextDocumentIdentifier(uri) })
            .Returning<IReadOnlyList<LibraryExportItem>?>(_cancellation.Token);

    /// <summary>A package, <c>app</c>, that depends on <c>acme.util</c> by its path, with its <c>main.nyx</c> open.</summary>
    private async Task<(DocumentUri Uri, string Strings)> OpenAppWithAPathDependency()
    {
        File.WriteAllText(TempPath("util", "util.nyxp"), """
            (package = (name = "acme.util", version = "0.2.0"))
            """.ReplaceLineEndings("\n"));
        var strings = TempPath("util", "strings.nyx");
        File.WriteAllText(strings, """
            --| Shouting and whispering.
            export module strings

            --| `s`, shouted.
            export def shout: string -> string = { s -> s ++ "!" }

            def quietly: string -> string = { s -> s }
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(TempPath("util", "hidden.nyx"), """
            module hidden

            export def secret = 1
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(TempPath("app", "app.nyxp"), """
            (
              package = (name = "app", version = "0.1.0")
              dependencies = [(package = "acme.util", from = #path("../util"))]
            )
            """.ReplaceLineEndings("\n"));
        var uri = DocumentUri.FromFileSystemPath(TempPath("app", "main.nyx"));
        Open(uri, """
            module main

            import acme.util/strings

            def loud = shout("hi")
            """.ReplaceLineEndings("\n"));
        await NextPublished(uri);
        return (uri, strings);
    }

    [Fact]
    public async Task A_document_s_dependencies_come_first_with_their_public_modules()
    {
        var (uri, _) = await OpenAppWithAPathDependency();

        var packages = await Packages(uri);

        var util = packages[0];
        Assert.Equal("acme.util", util.Name);
        Assert.Equal("0.2.0", util.Version);
        Assert.Equal("dependency", util.Source);
        var strings = Assert.Single(util.Modules);
        Assert.Equal("acme.util/strings", strings.Name);
        Assert.Equal("Shouting and whispering.", strings.Documentation);
        Assert.Contains(packages, package => package.Name == "nanyx.fs" && package.Source == "shipped");
    }

    [Fact]
    public async Task A_dependency_s_module_lists_its_exports_with_their_import_doc_and_place()
    {
        var (uri, stringsFile) = await OpenAppWithAPathDependency();

        var exports = await Exports("acme.util/strings", uri);

        var shout = Assert.Single(exports!);
        Assert.Equal("shout", shout.Name);
        Assert.Equal("function", shout.Kind);
        Assert.Equal("def shout: string -> string", shout.Signature);
        Assert.Equal("`s`, shouted.", shout.Documentation);
        Assert.Equal("import acme.util/strings", shout.Import);
        Assert.Equal(DocumentUri.FromFileSystemPath(stringsFile), shout.Location!.Uri);
        Assert.Equal(4, shout.Location.Range.Start.Line);
        Assert.Null(await Exports("acme.util/hidden", uri));
    }

    [Fact]
    public async Task A_search_with_a_document_finds_its_dependencies_exports()
    {
        var (uri, stringsFile) = await OpenAppWithAPathDependency();

        async Task<IReadOnlyList<LibrarySearchItem>> Search(DocumentUri? document) =>
            (await _client
                .SendRequest(LibrarySearchHandler.Method, new LibrarySearchParams { Query = "string -> string", TextDocument = document is null ? null : new TextDocumentIdentifier(document) })
                .Returning<LibrarySearchResult>(_cancellation.Token)).Matches;

        var shout = Assert.Single(await Search(uri), found => found.Name == "shout");
        Assert.Equal(("import acme.util/strings", "`s`, shouted."), (shout.Import, shout.Documentation));
        Assert.Equal(DocumentUri.FromFileSystemPath(stringsFile), shout.Location!.Uri);
        Assert.DoesNotContain(await Search(null), found => found.Name == "shout");
    }

    [Fact]
    public async Task Without_a_document_only_the_shipped_libraries_are_listed_and_browsed()
    {
        var packages = await Packages(null);

        Assert.All(packages, package => Assert.Equal("shipped", package.Source));
        var fs = Assert.Single(packages, package => package.Name == "nanyx.fs");
        Assert.Contains(fs.Modules, module => module.Name == "nanyx.fs/path");
        // Hosts are what a program runs under, not what it calls.
        Assert.DoesNotContain(packages, package => package.Name == "nanyx.cli.host");

        var exports = await Exports("nanyx.fs/path", null);
        Assert.NotEmpty(exports!);
        Assert.All(exports!, export => Assert.Equal("import nanyx.fs/path", export.Import));
        Assert.All(exports!, export => Assert.EndsWith(".nyx", export.Location!.Uri.Path));
    }
}
