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
    /// <param name="arguments">`list`, with a function's name, as module.def, for its traces alone; or `pin` or `unpin` and a trace's file.</param>
    [Consolo("traces")]
    public static int Traces(params string[] arguments) => TracesIn(Shell.Process, arguments);

    /// <summary>What <c>nanyx traces</c> does, run in <paramref name="shell"/>.</summary>
    internal static int TracesIn(Shell shell, string[] arguments)
    {
        var root = TraceRoot(shell);
        switch (arguments)
        {
            case ["list"]:
                return ListTraces(shell, TraceStore.list(root, FSharpOption<TracedFunction>.None));
            case ["list", var function]:
                var traces = TraceStore.list(root, FSharpOption<TracedFunction>.None).Where(trace => Names(trace.Header.Function).Contains(function)).ToList();
                if (traces.Count == 0)
                {
                    shell.Error.WriteLine($"There are no traces of '{function}': name a function as module.def, as `nanyx traces list` writes it");
                    return 1;
                }

                return ListTraces(shell, traces);
            case [var action and ("pin" or "unpin"), var trace]:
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
            default:
                shell.Error.WriteLine("error: `nanyx traces` takes `list`, with a function's name for its traces alone, or `pin` or `unpin` and a trace's file");
                return UsageError;
        }
    }

    /// <summary>The root of the project in <paramref name="shell"/>'s directory: its manifest's directory, or the directory itself.</summary>
    private static string TraceRoot(Shell shell) =>
        ManifestModule.tryFind(shell.Directory) is { IsOk: true } found && found.ResultValue is { } manifest
            ? Path.GetDirectoryName(manifest.Value)!
            : shell.Directory;

    /// <summary>The names a function's traces are listed by: module.def, and module.`def` for a def whose name has a space.</summary>
    private static string[] Names(TracedFunction function) => [$"{function.Module}.{function.Name}", $"{function.Module}.`{function.Name}`"];

    private static int ListTraces(Shell shell, IEnumerable<StoredTrace> traces)
    {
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
