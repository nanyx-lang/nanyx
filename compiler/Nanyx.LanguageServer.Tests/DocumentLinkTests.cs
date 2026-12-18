using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>Document links: an import to its module's file, and a manifest's dependency to its manifest or page.</summary>
public sealed class DocumentLinkTests : LanguageServerTestBase
{
    private async Task<List<DocumentLink>> LinksIn(DocumentUri uri) =>
        (await _client.TextDocument.RequestDocumentLink(
            new DocumentLinkParams { TextDocument = new TextDocumentIdentifier(uri) },
            _cancellation.Token))?.ToList() ?? [];

    [Fact]
    public void Server_advertises_document_links()
    {
        Assert.NotNull(_client.ServerSettings.Capabilities.DocumentLinkProvider);
    }

    [Fact]
    public async Task An_import_links_to_its_modules_file_in_the_package_or_the_standard_library()
    {
        await RestartWithAsync(TestSettings with { StandardLibrarySource = new StandardLibrarySource(TempPath("stdlib")) });
        File.WriteAllText(TempPath("app.nyxp"), """
            (package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]))
            """.ReplaceLineEndings("\n"));
        var shapes = TempPath("src", "shapes.nyx");
        File.WriteAllText(shapes, """
            module shapes

            export def origin: int = 0
            """.ReplaceLineEndings("\n"));
        var mainText = """
            module main

            import app/shapes
            import nanyx/string as t

            def here = (origin, t.string.uppercase("hi"))
            """.ReplaceLineEndings("\n");
        File.WriteAllText(TempPath("src", "main.nyx"), mainText);
        var main = DocumentUri.FromFileSystemPath(TempPath("src", "main.nyx"));

        Open(main, mainText);
        Assert.Empty((await NextPublished(main)).Diagnostics!);

        var links = await LinksIn(main);
        Assert.Equal(
            [
                (new Range(2, 7, 2, 17), DocumentUri.FromFileSystemPath(shapes)),
                (new Range(3, 7, 3, 19), DocumentUri.FromFileSystemPath(TempPath("stdlib", "nanyx", "string.nyx")))
            ],
            links.Select(link => (link.Range, link.Target!)));
    }

    [Fact]
    public async Task A_manifest_links_a_path_dependency_to_its_manifest_and_an_index_one_to_its_page()
    {
        var library = TempPath("lib", "lib.nyxp");
        File.WriteAllText(library, """
            package = (name = "acme.lib", version = "0.1.0", sources = ["src/**/*.nyx"])
            """.ReplaceLineEndings("\n"));
        var manifestText = """
            package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"])

            dependencies = [
              (package = "acme.lib", from = #path("../lib"))
              (package = "acme.web", from = #version("1.2"))
            ]
            """.ReplaceLineEndings("\n");
        var manifestPath = TempPath("app", "app.nyxp");
        File.WriteAllText(manifestPath, manifestText);
        var manifest = DocumentUri.FromFileSystemPath(manifestPath);

        Open(manifest, manifestText);
        await NextPublished(manifest);

        var links = await LinksIn(manifest);
        Assert.Equal(
            [
                (new Range(3, 38, 3, 46), DocumentUri.FromFileSystemPath(library)),
                (new Range(4, 13, 4, 23), DocumentUri.From("https://packages.nanyx.dev/packages/acme.web"))
            ],
            links.Select(link => (link.Range, link.Target!)));
    }
}
