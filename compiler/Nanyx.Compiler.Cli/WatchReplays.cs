using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using Nanyx.Runtime.Recording;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// What <c>nanyx run --watch</c> keeps between the runs it makes of a program that runs once (#3786): the recording of
/// the last run, which the next run, of the changed program, is answered from, so that it reads what the last one read.
/// </summary>
internal sealed class WatchedReplays
{
    /// <summary>The recording of the last run, if there was one that could be recorded.</summary>
    public byte[]? Last { get; set; }
}

/// <summary>
/// Hot reloading a console program (#3786): under <c>nanyx run --watch</c>, a change starts the new build from its start
/// with its inputs, standard input, files, HTTP and the clock, answered from a recording of the last run, going on live
/// where the new code makes a call the recording doesn't have, or the recording ends (see
/// <c>WasmRunner.runWatched</c>). Each run is recorded in turn, for the next.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// Runs <paramref name="wasm"/>, built with its start exported, with its command-line arguments
    /// <paramref name="arguments"/> and its directories <paramref name="directories"/>, each <c>dbg</c> given to
    /// <paramref name="dbg"/>: answered from <paramref name="replays"/>' last recording, if it has one, and recorded to it
    /// for the next run. What the replay cost, how many recorded calls it answered and where it went live, is said to
    /// <paramref name="errors"/>. What the program writes is made and not checked, as the code may have changed what it
    /// writes. Gives the exit code it ended with.
    /// </summary>
    private static int RunReplayingLast(Shell shell, WatchedReplays replays, byte[] wasm, FSharpList<string> arguments, FSharpList<string> directories, FSharpFunc<DbgHit, bool> dbg, TextWriter errors)
    {
        var replayed = replays.Last is { } last && RecordingFile.read(last) is { IsOk: true } read
            ? FSharpOption<FSharpList<Entry>>.Some(read.ResultValue.Item2)
            : FSharpOption<FSharpList<Entry>>.None;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        RecordingFile.writeHeader(writer, new Header(RecordingFile.formatVersion, Toolchain.version, []));
        var answered = 0;
        LiveFrom? went = null;
        var outcome = WasmRunner.runWatched(
            shell.Stop,
            shell.Io,
            arguments,
            directories,
            wasm,
            CodeGen.CheckedExports.start,
            dbg,
            replayed,
            writer,
            FuncConvert.FromAction<int>(count => answered = count),
            FuncConvert.FromAction<LiveFrom>(live => went = live));
        writer.Flush();
        replays.Last = stream.ToArray();
        if (FSharpOption<FSharpList<Entry>>.get_IsSome(replayed))
        {
            errors.WriteLine(went is null
                ? $"[watch] Replayed {answered} recorded calls of the last run"
                : $"[watch] Replayed {went.Answered} recorded calls of the last run, then went live at '{went.Call}': {went.Reason}{WasmRunner.stackText(went.Stack)}");
        }

        return outcome.IsOk ? 0 : ReportRunError(outcome.ErrorValue, errors);
    }
}
