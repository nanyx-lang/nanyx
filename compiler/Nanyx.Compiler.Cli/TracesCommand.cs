using Consolo;
using Microsoft.FSharp.Core;
using Nanyx.Runtime.Recording;
using NyxCompiler;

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
        if (replayed.Header.Start is not TraceStart.Test test)
        {
            shell.Error.WriteLine("Replaying a request's trace isn't supported yet (#3314)");
            return 1;
        }

        // A package's test runs in its package, and a script's in the script its module is.
        var tested = ManifestModule.tryFind(root) is { IsOk: true } found && found.ResultValue is not null
            ? root
            : Path.Combine(root, replayed.Header.Function.Module + ".nyx");
        return TestIn(shell, [tested], test: test.name, format: format, replaying: replayed, dbgTo: dbgTo);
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
