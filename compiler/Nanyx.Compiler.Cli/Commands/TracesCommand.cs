using Consolo;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using Nanyx.Runtime.Recording;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// <c>nanyx traces</c>: listing, pinning and unpinning the traces a project keeps of its functions' calls (#3199, see
/// <c>TraceStore</c>).
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// List, pin or unpin the traces this project keeps, in .nanyx/traces: the calls of its tests and handlers, each kept to be shown and replayed in the editor.
    /// </summary>
    /// <param name="format">How `list` writes the traces, or `replay` its report: text, for a person, as without it, or json, one JSON object a line, for a tool such as an editor, as nanyx test --format json reports.</param>
    /// <param name="dbgTo">With `replay`, a file to write the values it shows to, as nanyx run --dbg-to writes them, and not under its report.</param>
    /// <param name="arguments">`list`, with a function's name, as module.def, for its traces alone; `pin` or `unpin` and a trace's file; or `replay` and a trace's file, to run its function through the code as it is now.</param>
    [Consolo("traces")]
    public static int Traces([Consolo("format")] string? format = null, [Consolo("dbg-to")] string? dbgTo = null, params string[] arguments) =>
        TracesIn(Shell.Process, arguments, format, dbgTo);

    /// <summary>What <c>nanyx traces</c> does, run in <paramref name="shell"/>.</summary>
    internal static int TracesIn(Shell shell, string[] arguments, string? format = null, string? dbgTo = null)
    {
        var root = TraceRoot(shell);
        if (format is not (null or "text" or "json"))
        {
            shell.Error.WriteLine($"error: --format is text or json, not '{format}'");
            return UsageError;
        }

        switch (arguments)
        {
            case ["list"] when dbgTo is null:
                return ListTraces(shell, TraceStore.list(root, FSharpOption<TracedFunction>.None), format == "json");
            case ["list", var function] when dbgTo is null:
                var traces = TraceStore.list(root, FSharpOption<TracedFunction>.None).Where(trace => Names(trace.Header.Function).Contains(function)).ToList();
                if (traces.Count == 0)
                {
                    shell.Error.WriteLine($"There are no traces of '{function}': name a function as module.def, as `nanyx traces list` writes it");
                    return 1;
                }

                return ListTraces(shell, traces, format == "json");
            case [var action and ("pin" or "unpin"), var trace] when format is null && dbgTo is null:
                var path = shell.FullPath(trace);
                if (!File.Exists(path) || !path.EndsWith(TraceFile.extension, StringComparison.Ordinal) || !Path.GetFullPath(path).StartsWith(Path.GetFullPath(TraceStore.directoryIn(root)), StringComparison.Ordinal))
                {
                    shell.Error.WriteLine($"'{trace}' isn't a trace of this project: give a file `nanyx traces list` lists");
                    return 1;
                }

                if (action == "pin")
                {
                    shell.Out.WriteLine($"Pinned {shell.DisplayPath(TraceStore.pin(path))}");
                }
                else
                {
                    var kept = TraceStore.unpin(path);
                    shell.Out.WriteLine(FSharpOption<string>.get_IsSome(kept) ? $"Unpinned {shell.DisplayPath(kept.Value)}" : $"Unpinned and pruned, since the function has {TraceStore.keep} newer traces");
                }

                return 0;
            case ["replay", var trace] when dbgTo is null || format is null:
                return ReplayTrace(shell, root, trace, dbgTo, format);
            default:
                shell.Error.WriteLine("error: `nanyx traces` takes `list`, with a function's name for its traces alone, and `--format json`; `pin` or `unpin` and a trace's file; or `replay` and a trace's file, with `--dbg-to <file>` for its values or `--format json`");
                return UsageError;
        }
    }

    /// <summary>
    /// Replays the trace at <paramref name="trace"/> in the project at <paramref name="root"/>: runs its function through
    /// the code as it is now, as <c>nanyx test</c> runs a test, with each call of what is outside it answered from the
    /// trace and none made, showing each value the project's own code binds or gives, under its report or, with
    /// <paramref name="dbgTo"/>, on that channel (see <c>DbgChannel</c>). A call the trace doesn't have stops it, as a
    /// replay that diverged.
    /// </summary>
    private static int ReplayTrace(Shell shell, string root, string trace, string? dbgTo, string? format)
    {
        var path = shell.FullPath(trace);
        FSharpResult<Trace, TraceReadError>? read = File.Exists(path) ? TraceFile.read(File.ReadAllBytes(path)) : null;
        if (read is not { IsOk: true })
        {
            shell.Error.WriteLine($"'{trace}' isn't a trace: give a file `nanyx traces list` lists");
            return 1;
        }

        var replayed = read.Value.ResultValue;
        if (replayed.Header.Start is TraceStart.Request request)
        {
            return ReplayRequest(shell, root, replayed, request, dbgTo, format);
        }

        var test = (TraceStart.Test)replayed.Header.Start;

        // A package's test runs in its package, and a script's in the script its module is.
        var tested = ManifestModule.tryFind(root) is { IsOk: true } found && found.ResultValue is not null
            ? root
            : Path.Combine(root, replayed.Header.Function.Module + ".nyx");
        return TestIn(shell, [tested], test: test.name, format: format, replaying: replayed, dbgTo: dbgTo);
    }

    /// <summary>
    /// Replays the trace <paramref name="replayed"/> of the request <paramref name="request"/> in the project at
    /// <paramref name="root"/>: builds its program as <c>nanyx run</c> does, showing each value the project's own code
    /// binds or gives, and answers the request with one instance, each call answered from the trace (see
    /// <c>WasmServer.replay</c>). It is reported as <c>nanyx test</c> reports a test, named by the request, its response and
    /// values as its output, so that an editor reads it as it reads a test's replay.
    /// </summary>
    private static int ReplayRequest(Shell shell, string root, Trace replayed, TraceStart.Request request, string? dbgTo, string? format)
    {
        // A package's program, or a script's, named by its module.
        string? packageRoot = null;
        CompileResult? built;
        if (ManifestModule.tryFind(root) is { IsOk: true } found && found.ResultValue is not null)
        {
            if (PackageModule.findIn(shell.Packages, root) is not { IsOk: true } package)
            {
                shell.Error.WriteLine($"error: the package at {shell.DisplayPath(root)} can't be read");
                return 1;
            }

            packageRoot = package.ResultValue.Manifest.Root;
            var build = PackageModule.buildReporting(CompileListenerModule.none, package.ResultValue);
            PrintDiagnostics(shell, WorthStoppingFor(build.Diagnostics), shell.Error);
            built = PackageModule.entryResult(build)?.Value;
        }
        else
        {
            built = CompileScript(shell, Path.Combine(root, replayed.Header.Function.Module + ".nyx"), false);
        }

        var program = packageRoot ?? Path.Combine(root, replayed.Header.Function.Module + ".nyx");
        var options = new Backend.WasmOptions(false, true, false, SourceRoot(packageRoot), true, false, crashToRuntime: true, dbgToEmbedder: true, exportStart: true, component: null, componentExports: FSharpList<Tuple<string, ComponentFunction>>.Empty, yieldAtEveryWait: false, frameDrops: false, frameCopies: false, showValuesIn: ListModule.OfSeq(built is null ? [] : OwnFiles(built, program)), coverageIn: FSharpList<string>.Empty);
        if (built is null || !TryEmitWat(shell, built, shell.Error, out var wat, options, ErrorsDeferred(built)) || !TryAssemble(shell.Error, wat, out var wasm))
        {
            shell.Error.WriteLine("error: the program can't be built, so the request can't be replayed");
            return 1;
        }

        using var channel = dbgTo is null ? null : DbgChannel.Open(shell.FullPath(dbgTo), built, packageRoot, shell.Error);
        if (dbgTo is not null && channel is null)
        {
            return 1;
        }

        // The functions it may enter, for an editor to fade those it didn't.
        var functions = ShownFunctionsOf(options.ShowValuesIn, built.Typed.Value).ToList();
        channel?.WriteFunctions(functions);

        var answered = WasmServer.replay(shell.Io, ListModule.OfSeq([replayed.Header.Function.Module]), Program.NewBinary(wasm), Backend.CheckedExports.start, replayed.Entries);
        if (answered.IsError)
        {
            return ReportRunError(answered.ErrorValue, shell.Error);
        }

        var run = RequestRun(replayed.Header.Function, request, answered.ResultValue);
        foreach (var hit in channel is null ? [] : run.Dbg)
        {
            channel!.Write(hit);
        }

        var passed = run.Outcome.IsPassed;
        if (format == JsonFormat)
        {
            WriteJsonStart(shell.Out, replayed.Header.Function.Module, 1, 0, 0);
            WriteJsonFunctions(shell.Out, functions, packageRoot);
            WriteJsonTest(shell.Out, run);
            WriteJsonSummary(shell.Out, true, passed ? 1 : 0, passed ? 0 : 1, null);
        }
        else
        {
            Report(shell.Out, run, channel is null);
        }

        return passed ? 0 : 1;
    }

    /// <summary>The replay <paramref name="answered"/> of <paramref name="request"/>, a request to <paramref name="function"/>, as a test's run: one that gave a response passes, and its output is its values and the response.</summary>
    private static TestRun RequestRun(TracedFunction function, TraceStart.Request request, WasmServer.ReplayedRequest answered)
    {
        var output = new System.Text.StringBuilder();
        // A function's entry has no text to write.
        foreach (var hit in answered.Dbg.Where(hit => !hit.Kind.IsFunctionEntered))
        {
            output.Append(hit).Append('\n');
        }

        if (FSharpOption<Tuple<int, FSharpList<Tuple<string, string>>, byte[]>>.get_IsSome(answered.Response))
        {
            var (status, headers, body) = answered.Response.Value;
            output.Append($"Response {status}\n");
            foreach (var (name, value) in headers)
            {
                output.Append($"{name}: {value}\n");
            }

            output.Append('\n').Append(System.Text.Encoding.UTF8.GetString(body)).Append('\n');
        }

        var outcome = answered.Outcome.IsError
            ? TestOutcome.NewFailed(answered.Outcome.ErrorValue)
            : FSharpOption<Tuple<int, FSharpList<Tuple<string, string>>, byte[]>>.get_IsSome(answered.Response)
                ? TestOutcome.Passed
                : TestOutcome.NewFailed(RunError.NewTrapped("it gave no response", FSharpList<Frame>.Empty));
        var listed = new ListedTest(function.Module, $"{request.method} {request.path}", "", 0, 0, false, FSharpOption<Nanyx.Runtime.ExpectedCrash>.None, FSharpOption<ListedRow>.None);
        return new TestRun(0, listed, outcome, output.ToString(), "", answered.Dbg, FSharpOption<FSharpList<Entry>>.None, FSharpOption<Tuple<string, string>>.None, FSharpOption<TestCoverage>.None);
    }

    /// <summary>The root of the project in <paramref name="shell"/>'s directory: its manifest's directory, or the directory itself.</summary>
    private static string TraceRoot(Shell shell) =>
        ManifestModule.tryFind(shell.Directory) is { IsOk: true } found && found.ResultValue is { } manifest
            ? Path.GetDirectoryName(manifest.Value)!
            : shell.Directory;

    /// <summary>The names a function's traces are listed by: module.def, and module.`def` for a def whose name has a space.</summary>
    private static string[] Names(TracedFunction function) => [$"{function.Module}.{function.Name}", $"{function.Module}.`{function.Name}`"];

    private static int ListTraces(Shell shell, IEnumerable<StoredTrace> traces, bool json)
    {
        if (json)
        {
            // One object a line, each function's newest first, for an editor (see the extension's Traces view).
            foreach (var trace in traces.GroupBy(trace => trace.Header.Function).SelectMany(group => group.Reverse()))
            {
                WriteJsonLine(shell.Out, json =>
                {
                    json.WriteString("module", trace.Header.Function.Module);
                    json.WriteString("name", trace.Header.Function.Name);
                    json.WriteString("function", Names(trace.Header.Function)[trace.Header.Function.Name.Contains(' ') ? 1 : 0]);
                    json.WriteString("path", trace.Path);
                    json.WriteString("madeAt", trace.Header.MadeAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
                    json.WriteBoolean("pinned", trace.Pinned);
                    json.WritePropertyName("start");
                    json.WriteStartObject();
                    switch (trace.Header.Start)
                    {
                        case TraceStart.Test test:
                            json.WriteString("kind", "test");
                            json.WriteString("name", test.name);
                            break;
                        case TraceStart.Request request:
                            json.WriteString("kind", "request");
                            json.WriteString("method", request.method);
                            json.WriteString("path", request.path);
                            break;
                    }

                    json.WriteEndObject();
                });
            }

            return 0;
        }

        foreach (var group in traces.GroupBy(trace => trace.Header.Function))
        {
            shell.Out.WriteLine(Names(group.Key)[group.Key.Name.Contains(' ') ? 1 : 0]);
            foreach (var trace in group.Reverse())
            {
                var start = trace.Header.Start switch
                {
                    TraceStart.Test test => $"test {test.name}",
                    TraceStart.Request request => $"{request.method} {request.path}",
                    _ => "",
                };
                shell.Out.WriteLine($"  {trace.Header.MadeAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}  {start}{(trace.Pinned ? "  (pinned)" : "")}  {shell.DisplayPath(trace.Path)}");
            }
        }

        return 0;
    }
}
