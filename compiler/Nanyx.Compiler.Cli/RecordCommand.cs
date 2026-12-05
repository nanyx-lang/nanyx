using System.Security.Cryptography;
using System.Text;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using Nanyx.Runtime.Recording;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// How <c>nanyx run</c> records its run, to the file <paramref name="Record"/>, or replays the recording
/// <paramref name="Replay"/> (see <c>RecordedImports</c>), going on live where the program diverges from it when
/// <paramref name="Live"/> is set.
/// </summary>
internal sealed record RecordMode(string? Record, string? Replay, bool Live = false);

/// <summary>
/// <c>nanyx run --record</c> and <c>--replay</c>: the run's calls of WASI written to a file as it runs, and a run
/// answered from such a file instead, which reads what the recorded run read, whatever is there now.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// The usage error, having said why, when the run's modes don't go together: the debugger, <paramref name="debug"/>,
    /// and a recording or a replay, <paramref name="record"/>, each run alone, without the flags that change what a run
    /// does, which <paramref name="others"/> says are given (<c>--profile</c>, a memory check or <c>--dbg-to</c>), and a
    /// recording is written or read, not both. Otherwise none, with <paramref name="record"/>'s files made full paths.
    /// </summary>
    private static int? RunModesRefused(Shell shell, DebugMode? debug, ref RecordMode? record, bool others)
    {
        if (debug is not null && others)
        {
            shell.Error.WriteLine("error: --debug runs the program under the debugger, which can't be given with --profile, --check-memory, --memory or --dbg-to: give one or the other.");
            return UsageError;
        }

        if (record is null)
        {
            return null;
        }

        var why = record.Record is not null && record.Replay is not null
            ? "--record writes a recording and --replay reads one: give one or the other"
            : record.Live && record.Replay is null
                ? "--live says how a replay goes on where it diverges: give it with --replay"
                : record.Live && debug is not null
                    ? "--live can't be given with --debug yet: the debugger stops a replay where it diverges"
                    : others
                        ? "--record and --replay can't be given with --profile, --check-memory, --memory or --dbg-to, which change what the run does"
                        : null;
        if (why is not null)
        {
            PrintDiagnostics(shell, ListModule.Singleton(Diagnostics.general(DiagnosticCodes.RunNotRecordable, why)), shell.Error);
            return UsageError;
        }

        record = new RecordMode(record.Record is null ? null : shell.FullPath(record.Record), record.Replay is null ? null : shell.FullPath(record.Replay), record.Live);
        return null;
    }

    /// <summary>
    /// What a recording of <paramref name="result"/> is of: a hash of the compiler's version, the build options that
    /// change what the program does (inlining, and making every wait stop), and the text of each file of the program's own code, named as its table of places
    /// names it, from <paramref name="packageRoot"/>. Debug probes are left out, so that a build with them replays a
    /// recording made without. The standard library's files come with the compiler, so its version stands for them.
    /// </summary>
    private static byte[] ProgramHash(CompileResult result, string? packageRoot, bool inlineCalls, bool yieldAtEveryWait)
    {
        var root = packageRoot is null ? FSharpOption<string>.None : FSharpOption<string>.Some(packageRoot);
        var text = new StringBuilder();
        text.Append(Toolchain.version).Append('\0').Append(inlineCalls ? "inline" : "no-inline").Append('\0').Append(yieldAtEveryWait ? "yield" : "").Append('\0');
        var files = result.Typed is null ? [] : PackageModulesModule.codeFiles(result.Typed.Value.Module).Where(Path.IsPathRooted);
        foreach (var file in files.Select(file => (Shown: PackageModulesModule.shownFile(root, file), Full: file)).OrderBy(file => file.Shown, StringComparer.Ordinal))
        {
            text.Append(file.Shown).Append('\0').Append(File.Exists(file.Full) ? SharedFiles.readText(file.Full) : "").Append('\0');
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <summary>
    /// The recording <paramref name="mode"/> asks for, of the program <paramref name="result"/>, compiled to
    /// <paramref name="wasm"/>: the file to write it to, created and with its header written, which
    /// <paramref name="owner"/> closes, or the recording read and checked to be of this program on this compiler. Or the
    /// exit code, having said why there is none.
    /// </summary>
    private static int? TryOpenRecording(Shell shell, CompileResult result, byte[] wasm, string wat, string? packageRoot, bool inlineCalls, bool yieldAtEveryWait, RecordMode mode, TextWriter errors, out RecordingMode? opened, out IDisposable? owner)
    {
        opened = null;
        owner = null;
        int Refuse(DiagnosticCode code, string message, int exitCode)
        {
            PrintDiagnostics(shell, ListModule.Singleton(Diagnostics.general(code, message)), errors);
            return exitCode;
        }

        if (WasmServer.serves(wat))
        {
            return Refuse(DiagnosticCodes.RunNotRecordable, "the program is served, and a recording holds a program that runs once: recording a served program isn't supported yet", UsageError);
        }

        var unrecordable = WasmRunner.unrecordable(wasm);
        if (unrecordable.IsOk && !unrecordable.ResultValue.IsEmpty)
        {
            var calls = string.Join(", ", unrecordable.ResultValue.Select(call => $"'{call}'"));
            return Refuse(DiagnosticCodes.RunNotRecordable, $"the program calls {calls}, which a recording can't hold yet", UsageError);
        }

        var header = new Header(RecordingFile.formatVersion, Toolchain.version, ProgramHash(result, packageRoot, inlineCalls, yieldAtEveryWait));
        if (mode.Record is { } recordTo)
        {
            errors.WriteLine(
                $"Recording the run to {shell.DisplayPath(recordTo)}. A recording holds everything the program reads, in full: its arguments and environment variables, the files it reads, the responses to its HTTP requests, the time and the random numbers. Check what is in it before you share it.");
            var writer = new BinaryWriter(File.Create(recordTo));
            RecordingFile.writeHeader(writer, header);
            writer.Flush();
            opened = RecordingMode.NewRecording(writer);
            owner = writer;
            return null;
        }

        var replayFrom = mode.Replay!;
        if (!File.Exists(replayFrom))
        {
            return Refuse(DiagnosticCodes.UnreadableRecording, $"there is no recording at {shell.DisplayPath(replayFrom)}", 1);
        }

        var read = RecordingFile.read(File.ReadAllBytes(replayFrom));
        if (read.IsError)
        {
            var why = read.ErrorValue switch
            {
                ReadError.UnsupportedFormat unsupported => $"it is in format {unsupported.version}, and this compiler reads format {RecordingFile.formatVersion}",
                var error when error.IsTruncated => "it ends in the middle of its header",
                _ => "it isn't a recording of a run"
            };
            return Refuse(DiagnosticCodes.UnreadableRecording, $"{shell.DisplayPath(replayFrom)} can't be replayed: {why}", 1);
        }

        var (recorded, entries) = read.ResultValue;
        if (recorded.CompilerVersion != header.CompilerVersion)
        {
            return Refuse(
                DiagnosticCodes.RecordingOfAnotherProgram,
                $"the recording was made by nanyx {recorded.CompilerVersion}, and this is nanyx {header.CompilerVersion}: a recording replays only on the compiler that made it",
                1);
        }

        // A replay that goes on live where it diverges may be of the program as it is now, changed since the recording.
        if (!mode.Live && !recorded.ProgramHash.AsSpan().SequenceEqual(header.ProgramHash))
        {
            return Refuse(
                DiagnosticCodes.RecordingOfAnotherProgram,
                "the recording is of another program: the program's code or its build options have changed since it was made",
                1);
        }

        opened = RecordingMode.NewReplaying(entries);
        return null;
    }

    /// <summary>
    /// Runs the program <paramref name="result"/>, compiled to <paramref name="wasm"/> with its start exported, recording
    /// its run to <paramref name="mode"/>'s file or replaying its recording, and gives the exit code it ended with.
    /// </summary>
    private static int RunRecorded(Shell shell, CompileResult result, byte[] wasm, string wat, FSharpList<string> arguments, FSharpList<string> directories, string? packageRoot, bool inlineCalls, bool yieldAtEveryWait, RecordMode mode, TextWriter errors)
    {
        if (TryOpenRecording(shell, result, wasm, wat, packageRoot, inlineCalls, yieldAtEveryWait, mode, errors, out var opened, out var owner) is { } refused)
        {
            return refused;
        }

        FSharpResult<Unit, RunError> outcome;
        using (owner)
        {
            outcome = mode.Live && opened is RecordingMode.Replaying replaying
                ? WasmRunner.runReplayingLive(shell.Io, arguments, directories, wasm, CodeGen.CheckedExports.start, replaying.entries, FuncConvert.FromAction<LiveFrom>(went =>
                    errors.WriteLine($"The replay went live at its call {went.Answered + 1}, '{went.Call}', having answered {went.Answered} recorded calls: {went.Reason}{WasmRunner.stackText(went.Stack)}")))
                : WasmRunner.runRecorded(shell.Io, arguments, directories, wasm, CodeGen.CheckedExports.start, opened!);
        }

        return outcome.IsOk ? 0 : ReportRunError(outcome.ErrorValue, errors);
    }
}
