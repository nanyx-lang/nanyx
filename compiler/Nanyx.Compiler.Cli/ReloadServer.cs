using Microsoft.FSharp.Collections;
using Nanyx.Runtime;
using Nanyx.Runtime.Recording;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// What <c>nanyx run --watch</c> shares with the runs it makes of a served program (see <see cref="CliCommands.RunWatching"/>):
/// the build the server is serving, while it serves, which a later run's build is swapped in for in place of a restart,
/// and what to do once one has been (build the server's client again).
/// </summary>
internal sealed class ServedReloads
{
    /// <summary>The build the server serves, while it serves (see <c>WasmServer.serve</c>).</summary>
    public ServedProgram? Serving { get; set; }

    /// <summary>What to do once a build has been swapped in: build the server's client again, if it has one.</summary>
    public Action? Reloaded { get; set; }
}

/// <summary>
/// Hot reloading a served program (#3783): under <c>nanyx run --watch</c>, a change builds the program again and swaps the
/// new build in under the listener, which never stops (see <c>ServedProgram.Swap</c>), and the project's pinned traces are
/// replayed through it, each that now diverges said.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// Swaps <paramref name="wasm"/>, a new build of the program <paramref name="served"/> serves, in for the build it
    /// serves, which goes on answering the requests it started; then builds the server's client again, and replays the
    /// requests of the traces pinned in the project at <paramref name="root"/> through the new build, built with its start
    /// exported (<paramref name="traced"/>, which gives none when it can't be built), saying each that now diverges, and
    /// where, to <paramref name="errors"/>. <paramref name="program"/> is the program's name, its first argument. A build
    /// that doesn't compile is never loaded: the last that did goes on serving.
    /// </summary>
    private static int ReloadServer(ServedReloads reloads, ServedProgram served, byte[] wasm, Func<byte[]?> traced, string root, string program, TextWriter errors)
    {
        var swapped = served.Swap(Program.NewBinary(wasm));
        if (swapped.IsError)
        {
            ReportRunError(swapped.ErrorValue, errors);
            return 1;
        }

        reloads.Reloaded?.Invoke();
        // The traces of the requests being answered come and go while they are listed: one that goes is left out.
        List<StoredTrace> pinned;
        lock (TracesSaved)
        {
            pinned = TraceStore.list(root, Microsoft.FSharp.Core.FSharpOption<TracedFunction>.None)
                .Where(trace => trace.Pinned && trace.Header.Start.IsRequest)
                .ToList();
        }

        if (pinned.Count == 0 || traced() is not { } replayable)
        {
            return 0;
        }

        // A replay reads nothing and writes nowhere: only how it ended is said.
        var input = Path.GetTempFileName();
        try
        {
            var quiet = ProgramIo.NewRedirected(input, Stream.Null, Stream.Null, FSharpList<Tuple<string, string>>.Empty);
            foreach (var trace in pinned)
            {
                if (!File.Exists(trace.Path) || TraceFile.read(File.ReadAllBytes(trace.Path)) is not { IsOk: true } read)
                {
                    continue;
                }

                var request = (TraceStart.Request)trace.Header.Start;
                var replayed = WasmServer.replay(quiet, ListModule.OfSeq([program]), Program.NewBinary(replayable), CodeGen.CheckedExports.start, read.ResultValue.Entries);
                if (replayed is { IsOk: true } && replayed.ResultValue.Outcome is { IsError: true } outcome && outcome.ErrorValue is RunError.ReplayDiverged diverged)
                {
                    errors.WriteLine($"The pinned trace of {request.method} {request.path} now diverges: {diverged.message}{WasmRunner.stackText(diverged.stack)}");
                }
            }
        }
        finally
        {
            File.Delete(input);
        }

        return 0;
    }
}
