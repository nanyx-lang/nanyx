using Nanyx.LanguageServer.Handlers;
using OmniSharp.Extensions.LanguageServer.Protocol;
using Xunit;

namespace Nanyx.LanguageServer.Tests;

/// <summary>
/// <c>nanyx/tests</c>: a package's or a script's tests, as <c>nanyx test --list</c> lists them, listed in the server's
/// own process for the extension's Testing view.
/// </summary>
public sealed class TestsRequestTests : LanguageServerTestBase
{
    private async Task<TestsResult> Tests(string target) =>
        await _client
            .SendRequest(TestsHandler.Method, new TestsParams { Target = target })
            .Returning<TestsResult>(_cancellation.Token);

    private void WritePackage(params (string Path, string Text)[] files)
    {
        File.WriteAllText(TempPath("tested.nyxp"), """
            (package = (name = "tested", version = "0.1.0", sources = ["src/**/*.nyx"]))
            """.ReplaceLineEndings("\n"));
        foreach (var (path, text) in files)
        {
            File.WriteAllText(TempPath(path.Split('/')), text.ReplaceLineEndings("\n"));
        }
    }

    [Fact]
    public async Task A_packages_tests_are_listed_with_their_names_places_and_marks()
    {
        WritePackage(
            ("src/geometry.nyx", """
                export module geometry

                export def double: int -> int = { n -> n * 2 }

                @test
                def `adds` = {
                  assert(double(2) == 4)
                }

                @test(#crashes("too big"))
                def `adds twice` = {
                  assert(double(double(1)) == 4)
                }
                """),
            ("src/shapes.nyx", """
                export module shapes

                @test(#io)
                def squares = {
                  assert(3 * 3 == 9)
                }
                """));

        var result = await Tests(TempPath());

        Assert.True(result.Built);
        Assert.Null(result.Manifest);
        Assert.Empty(result.Errors);
        Assert.Equal(
            [
                ("geometry.adds", "geometry", "adds", TempPath("src", "geometry.nyx"), 6, 1, false, (string?)null),
                ("geometry.`adds twice`", "geometry", "adds twice", TempPath("src", "geometry.nyx"), 11, 1, false, "too big"),
                ("shapes.squares", "shapes", "squares", TempPath("src", "shapes.nyx"), 4, 1, true, null)
            ],
            result.Tests.Select(test => (test.Name, test.Module, test.Test, Path.GetFullPath(test.File), test.Line, test.Column, test.Io, test.Crashes?.Text)));
    }

    [Fact]
    public async Task A_test_that_isnt_a_row_has_no_row_or_values_in_the_reply_rather_than_nulls()
    {
        // An extension before 0.9.80 read "row": null as a row, and showed a [null] child under every test.
        WritePackage(("src/geometry.nyx", """
            export module geometry

            def doubles = [
              | input | expected |
              | 1     | 2        |
            ]

            @test
            def adds = {
              assert(1 + 1 == 2)
            }

            @test(#cases(doubles))
            def `doubles each` = { (input, expected) ->
              assert(input * 2 == expected)
            }
            """));

        var reply = await _client
            .SendRequest(TestsHandler.Method, new TestsParams { Target = TempPath() })
            .Returning<Newtonsoft.Json.Linq.JObject>(_cancellation.Token);

        var tests = reply["tests"]!.Children<Newtonsoft.Json.Linq.JObject>().ToDictionary(test => (string)test["test"]!);
        Assert.False(tests["adds"].ContainsKey("row"));
        Assert.False(tests["adds"].ContainsKey("values"));
        Assert.Equal(1, (int)tests["doubles each"]["row"]!);
        Assert.Equal("(input = 1, expected = 2)", (string)tests["doubles each"]["values"]!);
    }

    [Fact]
    public async Task Each_row_of_a_test_marked_cases_is_listed_with_its_number_and_values()
    {
        WritePackage(("src/geometry.nyx", """
            export module geometry

            def doubles = [
              | input | expected |
              | 1     | 2        |
              | 21    | 42       |
            ]

            @test(#cases(doubles))
            def `doubles each` = { (input, expected) ->
              assert(input * 2 == expected)
            }
            """));

        var result = await Tests(TempPath());

        Assert.True(result.Built);
        Assert.Equal(
            [
                ("geometry.`doubles each` [1]", "doubles each", 10, (int?)1, "(input = 1, expected = 2)"),
                ("geometry.`doubles each` [2]", "doubles each", 10, 2, "(input = 21, expected = 42)")
            ],
            result.Tests.Select(test => (test.Name, test.Test, test.Line, test.Row, test.Values)));
    }

    [Fact]
    public async Task A_package_that_doesnt_parse_lists_no_tests_and_says_it_wasnt_built()
    {
        WritePackage(("src/broken.nyx", """
            module broken

            @test
            def works = {
              assert(true)
            }

            def = 2
            """));

        var result = await Tests(TempPath());

        Assert.False(result.Built);
        Assert.Empty(result.Tests);
    }

    [Fact]
    public async Task A_package_whose_manifest_has_an_error_gives_its_manifest_and_the_error_at_its_place()
    {
        WritePackage(("src/checks.nyx", """
            module checks

            @test
            def works = {
              assert(true)
            }
            """));
        File.WriteAllText(TempPath("tested.nyxp"), """
            package = (name = "tested", version = "0.1.0", sources = ["src/**/*.nyx"])
            host = (package = "nanyx.console")
            """.ReplaceLineEndings("\n"));

        var result = await Tests(TempPath());

        Assert.False(result.Built);
        Assert.Empty(result.Tests);
        Assert.NotNull(result.Error);
        Assert.Equal(TempPath("tested.nyxp"), result.Manifest);
        var error = Assert.Single(result.Errors);
        Assert.Equal(("NYX0054", TempPath("tested.nyxp"), 2, 19), (error.Code, Path.GetFullPath(error.File!), error.Line, error.Column));
        Assert.Contains("'nanyx.cli.host'", error.Message);
    }

    [Fact]
    public async Task An_open_scripts_tests_are_listed_from_its_compile()
    {
        var script = TempPath("checks.nyx");
        var uri = DocumentUri.FromFileSystemPath(script);
        Open(uri, """
            @test
            def `one is one` = {
              assert(1 == 1)
            }
            """.ReplaceLineEndings("\n"));
        await NextPublished(uri);

        var result = await Tests(script);

        Assert.True(result.Built);
        var test = Assert.Single(result.Tests);
        Assert.Equal(("one is one", 2, 1), (test.Test, test.Line, test.Column));
    }

    [Fact]
    public async Task A_scripts_doc_tests_are_listed_with_its_tests_at_their_fences()
    {
        var script = TempPath("adder.nyx");
        var uri = DocumentUri.FromFileSystemPath(script);
        Open(uri, """
            --| Adds.

              ```nanyx test
              assert(add(1, 2) == 3)
              ```
            def add = { x, y -> x + y }

            @test
            def `adds` = {
              assert(add(1, 1) == 2)
            }
            """.ReplaceLineEndings("\n"));
        await NextPublished(uri);

        var result = await Tests(script);

        Assert.True(result.Built);
        Assert.Equal(
            new[] { ("adds", 9, 1), ("example 1", 3, 3) },
            result.Tests.Select(test => (test.Test, test.Line, test.Column)).ToArray());
    }
}
