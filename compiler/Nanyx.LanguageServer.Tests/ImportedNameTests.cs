using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// A name an import lists to bring in unqualified, <c>Shape</c> in <c>import shapes as shapes &amp; (Shape, Logger)</c>, is
/// what it names in the imported module, for hover and go to definition, not the import (#3624).
/// </summary>
public sealed class ImportedNameTests : LanguageServerTestBase
{
    private const string Shapes = """
        module shapes

        export type Shape =
          | #circle(float)
          | #square(float)

        export context Logger = (log: string -> ())

        export def area: Shape -> float = { s ->
          match s
            | #circle(radius) -> 3.14 * radius * radius
            | #square(side) -> side * side
        }

        """;

    // `import shapes as shapes & (Shape, Logger, area)`: the alias at 17, `Shape` at 27, `Logger` at 34, `area` at 42.
    private const string Main = """
        module main

        import shapes as shapes & (Shape, Logger, area)

        def size: Shape -> float = { s -> area(s) }

        """;

    private async Task WithShapes(Func<string, DocumentUri, Task> test)
    {
        var directory = Directory.CreateTempSubdirectory("nanyx-imported-name-");
        try
        {
            WritePackageManifest(directory.FullName);
            var shapesPath = Path.Combine(directory.FullName, "shapes.nyx");
            File.WriteAllText(shapesPath, Shapes.ReplaceLineEndings("\n"));
            var uri = DocumentUri.FromFileSystemPath(Path.Combine(directory.FullName, "main.nyx"));
            Open(uri, Main.ReplaceLineEndings("\n"));
            Assert.Empty((await NextPublished(uri)).Diagnostics!);
            await test(shapesPath, uri);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Hover_on_a_name_an_import_lists_shows_what_it_names()
    {
        await WithShapes(async (_, uri) =>
        {
            var shape = await HoverAt(uri, 2, 29);
            Assert.StartsWith("```nanyx\ntype Shape", shape?.Contents.MarkupContent?.Value);
            Assert.Equal(new Range(2, 27, 2, 32), shape?.Range);

            var logger = await HoverAt(uri, 2, 35);
            Assert.StartsWith("```nanyx\ncontext Logger", logger?.Contents.MarkupContent?.Value);
            Assert.Equal(new Range(2, 34, 2, 40), logger?.Range);

            var area = await HoverAt(uri, 2, 43);
            Assert.StartsWith("```nanyx\ndef area: Shape -> float\n```", area?.Contents.MarkupContent?.Value);
            Assert.Equal(new Range(2, 42, 2, 46), area?.Range);

            // The import's path and its alias are still the module.
            Assert.StartsWith("```nanyx\nmodule shapes\n```", (await HoverAt(uri, 2, 8))?.Contents.MarkupContent?.Value);
            Assert.StartsWith("```nanyx\nmodule shapes\n```", (await HoverAt(uri, 2, 19))?.Contents.MarkupContent?.Value);
        });
    }

    [Fact]
    public async Task Definition_of_a_name_an_import_lists_is_its_declaration_in_the_imported_module()
    {
        await WithShapes(async (shapesPath, uri) =>
        {
            var shapes = DocumentUri.FromFileSystemPath(shapesPath);
            Assert.Equal(new Location { Uri = shapes, Range = new Range(2, 12, 2, 17) }, await SingleDefinitionAt(uri, 2, 29));
            Assert.Equal(new Location { Uri = shapes, Range = new Range(6, 15, 6, 21) }, await SingleDefinitionAt(uri, 2, 35));
            Assert.Equal(new Location { Uri = shapes, Range = new Range(8, 11, 8, 15) }, await SingleDefinitionAt(uri, 2, 43));
        });
    }

    [Fact]
    public async Task Prepare_rename_on_a_name_an_import_lists_offers_the_name()
    {
        // Rename writes an import's list of names with the rest of what it renames (#3978).
        await WithShapes(async (_, uri) =>
        {
            var prepared = await _client.TextDocument.PrepareRename(
                new PrepareRenameParams { TextDocument = new TextDocumentIdentifier(uri), Position = new Position(2, 29) },
                _cancellation.Token);
            Assert.Equal(("Shape", new Range(2, 27, 2, 32)), (prepared!.PlaceholderRange!.Placeholder, prepared.PlaceholderRange.Range));
        });
    }
}
