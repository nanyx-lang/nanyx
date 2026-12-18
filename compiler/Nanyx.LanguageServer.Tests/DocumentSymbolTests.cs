using System.IO.Pipelines;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using OmniSharp.Extensions.LanguageServer.Client;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using Linter = NyxCompiler.Linter;
using LinterOptions = NyxCompiler.LinterOptions;
using Fix = NyxCompiler.Fix;
using Report = NyxCompiler.Report;
using Rule = NyxCompiler.Rule;
using SemanticModel = NyxCompiler.SemanticModel;
using Severity = NyxCompiler.Severity;

namespace Nanyx.LanguageServer.Tests;

/// <summary>Document symbols: the outline of a document.</summary>
public sealed class DocumentSymbolTests : LanguageServerTestBase
{
    [Fact]
    public void Server_advertises_document_symbols()
    {
        Assert.NotNull(_client.ServerSettings.Capabilities.DocumentSymbolProvider);
    }

    [Fact]
    public async Task Document_symbols_are_the_declarations_with_those_inside_them()
    {
        var uri = DocumentUri.Parse("untitled:Untitled-6");

        Open(uri, "type Point = (x: int, y: int)\ndef area = { s ->\n  def side = s\n  side * side\n}\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var symbols = await DocumentSymbols(uri);
        Assert.Equal(["Point", "area"], symbols.Select(symbol => symbol.Name));

        var point = symbols[0];
        Assert.Equal(SymbolKind.Struct, point.Kind);
        Assert.Equal(new Range(0, 0, 0, 29), point.Range);
        Assert.Equal(new Range(0, 5, 0, 10), point.SelectionRange);
        Assert.Equal(["x", "y"], point.Children!.Select(child => child.Name));
        Assert.All(point.Children!, child => Assert.Equal(SymbolKind.Field, child.Kind));

        var area = symbols[1];
        Assert.Equal(SymbolKind.Function, area.Kind);
        Assert.Equal(new Range(1, 0, 4, 1), area.Range);
        var side = Assert.Single(area.Children!);
        Assert.Equal(("side", SymbolKind.Variable, new Range(2, 6, 2, 10)), (side.Name, side.Kind, side.SelectionRange));
    }

    [Fact]
    public async Task Document_symbols_name_a_custom_pattern_by_its_tags()
    {
        var uri = DocumentUri.Parse("untitled:Untitled-Patterns");

        Open(uri, "pattern int -> #Even | #Odd = { n -> if n % 2 == 0 then #Even else #Odd }\ndef parse = { (s: string) ->\n  pattern string -> #Num(float) | _ = { t -> _ }\n  0\n}\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        var symbols = await DocumentSymbols(uri);
        Assert.Equal(
            [("#Even | #Odd", "pattern", SymbolKind.Function), ("parse", null, SymbolKind.Function)],
            symbols.Select(symbol => (symbol.Name, symbol.Detail, symbol.Kind)));
        var local = Assert.Single(symbols[1].Children!);
        Assert.Equal(("#Num", "pattern", new Range(2, 10, 2, 35)), (local.Name, local.Detail, local.SelectionRange));
    }
    [Fact]
    public async Task A_dimension_is_a_struct_and_a_unit_a_constant()
    {
        var uri = DocumentUri.Parse("untitled:Untitled-Measures");

        Open(uri, "dimension Length(float)\n\n@baseUnit unit m: Length\nunit km: Length = 1_000m\n\ndef walk = 2km + 350m\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        Assert.Equal(
            [
                ("Length", SymbolKind.Struct, new Range(0, 10, 0, 16)),
                ("m", SymbolKind.Constant, new Range(2, 15, 2, 16)),
                ("km", SymbolKind.Constant, new Range(3, 5, 3, 7)),
                ("walk", SymbolKind.Variable, new Range(5, 4, 5, 8))
            ],
            (await DocumentSymbols(uri)).Select(symbol => (symbol.Name, symbol.Kind, symbol.SelectionRange)));
    }

    [Fact]
    public async Task Document_symbols_of_text_that_does_not_parse_are_the_last_good_ones_not_edited_since()
    {
        var uri = DocumentUri.Parse("untitled:Untitled-7");

        Open(uri, "def one = 1\ndef two = 2\n");
        Assert.Empty((await NextPublished(uri)).Diagnostics!);

        // The second def no longer parses, and is left out; the first, not edited, keeps its symbol.
        Change(uri, 2, "def one = 1\ndef two = (\n");
        Assert.NotEmpty((await NextPublished(uri)).Diagnostics!);

        var symbol = Assert.Single(await DocumentSymbols(uri));
        Assert.Equal(("one", new Range(0, 4, 0, 7)), (symbol.Name, symbol.SelectionRange));
    }
}
