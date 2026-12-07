using MediatR;
using Microsoft.FSharp.Core;
using Newtonsoft.Json;
using NyxCompiler;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>The parameters of <c>nanyx/tests</c>: a package's directory, or a script's full path.</summary>
[Parallel, Method(TestsHandler.Method, Direction.ClientToServer)]
public sealed record TestsParams : IRequest<TestsResult>
{
    public required string Target { get; init; }
}

/// <summary>
/// The crash a test is marked to expect: <c>Text</c> for one whose message contains it, <c>@test(#crashes("too big"))</c>,
/// and none for any crash, <c>@test(#crashes)</c>.
/// </summary>
public sealed record ExpectedCrashResult
{
    public string? Text { get; init; }
}

/// <summary>
/// A test as <c>nanyx test --list --format json</c> writes it: its full name, its module, its own name, the full path of
/// its file and the line and column it is written at, from 1, whether it is <c>#io</c>, the crash it expects, and for a
/// row of a test marked <c>@test(#cases(rows))</c>, the row's number, from 1, and its values as they are written.
/// </summary>
public sealed record ListedTestResult
{
    public required string Name { get; init; }
    public required string Module { get; init; }
    public required string Test { get; init; }
    public required string File { get; init; }
    public required int Line { get; init; }
    public required int Column { get; init; }
    public required bool Io { get; init; }
    public ExpectedCrashResult? Crashes { get; init; }
    /// <summary>Left out for a test that isn't a row, rather than written <c>null</c>, which an extension before 0.9.80 read as a row.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public int? Row { get; init; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? Values { get; init; }
}

/// <summary>
/// An error that kept a package's tests from being listed: its code and message, and the full path of the file it is
/// in with the line and column it is at, from 1, when it has a place.
/// </summary>
public sealed record ListingErrorResult
{
    public required string Code { get; init; }
    public required string Message { get; init; }
    public string? File { get; init; }
    public int? Line { get; init; }
    public int? Column { get; init; }
}

/// <summary>A package's or a script's tests, and whether its test build checked well enough for them to run.</summary>
public sealed record TestsResult
{
    public required bool Built { get; init; }
    public required IReadOnlyList<ListedTestResult> Tests { get; init; }
    /// <summary>Why the package couldn't be read, if it couldn't.</summary>
    public string? Error { get; init; }
    /// <summary>The full path of the package's manifest, when it couldn't be read and has one.</summary>
    public string? Manifest { get; init; }
    /// <summary>
    /// The errors in the package's manifest, and in what it names, when it couldn't be read: the ones the editor shows in
    /// the manifest, each at its place. None when the manifest itself shows none, and <c>Error</c> is all there is.
    /// </summary>
    public IReadOnlyList<ListingErrorResult> Errors { get; init; } = [];
}

/// <summary>
/// <c>nanyx/tests</c>: the tests of a package or a script, as <c>nanyx test --list</c> lists them, from a check made in
/// this process (see <c>TestListing</c>), for the extension's Testing view. A script open in the editor is read from
/// its last compile; a package's test build is checked here, reusing the modules the server has checked already, so
/// that listing again after a save checks only what changed, and no process is started.
/// </summary>
public sealed class TestsHandler : IJsonRpcRequestHandler<TestsParams, TestsResult>
{
    public const string Method = "nanyx/tests";

    private readonly DocumentStore _documents;
    private readonly ServerSettings _settings;

    public TestsHandler(DocumentStore documents, ServerSettings settings)
    {
        _documents = documents;
        _settings = settings;
    }

    public Task<TestsResult> Handle(TestsParams request, CancellationToken cancellationToken) =>
        Task.Run(() => List(request.Target), cancellationToken);

    private TestsResult List(string target)
    {
        var full = Path.GetFullPath(target);
        if (Directory.Exists(full) || full.EndsWith(ManifestModule.extension, StringComparison.OrdinalIgnoreCase))
        {
            var listed = TestListing.ofPackage(_settings.PackageStore(), full);
            return listed.IsError ? Failed(full, listed.ErrorValue) : Of(listed.ResultValue);
        }

        // A script with tests in its doc comments is listed from its test build, which has them (see TestListing).
        var lastGood = _documents.TryGet(DocumentUri.File(full))?.LastGood;
        var text = lastGood?.Text ?? (File.Exists(full) ? SharedFiles.readText(full) : string.Empty);
        return Of(TestListing.ofScriptBuild(
            _settings.PackageStore(),
            full,
            text,
            FuncConvert.FromFunc(() => lastGood?.Compiled ?? Script.compileFileIn(_settings.PackageStore(), full))));
    }

    /// <summary>
    /// The listing of the package <paramref name="full"/> names, whose tests couldn't be listed for <paramref name="error"/>:
    /// with its manifest, and the errors the editor shows in it, from the same check of it.
    /// </summary>
    private TestsResult Failed(string full, string error)
    {
        var manifest = ManifestOf(full);
        var errors = manifest is null
            ? []
            : PackageModule.compileManifestFrom(_settings.PackageStore(), manifest, SharedFiles.readText(manifest)).Diagnostics
                .Where(NyxCompiler.Diagnostics.isError)
                .Select(diagnostic => new ListingErrorResult
                {
                    Code = diagnostic.Code,
                    Message = diagnostic.Message,
                    File = diagnostic.Span?.Value.File,
                    Line = diagnostic.Span?.Value.StartLine + 1,
                    Column = diagnostic.Span?.Value.StartColumn + 1
                })
                .ToList();
        return new TestsResult { Built = false, Tests = [], Error = error, Manifest = manifest, Errors = errors };
    }

    /// <summary>The manifest <paramref name="full"/> is, or the one in its directory or the nearest above it.</summary>
    private static string? ManifestOf(string full)
    {
        if (File.Exists(full))
        {
            return full;
        }

        var found = ManifestModule.tryFind(full);
        return found.IsOk && found.ResultValue is { } manifest ? manifest.Value : null;
    }

    private static TestsResult Of(TestListing.Listing listing) => new()
    {
        Built = listing.Built,
        Tests = listing.Tests.Select(test => new ListedTestResult
        {
            Name = Microsoft.FSharp.Core.FSharpOption<TestRow>.get_IsSome(test.Row)
                ? TestListing.rowName(test.Module, test.Name, test.Row.Value.Number)
                : TestListing.fullName(test.Module, test.Name),
            Module = test.Module,
            Test = test.Name,
            File = test.Span.File,
            Line = test.Span.StartLine + 1,
            Column = test.Span.StartColumn + 1,
            Io = test.Io,
            Crashes = Microsoft.FSharp.Core.FSharpOption<ExpectedCrash>.get_IsNone(test.Crashes)
                ? null
                : new ExpectedCrashResult { Text = test.Crashes.Value is ExpectedCrash.CrashContaining containing ? containing.text : null },
            Row = test.Row?.Value.Number,
            Values = test.Row?.Value.Values
        }).ToList()
    };
}
