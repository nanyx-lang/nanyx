using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nanyx.LanguageServer.Tests;

/// <summary>Go to Implementations and Go to Type Definition.</summary>
public sealed class ImplementationTests : LanguageServerTestBase
{
    private async Task<List<Location>> ImplementationsAt(DocumentUri uri, int line, int character) =>
        (await _client.TextDocument.RequestImplementation(
            new ImplementationParams { TextDocument = new TextDocumentIdentifier(uri), Position = new Position(line, character) },
            _cancellation.Token))?.Select(found => found.Location!).ToList() ?? [];

    private async Task<List<Location>> TypeDefinitionsAt(DocumentUri uri, int line, int character) =>
        (await _client.TextDocument.RequestTypeDefinition(
            new TypeDefinitionParams { TextDocument = new TextDocumentIdentifier(uri), Position = new Position(line, character) },
            _cancellation.Token))?.Select(found => found.Location!).ToList() ?? [];

    [Fact]
    public void Server_advertises_implementations_and_type_definitions()
    {
        Assert.NotNull(_client.ServerSettings.Capabilities.ImplementationProvider);
        Assert.NotNull(_client.ServerSettings.Capabilities.TypeDefinitionProvider);
    }

    [Fact]
    public async Task Implementations_of_a_context_are_the_types_that_attach_its_members_and_the_uses_that_load_it()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("implementations.nyx"));

        Open(uri, """
            context Shape = (area: () -> float, name: () -> string)
            type Square = (side: float)
            def Square.area = { s: Square -> s.side * s.side }
            def Square.name = { _: Square -> "square" }
            type Line = (length: float)
            def Line.name = { _: Line -> "line" }
            def describe: [Shape] () -> string = { _ -> name() }
            def main = {
              use Shape(area = { _ -> 1.0 }, name = { _ -> "unit" })
              describe()
            }
            """.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        // On the context's name: the type that attaches every member, but not `Line`, which attaches one, then the `use`.
        Assert.Equal(
            [new Range(2, 4, 2, 15), new Range(3, 4, 3, 15), new Range(8, 6, 8, 11)],
            (await ImplementationsAt(uri, 0, 9)).Select(location => location.Range));
        // On a member, where the def calls it: the type's definition of that member.
        Assert.Equal([new Range(3, 4, 3, 15)], (await ImplementationsAt(uri, 6, 46)).Select(location => location.Range));
    }

    [Fact]
    public async Task Implementations_of_a_context_are_found_in_the_other_files_of_a_package()
    {
        File.WriteAllText(TempPath("app.nyxp"), """
            (package = (name = "app", version = "0.1.0", sources = ["src/**/*.nyx"]))
            """.ReplaceLineEndings("\n"));
        var shapesText = """
            module shapes

            export context Named = (label: () -> string)
            """.ReplaceLineEndings("\n");
        File.WriteAllText(TempPath("src", "shapes.nyx"), shapesText);
        var square = TempPath("src", "square.nyx");
        File.WriteAllText(square, """
            module square

            import app/shapes

            export type Square = (side: int)
            export def Square.label = { _: Square -> "square" }
            """.ReplaceLineEndings("\n"));
        var shapes = DocumentUri.FromFileSystemPath(TempPath("src", "shapes.nyx"));

        Open(shapes, shapesText);
        Assert.Empty((await NextPublished(shapes)).Diagnostics!);

        var found = Assert.Single(await ImplementationsAt(shapes, 2, 17));
        Assert.Equal((DocumentUri.FromFileSystemPath(square), new Range(5, 11, 5, 23)), (found.Uri, found.Range));
    }

    [Fact]
    public async Task Implementations_of_a_prelude_context_include_the_standard_librarys()
    {
        await RestartWithAsync(TestSettings with { StandardLibrarySource = new StandardLibrarySource(TempPath("stdlib")) });
        var uri = DocumentUri.FromFileSystemPath(TempPath("ord.nyx"));

        Open(uri, """
            type Point = protected (x: int, y: int)
            def Point.compare = { a: Point, b: Point -> int.compare(a.x, b.x) }
            def least: [Ord(a)] a, a -> a = { a, b -> match compare(a, b) | #greater -> b | _ -> a }
            """.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        // The module's own `Point.compare`, and the prelude's `int.compare`.
        var implementations = await ImplementationsAt(uri, 2, 13);
        Assert.Contains(implementations, location => location.Uri == uri && location.Range == new Range(1, 4, 1, 17));
        Assert.Contains(implementations, location => location.Uri.Path.EndsWith("prelude-contexts.nyx"));
    }

    [Fact]
    public async Task Type_definition_of_a_value_is_its_types_and_each_type_in_its_arguments()
    {
        var uri = DocumentUri.FromFileSystemPath(TempPath("type-definition.nyx"));

        Open(uri, """
            type Point = (x: int, y: int)
            type Segment = (from: Point, to: Point)
            def origin = Point(x = 0, y = 0)
            def points = [origin]
            def segment = Segment(from = origin, to = origin)
            def start = segment.from
            """.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        // A def's name, and a use of it.
        Assert.Equal([new Range(0, 5, 0, 10)], (await TypeDefinitionsAt(uri, 2, 5)).Select(location => location.Range));
        Assert.Equal([new Range(0, 5, 0, 10)], (await TypeDefinitionsAt(uri, 3, 15)).Select(location => location.Range));
        // A list of points: `list` has no definition, `Point` does.
        Assert.Equal([new Range(0, 5, 0, 10)], (await TypeDefinitionsAt(uri, 3, 5)).Select(location => location.Range));
        // A field access.
        Assert.Equal([new Range(0, 5, 0, 10)], (await TypeDefinitionsAt(uri, 5, 21)).Select(location => location.Range));
        Assert.Equal([new Range(1, 5, 1, 12)], (await TypeDefinitionsAt(uri, 5, 13)).Select(location => location.Range));
    }

    [Fact]
    public async Task Type_definition_of_a_standard_library_type_is_in_its_source()
    {
        await RestartWithAsync(TestSettings with { StandardLibrarySource = new StandardLibrarySource(TempPath("stdlib")) });
        var uri = DocumentUri.FromFileSystemPath(TempPath("instant.nyx"));

        Open(uri, """
            def later = { at: Instant -> at }
            """.ReplaceLineEndings("\n"));
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        // `type Instant = private int`, on line 17 of the prelude's file.
        var found = Assert.Single(await TypeDefinitionsAt(uri, 0, 30));
        Assert.EndsWith("prelude-instant.nyx", found.Uri.Path);
        Assert.Equal(new Range(16, 12, 16, 19), found.Range);
    }
}
