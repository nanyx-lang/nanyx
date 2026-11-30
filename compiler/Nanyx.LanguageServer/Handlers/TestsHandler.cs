using MediatR;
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
/// its file and the line and column it is written at, from 1, whether it is <c>#io</c>, and the crash it expects.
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
}

/// <summary>A package's or a script's tests, and whether its test build checked well enough for them to run.</summary>
public sealed record TestsResult
{
    public required bool Built { get; init; }
    public required IReadOnlyList<ListedTestResult> Tests { get; init; }
    /// <summary>Why the package couldn't be read, if it couldn't.</summary>
    public string? Error { get; init; }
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
            return listed.IsError
                ? new TestsResult { Built = false, Tests = [], Error = listed.ErrorValue }
                : Of(listed.ResultValue);
        }

        var compiled = _documents.TryGet(DocumentUri.File(full))?.LastGood?.Compiled
            ?? Script.compileFileIn(_settings.PackageStore(), full);
        return Of(TestListing.ofScript(full, compiled));
    }

    private static TestsResult Of(TestListing.Listing listing) => new()
    {
        Built = listing.Built,
        Tests = listing.Tests.Select(test => new ListedTestResult
        {
            Name = TestListing.fullName(test.Module, test.Name),
            Module = test.Module,
            Test = test.Name,
            File = test.Span.File,
            Line = test.Span.StartLine + 1,
            Column = test.Span.StartColumn + 1,
            Io = test.Io,
            Crashes = Microsoft.FSharp.Core.FSharpOption<ExpectedCrash>.get_IsNone(test.Crashes)
                ? null
                : new ExpectedCrashResult { Text = test.Crashes.Value is ExpectedCrash.CrashContaining containing ? containing.text : null }
        }).ToList()
    };
}
