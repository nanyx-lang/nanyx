using System.Net;
using System.Net.Sockets;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using Nanyx.Runtime.Debugging;
using Nanyx.Runtime.Recording;
using Transpiler.Wasm;
using NyxCompiler;

/// <summary>
/// <c>nanyx run --debug</c>: the program, built with debug probes, run under a Debug Adapter Protocol server on the
/// shell's stdin and stdout (see <c>DebugServer</c>).
/// </summary>
/// <summary>
/// How <c>nanyx run --debug</c> is reached: on stdin and stdout, with no <paramref name="Port"/>, or on that port of
/// 127.0.0.1, 0 for one the system chooses, written to <paramref name="PortFile"/> if it is given, the program then having
/// this process's standard streams.
/// </summary>
internal sealed record DebugMode(int? Port, string? PortFile)
{
    /// <summary>Whether the debugger has started listening, having written its port to <see cref="PortFile"/>.</summary>
    public bool Listening { get; set; }
}

/// <summary>
/// Standard error, as a command writes it, kept as well, so that the first error it wrote can be told to an editor that
/// waits for a debugger that never started (see <c>CliCommands.TellingWhyNot</c>).
/// </summary>
internal sealed class KeptErrors(TextWriter inner) : TextWriter
{
    private readonly System.Text.StringBuilder _kept = new();

    public override System.Text.Encoding Encoding => inner.Encoding;

    public override void Write(char value)
    {
        inner.Write(value);
        _kept.Append(value);
    }

    public override void Write(string? value)
    {
        inner.Write(value);
        _kept.Append(value);
    }

    public override void Flush() => inner.Flush();

    /// <summary>
    /// What the first line written that says it is an error says, after <c>error</c>, as a diagnostic's headline does,
    /// <c>NYX0045: ...</c>, without its place.
    /// </summary>
    public string? FirstError =>
        _kept.ToString().ReplaceLineEndings("\n").Split('\n')
            .Select(line => FirstErrorPattern.Match(line))
            .FirstOrDefault(match => match.Success)?.Groups["error"].Value;

    private static readonly System.Text.RegularExpressions.Regex FirstErrorPattern = new(@"(^|: )error:? (?<error>.+)$");
}

internal static partial class CliCommands
{
    /// <summary>
    /// The debug mode <c>--debug</c>, <c>--dap-port</c> and <c>--dap-port-file</c> ask for, none without <c>--debug</c>,
    /// or false, having said why, when they don't go together.
    /// </summary>
    private static bool TryDebugMode(Shell shell, bool debug, string? port, string? portFile, out DebugMode? mode)
    {
        mode = null;
        if (!debug && (port is not null || portFile is not null))
        {
            shell.Error.WriteLine("error: --dap-port and --dap-port-file say where the debugger listens: give --debug too.");
            return false;
        }

        if (portFile is not null && port is null)
        {
            shell.Error.WriteLine("error: --dap-port-file is where the debugger writes the port it listens on: give --dap-port too.");
            return false;
        }

        int? parsed = null;
        if (port is not null)
        {
            if (!int.TryParse(port, out var number) || number < 0 || number > 65535)
            {
                shell.Error.WriteLine($"error: --dap-port is a port, from 0 to 65535, 0 for one the system chooses, not '{port}'");
                return false;
            }

            parsed = number;
        }

        mode = debug ? new DebugMode(parsed, portFile) : null;
        return true;
    }

    /// <summary>
    /// Runs the program <paramref name="result"/> compiled to <paramref name="wasm"/> under the debugger, with
    /// <paramref name="arguments"/>, its name first, and <paramref name="directories"/>, and gives the exit code it ended
    /// with. Its files are named as the table of places names them, from <paramref name="packageRoot"/>, a package's
    /// directory, or by their names alone for a script, and found again on disk by the files its code is in, or else in
    /// <paramref name="debugFrom"/>, the package's directory or the script's. With <paramref name="record"/>, the run is
    /// recorded or replayed, as <see cref="RunRecorded"/> does, built with <paramref name="inlineCalls"/> and
    /// <paramref name="yieldAtEveryWait"/>. With <paramref name="serve"/>, the program is served, each request a thread of
    /// the session (see <see cref="ServeDebugged"/>). With <paramref name="tests"/>, the build is a test build, whose
    /// tests it runs in place of a program (see <see cref="DebugTests"/>). With <paramref name="step"/>, a recorded step of a browser
    /// app runs in place of the program's start (see <see cref="DebugStep"/>).
    /// </summary>
    private static int Debug(Shell shell, CompileResult result, byte[] wasm, string wat, FSharpList<string> arguments, FSharpList<string> directories, string? packageRoot, string debugFrom, DebugMode? mode, TextWriter errors, RecordMode? record, bool inlineCalls, bool yieldAtEveryWait, FSharpFunc<FSharpFunc<Unit, Unit>, FSharpFunc<IProbeListener, FSharpResult<Unit, RunError>>>? tests = null, FSharpFunc<ProgramIo, FSharpFunc<ServingDebugger, FSharpFunc<CancellationToken, FSharpResult<Unit, RunError>>>>? serve = null, FSharpFunc<ProgramIo, FSharpFunc<IProbeListener, FSharpResult<Unit, RunError>>>? step = null)
    {

        // A run recorded or replayed under the debugger, its calls marked with its steps (see `RecordedImports`).
        RecordingMode? recording = null;
        IDisposable? owner = null;
        if (record is not null && TryOpenRecording(shell, result, wasm, wat, packageRoot, inlineCalls, yieldAtEveryWait, record, errors, out recording, out owner) is { } refused)
        {
            return refused;
        }

        using var _ = owner;
        var root = packageRoot is null ? FSharpOption<string>.None : FSharpOption<string>.Some(packageRoot);
        // Each name the table of places gives a file of the program's code, with its full path: a name two share is left out.
        var codeFiles = result.Typed is null ? [] : PackageModulesModule.codeFiles(result.Typed.Value.Module).Where(Path.IsPathRooted).ToList();
        var fullPaths = codeFiles
            .GroupBy(file => PackageModulesModule.shownFile(root, file))
            .Where(named => named.Count() == 1)
            .ToDictionary(named => named.Key, named => Path.GetFullPath(named.Single()));
        string? FileOf(string shown)
        {
            if (fullPaths.TryGetValue(shown, out var full))
            {
                return full;
            }

            var candidate = Path.GetFullPath(Path.Combine(debugFrom, shown));
            return File.Exists(candidate) ? candidate : null;
        }

        string ShownOf(string path) => PackageModulesModule.shownFile(root, Path.GetFullPath(path));

        (string, int) Report(RunError error)
        {
            using var text = new StringWriter();
            var code = ReportRunError(error, text);
            return (text.ToString(), code);
        }

        var target = new DebugTarget(
            wasm,
            arguments,
            directories,
            FuncConvert.FromFunc<string, FSharpOption<string>>(shown => FileOf(shown) is { } file ? FSharpOption<string>.Some(file) : FSharpOption<string>.None),
            FuncConvert.FromFunc<string, string>(ShownOf),
            FuncConvert.FromFunc<RunError, Tuple<string, int>>(error =>
            {
                var (text, exit) = Report(error);
                return Tuple.Create(text, exit);
            }),
            mode?.Port is not null,
            recording is null ? null : FSharpOption<Tuple<RecordingMode, string>>.Some(Tuple.Create(recording, CodeGen.CheckedExports.start)),
            // An expression evaluated where it stopped, in a frame of the script or of the package's own files (see `EvaluateCommand`).
            packageRoot is null
                ? ScriptEvaluator(shell.Packages, result, Path.Combine(debugFrom, Path.GetFileName(arguments.Head)), shown => FileOf(shown))
                : PackageEvaluator(shell.Packages, OwnSourceFiles(shell.Packages, packageRoot, codeFiles), shown => FileOf(shown), CompileListenerModule.none),
            tests is null ? null : FSharpOption<FSharpFunc<FSharpFunc<Unit, Unit>, FSharpFunc<IProbeListener, FSharpResult<Unit, RunError>>>>.Some(tests),
            serve is null ? null : FSharpOption<FSharpFunc<ProgramIo, FSharpFunc<ServingDebugger, FSharpFunc<CancellationToken, FSharpResult<Unit, RunError>>>>>.Some(serve),
            step is null ? null : FSharpOption<FSharpFunc<ProgramIo, FSharpFunc<IProbeListener, FSharpResult<Unit, RunError>>>>.Some(step));
        if (mode?.Port is not { } port)
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            return DebugServer.serve(input, output, target);
        }

        // On 127.0.0.1 alone, so that nothing off the machine can reach it, for the one editor that connects.
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var chosen = ((IPEndPoint)listener.LocalEndpoint).Port;
        if (mode.PortFile is not null)
        {
            WriteWhole(shell.FullPath(mode.PortFile), chosen.ToString());
        }

        mode.Listening = true;

        errors.WriteLine($"The debugger is listening on 127.0.0.1:{chosen}.");
        using var client = listener.AcceptTcpClient();
        listener.Stop();
        using var stream = client.GetStream();
        return DebugServer.serve(stream, stream, target);
    }

    /// <summary>
    /// <c>nanyx test --debug</c>: runs <paramref name="selected"/>, tests of the test build <paramref name="root"/> compiled
    /// with debug probes to <paramref name="wasm"/>, under the debugger, each in an instance of its own, with
    /// <paramref name="seed"/>, in <paramref name="directory"/>, and reports each as it ends, as a run does, in JSON with
    /// <paramref name="json"/>: to standard output, or to standard error where the debugger speaks on standard output. The
    /// program it names is <paramref name="program"/>, the script, or the package's name. Gives 1 when a test failed, or the
    /// exit code the debugger ended with.
    /// </summary>
    private static int DebugTests(Shell shell, CompileResult root, byte[] wasm, List<ListedTest> selected, bool json, string name, int deferredErrors, long seed, string directory, string? packageRoot, string program, DebugMode mode)
    {
        var report = mode.Port is null ? shell.Error : shell.Out;
        if (json)
        {
            WriteJsonStart(report, name, selected.Count, seed, deferredErrors);
        }
        else
        {
            report.WriteLine($"Running {Count(selected.Count, "test")} in {name} under the debugger");
            report.WriteLine();
        }

        var passed = 0;
        var tests = FuncConvert.FromFunc<FSharpFunc<Unit, Unit>, IProbeListener, FSharpResult<Unit, RunError>>((starting, listener) =>
        {
            var runs = WasmTester.runListening(
                wasm,
                directory,
                EnvironmentOf(shell),
                FuncConvert.FromFunc<ListedTest, bool>(selected.Contains),
                seed,
                listener,
                starting,
                FuncConvert.FromAction<TestRun>(run =>
                {
                    if (run.Outcome.IsPassed)
                    {
                        passed++;
                    }

                    if (json)
                    {
                        WriteJsonTest(report, run);
                    }
                    else
                    {
                        Report(report, run, false);
                    }
                }));
            return runs.IsError ? FSharpResult<Unit, RunError>.NewError(runs.ErrorValue) : FSharpResult<Unit, RunError>.NewOk(null!);
        });
        var exit = Debug(shell, root, wasm, "", ListModule.OfSeq([program]), ListModule.OfSeq([directory]), packageRoot, packageRoot ?? directory, mode, shell.Error, null, true, false, tests);
        var failed = selected.Count - passed;
        if (json)
        {
            WriteJsonSummary(report, true, passed, failed, seed);
        }
        else
        {
            report.WriteLine();
            report.WriteLine(failed == 0 ? $"{passed} passed" : $"{passed} passed, {failed} failed");
        }

        return exit != 0 ? exit : failed == 0 ? 0 : 1;
    }

    /// <summary>The source files of the package at <paramref name="packageRoot"/>, full paths, found from those of <paramref name="codeFiles"/>, the program's, that are in it.</summary>
    private static IEnumerable<string> OwnSourceFiles(PackageStore store, string packageRoot, IEnumerable<string> codeFiles)
    {
        var root = Path.GetFullPath(packageRoot) + Path.DirectorySeparatorChar;
        var own = codeFiles.Select(Path.GetFullPath).FirstOrDefault(file => file.StartsWith(root, StringComparison.Ordinal));
        return own is not null && PackageModule.sourceFilesOf(store, own) is { } files ? files.Value : [];
    }

    /// <summary>
    /// Says why the debugger won't start, <paramref name="message"/>, as an error, and, where <paramref name="mode"/>
    /// names a port file, writes it there too, after <c>error: </c>, in place of a port: an editor waiting for the port
    /// then shows why, rather than only that the process ended.
    /// </summary>
    private static int Refuse(Shell shell, DebugMode? mode, TextWriter errors, string message)
    {
        errors.WriteLine($"error: {message}");
        if (mode?.PortFile is not null)
        {
            WriteWhole(shell.FullPath(mode.PortFile), $"error: {message}");
        }

        return UsageError;
    }

    /// <summary>
    /// Runs <paramref name="command"/> in <paramref name="shell"/>, and, where <paramref name="mode"/> names a port file and
    /// the command fails before the debugger listens, as when the program doesn't build, writes the first error it wrote
    /// there, as <see cref="Refuse"/> does: an editor waiting for the port then shows why the debugger didn't start, rather
    /// than only that the process ended.
    /// </summary>
    private static int TellingWhyNot(Shell shell, DebugMode? mode, Func<Shell, int> command)
    {
        if (mode?.PortFile is not { } portFile)
        {
            return command(shell);
        }

        var errors = new KeptErrors(shell.Error);
        var exit = command(shell with { Error = errors });
        var full = shell.FullPath(portFile);
        if (exit != 0 && !mode.Listening && !File.Exists(full))
        {
            WriteWhole(full, $"error: {errors.FirstError ?? $"nanyx ended with exit code {exit} before the debugger started"}");
        }

        return exit;
    }

    /// <summary>Writes <paramref name="text"/> to <paramref name="file"/> whole or not at all, for an editor that reads it as soon as it is there.</summary>
    private static void WriteWhole(string file, string text)
    {
        File.WriteAllText(file + ".part", text);
        File.Move(file + ".part", file, true);
    }
}
