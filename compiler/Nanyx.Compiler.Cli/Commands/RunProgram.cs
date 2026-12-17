using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using Nanyx.Runtime.Recording;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// Running a compiled program for <c>nanyx run</c>: lowering it, running or serving it, and saying what stopped it.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// Runs a compiled program with the shell's standard streams and the command-line arguments
    /// <paramref name="arguments"/>, its name first, reporting what stops it to the shell's stderr, and gives the exit
    /// code. The program may read and write the shell's directory and each of <paramref name="allowedDirectories"/>, full
    /// paths. A program whose host answers HTTP requests is served on <paramref name="port"/> instead (see
    /// <see cref="Serve"/>). A package's program names its files from <paramref name="packageRoot"/> where it says
    /// where it is, as <c>dbg</c> does. With <paramref name="profile"/>, Wasmtime's guest profiler samples the run and the
    /// profile is written to that file, in the Firefox profiler's format. With <paramref name="dbgTo"/>, each <c>dbg</c> the
    /// program reaches is written to that file (see <see cref="DbgChannel"/>), and not to its stderr. With
    /// <paramref name="showValuesOf"/>, a script's full path or a package's directory, so is each value the code of its
    /// files binds or gives (see <c>ShownValues</c>). With <paramref name="debugFrom"/>, a package's directory or a script's,
    /// it runs under the debugger instead (see <see cref="Debug"/>).
    /// </summary>
    private static int RunProgram(Shell shell, CompileResult result, bool errorsDeferred = false, MemoryCheck memoryCheck = MemoryCheck.Off, bool timings = false, string[]? arguments = null, bool inlineCalls = true, string[]? allowedDirectories = null, int port = 3000, string? packageRoot = null, string? profile = null, bool yieldAtEveryWait = false, string? dbgTo = null, string? showValuesOf = null, string? debugFrom = null, DebugMode? debugMode = null, RecordMode? record = null, bool noTraces = false)
    {
        var programArguments = ListModule.OfSeq(arguments ?? ["nanyx"]);
        var directories = ListModule.OfSeq<string>([shell.Directory, .. allowedDirectories ?? []]);
        var errors = shell.Error;
        // Without debug probes: nothing listens to them on a run, and they made most of a program's code. The debugger
        // will compile with them when it attaches. A dbg still gives what it prints to the runtime, which the console
        // runner leaves to the program and a server writes to its log.
        Backend.WasmOptions OptionsExporting(bool exportStart) => new Backend.WasmOptions(memoryCheck != MemoryCheck.Off, inlineCalls, false, SourceRoot(packageRoot), true, debugFrom is not null, crashToRuntime: true, dbgToEmbedder: true, exportStart: exportStart, component: null, componentExports: FSharpList<Tuple<string, ComponentFunction>>.Empty, yieldAtEveryWait: yieldAtEveryWait, frameDrops: false, showValuesIn: ListModule.OfSeq(OwnFiles(result, showValuesOf)), coverageIn: FSharpList<string>.Empty);
        // Under `nanyx run --watch`, a run that can be recorded is, and the next replays it (see `RunReplayingLast`).
        var replays = memoryCheck == MemoryCheck.Off && profile is null && debugFrom is null && record is null ? shell.Replays : null;
        var options = OptionsExporting(record is not null || replays is not null);
        if (!TryEmitWat(shell, result, errors, out var wat, options, errorsDeferred, timings))
        {
            return 1;
        }

        // The program runs as the compiler assembled it, so that the frames of a trap are where its table of places
        // says (see `SpanTable`).
        if (!TryAssemble(errors, wat, out var wasm))
        {
            return 1;
        }

        // A program that runs once, with nothing watching it, is one the compile server gives its client to run, and
        // one the next run can run again without building it, if its build said nothing (see `KeptRun`).
        var watched = debugFrom is not null || record is not null || profile is not null || dbgTo is not null || memoryCheck != MemoryCheck.Off || WasmServer.serves(wat);
        if (!watched && !errorsDeferred && result.Diagnostics.IsEmpty && replays is null)
        {
            shell.Kept?.Keep(programArguments.Head, wasm);
        }

        // In the compile server, such a program is the client's to run. Any other is left to the client, with the whole
        // command.
        if (shell.HandOff is { } handOff)
        {
            if (watched)
            {
                handOff.Decline();
                return 0;
            }

            (errors as RunBox.Writer)?.Box.Close("output");
            handOff.Give([.. programArguments], [.. directories], wasm);
            return 0;
        }

        if (debugFrom is not null)
        {
            // A served program is served under the debugger, keeping what its requests keep where a run keeps it.
            var serve = WasmServer.serves(wat)
                ? ServeDebugged(programArguments, wasm, KeyValueImport.Store.In(packageRoot ?? Path.GetDirectoryName(shell.FullPath(programArguments.Head))!), port, errors)
                : null;
            return Debug(shell, result, wasm, wat, programArguments, directories, packageRoot, debugFrom, debugMode, errors, record, inlineCalls, yieldAtEveryWait, serve: serve);
        }

        if (record is not null)
        {
            (errors as RunBox.Writer)?.Box.Close("output");
            return RunRecorded(shell, result, wasm, wat, programArguments, directories, packageRoot, inlineCalls, yieldAtEveryWait, record, errors);
        }

        // The program's output follows the run's box, unmarked, and so does what the run reports after it.
        (errors as RunBox.Writer)?.Box.Close("output");
        // A served program writes each dbg to the server's log, with its request (#2058), so --dbg-to is for one that runs once.
        using var channel = dbgTo is null || WasmServer.serves(wat) ? null : DbgChannel.Open(shell.FullPath(dbgTo), result, packageRoot, errors);
        if (dbgTo is not null && channel is null && !WasmServer.serves(wat))
        {
            return UsageError;
        }

        // The functions it may enter, for an editor to fade those it didn't.
        if (result.Typed is not null)
        {
            channel?.WriteFunctions(ShownFunctionsOf(options.ShowValuesIn, result.Typed.Value));
        }

        var dbg = channel is null
            ? FuncConvert.FromFunc<DbgHit, bool>(Probing.leftToProgram)
            : FuncConvert.FromFunc<DbgHit, bool>(channel.Write);
        if (WasmServer.serves(wat))
        {
            if (profile is not null)
            {
                errors.WriteLine("error: --profile profiles a program that runs once, and this one is served: profiling a served program isn't supported yet.");
                return UsageError;
            }

            // A package's traces and store are kept under its root, and a script's beside it.
            var root = packageRoot ?? Path.GetDirectoryName(shell.FullPath(programArguments.Head))!;
            var keepsTraces = !noTraces && !EnvironmentOf(shell).Any(variable => variable.Item1 == "CI" && variable.Item2 == "true");
            // Built with its start exported for a watched run's recording, which a served program has none of: it is
            // built again as it is served, unless it is built so for its traces anyway.
            if (replays is not null && !keepsTraces
                && !(TryEmitWat(shell, result, errors, out wat, OptionsExporting(false), errorsDeferred, false) && TryAssemble(errors, wat, out wasm)))
            {
                return 1;
            }

            // The build with its start exported, which a request's trace is kept and replayed through.
            byte[]? Traced() =>
                TryEmitWat(shell, result, errors, out var traced, OptionsExporting(true), errorsDeferred, false) && TryAssemble(errors, traced, out var tracedWasm) ? tracedWasm : null;

            // Under `nanyx run --watch`, a server already serving swaps this build in, under its listener (see `ReloadServer`).
            if (shell.Reloads is { Serving: { } served } reloads)
            {
                var swapped = keepsTraces ? Traced() : wasm;
                return swapped is null ? 1 : ReloadServer(reloads, served, swapped, () => keepsTraces ? swapped : Traced(), root, programArguments.Head, errors);
            }

            // Each request is kept as a trace, unless that is turned off or the run is CI's: the program is built again,
            // with its start exported, which the trace's wrappers are connected before (see `WasmServer.answer`).
            RequestTracing? tracing = null;
            if (keepsTraces)
            {
                if (Traced() is not { } traced)
                {
                    return 1;
                }

                wasm = traced;

                tracing = RequestTracingOf(result, root, programArguments.Head);
                errors.WriteLine($"Keeping a trace of each request in {shell.DisplayPath(TraceStore.directoryIn(root))}, the newest {TraceStore.keep}: the requests are kept in full, which may be secret. --no-traces keeps none.");
            }

            return Serve(shell, programArguments, wasm, KeyValueImport.Store.In(root), port, errors, tracing, packageRoot);
        }

        if (profile is not null)
        {
            var profiled = WasmRunner.runProfiled(shell.Io, programArguments, directories, wasm, FuncConvert.FromAction<FSharpResult<byte[], string>>(written => WriteProfile(shell, profile, written, errors)), dbg);
            return profiled.IsOk ? 0 : ReportRunError(profiled.ErrorValue, errors);
        }

        // A program a recording can hold replays the last run's (see `RunReplayingLast`); any other runs afresh.
        if (replays is not null)
        {
            if (WasmRunner.unrecordable(wasm) is { IsOk: true } unrecordable && unrecordable.ResultValue.IsEmpty)
            {
                return RunReplayingLast(shell, replays, wasm, programArguments, directories, dbg, errors);
            }

            // Run as it is when it isn't watched: built again, with its start run as it is instantiated.
            if (!(TryEmitWat(shell, result, errors, out wat, OptionsExporting(false), errorsDeferred, false) && TryAssemble(errors, wat, out wasm)))
            {
                return 1;
            }
        }

        if (memoryCheck == MemoryCheck.Off)
        {
            // A run that can be stopped, as `nanyx run --watch` stops one when a file changes, is stopped by the shell's Stop.
            var outcome = shell.Stop.CanBeCanceled
                ? WasmRunner.runBinaryUntil(shell.Stop, shell.Io, programArguments, directories, wasm, dbg)
                : WasmRunner.runBinaryWithDbg(shell.Io, programArguments, directories, wasm, dbg);
            return outcome.IsOk ? 0 : ReportRunError(outcome.ErrorValue, errors);
        }

        var (counted, counters) = WasmRunner.runCountingBinary(shell.Io, programArguments, directories, Backend.CheckedExports.start, MemoryReport.Counters, dbg, wasm);
        var exitCode = counted.IsError ? ReportRunError(counted.ErrorValue, errors) : CheckNothingLeft(counted.ResultValue, errors);
        // The report follows what stopped the program, or the leak the check found.
        if (memoryCheck == MemoryCheck.Report && counters is not null)
        {
            MemoryReport.Write(errors, counters.Value);
        }

        return exitCode;
    }

    /// <summary>
    /// The files the code of <paramref name="result"/> is in, as its spans name them, that are <paramref name="program"/>'s
    /// own: the script at that full path, or those in the package directory it names, but for the root a test build is
    /// compiled as, which is no file of the package's. None without one.
    /// </summary>
    private static IEnumerable<string> OwnFiles(CompileResult result, string? program)
    {
        if (program is null || result.Typed is null)
        {
            return [];
        }

        // The library's files are named by a path of their own, `nanyx/prelude.nyx`, and a package's by its full path.
        var full = Path.GetFullPath(program);
        var directory = Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar;
        return PackageModulesModule.codeFiles(result.Typed.Value.Module)
            .Where(file => Path.IsPathRooted(file) && (file == full || file.StartsWith(directory, StringComparison.Ordinal)))
            .Where(file => Path.GetFileName(file) != PackageModule.testRootFile);
    }

    /// <summary>The root a program names its files from (see <c>WasmOptions.SourceRoot</c>): none for a script.</summary>
    private static FSharpOption<string> SourceRoot(string? packageRoot) =>
        packageRoot is null ? FSharpOption<string>.None : FSharpOption<string>.Some(packageRoot);

    /// <summary>
    /// Writes the profile <paramref name="written"/> of a run to <paramref name="path"/>, making its directory if need be,
    /// and says where to <paramref name="errors"/>, or why there is none.
    /// </summary>
    private static void WriteProfile(Shell shell, string path, FSharpResult<byte[], string> written, TextWriter errors)
    {
        if (written.IsError)
        {
            errors.WriteLine($"error: the run's profile couldn't be written: {written.ErrorValue}");
            return;
        }

        var fullPath = shell.FullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, written.ResultValue);
        errors.WriteLine($"Profile written: {shell.DisplayPath(fullPath)} (open it at https://profiler.firefox.com)");
    }

    /// <summary>
    /// The exit code of a program run with memory checks that returned, given its <see cref="MemoryReport.Counters"/>:
    /// 1 when it left blocks on the heap, which it says to <paramref name="errors"/>.
    /// </summary>
    private static int CheckNothingLeft(int[] counters, TextWriter errors)
    {
        int Counter(string name) => counters[Array.IndexOf(MemoryReport.Counters, name)];
        var live = Counter(Backend.CheckedExports.liveBlocks);
        if (live == 0)
        {
            return 0;
        }

        errors.WriteLine(
            $"Memory check failed: {live} of the {Counter(Backend.CheckedExports.allocations)} blocks the program allocated were never freed");
        return 1;
    }

    /// <summary>
    /// Serves the program <paramref name="wasm"/>, whose host answers HTTP requests, on <paramref name="port"/> until the
    /// shell's <see cref="Shell.Stop"/> is cancelled or, for the process's own, Ctrl+C is pressed. Each request is
    /// answered by a fresh instance of it; one that stops without answering is a 500, which is said on
    /// <paramref name="errors"/>, and the server carries on. What the requests keep is kept in <paramref name="keyValue"/>.
    /// The package at <paramref name="packageRoot"/>, if it is one, serves the browser app its host's <c>client</c> names
    /// beside its routes, built first and built again when it changes (see <see cref="ServedClient"/>).
    /// </summary>
    private static int Serve(Shell shell, FSharpList<string> arguments, byte[] wasm, KeyValueImport.Store keyValue, int port, TextWriter errors, RequestTracing? tracing, string? packageRoot)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(shell.Stop);
        ConsoleCancelEventHandler interrupted = (_, pressed) =>
        {
            pressed.Cancel = true;
            stopping.Cancel();
        };
        var own = shell.Io.IsInherited;
        if (own)
        {
            Console.CancelKeyPress += interrupted;
        }

        Task? clientWatching = null;
        try
        {
            var gate = new object();
            void Report(string line)
            {
                lock (gate)
                {
                    errors.WriteLine(line);
                }
            }

            var client = ServedClient(shell, packageRoot, Report, stopping.Token, out clientWatching, out var rebuildClient, out var clientFailed);
            if (clientFailed)
            {
                return 1;
            }

            var outcome = WasmServer.serve(
                shell.Io,
                arguments,
                Program.NewBinary(wasm),
                keyValue,
                port,
                stopping.Token,
                FuncConvert.FromAction<string>(address => Report(client is null ? $"Serving {address} (Ctrl+C to stop)" : $"Serving {address}, with the client's page (Ctrl+C to stop)")),
                FuncConvert.FromAction<string>(Report),
                tracing is null ? FSharpOption<RequestTracing>.None : FSharpOption<RequestTracing>.Some(tracing),
                client is null ? FSharpOption<ClientSite>.None : FSharpOption<ClientSite>.Some(client),
                // Under `nanyx run --watch`, a later build is swapped in for this one (see `ReloadServer`).
                FuncConvert.FromAction<ServedProgram>(served =>
                {
                    if (shell.Reloads is { } reloads)
                    {
                        reloads.Reloaded = rebuildClient;
                        reloads.Serving = served;
                    }
                }));
            return outcome.IsOk ? 0 : ReportRunError(outcome.ErrorValue, errors);
        }
        finally
        {
            if (shell.Reloads is { } reloads)
            {
                reloads.Serving = null;
                reloads.Reloaded = null;
            }

            stopping.Cancel();
            clientWatching?.Wait();
            if (own)
            {
                Console.CancelKeyPress -= interrupted;
            }
        }
    }

    /// <summary>
    /// How the served program <paramref name="wasm"/>, built with debug probes, is served under the debugger, with the
    /// program's standard streams and the debugger the session gives: on <paramref name="port"/>, its requests answered
    /// one at a time (see <c>WasmServer.serveDebugging</c>), what the server says written to <paramref name="errors"/>.
    /// What the requests keep is kept in <paramref name="keyValue"/>.
    /// </summary>
    private static FSharpFunc<ProgramIo, FSharpFunc<ServingDebugger, FSharpFunc<CancellationToken, FSharpResult<Unit, RunError>>>> ServeDebugged(FSharpList<string> arguments, byte[] wasm, KeyValueImport.Store keyValue, int port, TextWriter errors)
    {
        var gate = new object();
        void Report(string line)
        {
            lock (gate)
            {
                errors.WriteLine(line);
            }
        }

        return FuncConvert.FromFunc<ProgramIo, ServingDebugger, CancellationToken, FSharpResult<Unit, RunError>>((io, debugger, stop) =>
            WasmServer.serveDebugging(
                io,
                arguments,
                Program.NewBinary(wasm),
                keyValue,
                port,
                stop,
                FuncConvert.FromAction<string>(address => Report($"Serving {address} under the debugger, a request at a time: stop the debug session to stop it")),
                FuncConvert.FromAction<string>(Report),
                debugger));
    }
    /// <summary>
    /// How the requests of the served program <paramref name="result"/> are traced: each saved in the store of the project
    /// at <paramref name="root"/>, under the program's entry, the def its host's <c>run</c> is given, in its module, or a
    /// script's, named by the script <paramref name="script"/>.
    /// </summary>
    private static RequestTracing RequestTracingOf(CompileResult result, string root, string script)
    {
        var entry = result.Typed is null ? null : LiveMode.entryName(result.Typed.Value.Module);
        var function = new TracedFunction(
            result.ModuleName is { } named ? named.Value : Path.GetFileNameWithoutExtension(script),
            entry is null ? "entry" : entry.Value);
        return new RequestTracing(
            Backend.CheckedExports.start,
            FuncConvert.FromFunc<string, string, FSharpList<Entry>, Unit>((method, path, entries) =>
            {
                // Requests are answered at once, and two saved in the same moment would take one name: they are saved
                // one at a time. A trace that still can't be written is lost, and its request is answered all the same.
                lock (TracesSaved)
                {
                    try
                    {
                        TraceStore.save(root, new TraceHeader(function, TraceStart.NewRequest(method, path), DateTimeOffset.Now, Toolchain.version), entries);
                    }
                    catch (IOException)
                    {
                    }
                }

                return null!;
            }));
    }

    /// <summary>The exit code of a run stopped from outside, as Ctrl+C stops a program: 128 and SIGINT's number.</summary>
    private const int StoppedExitCode = 130;

    /// <summary>What saving a served program's request traces holds, so that they are saved one at a time.</summary>
    private static readonly object TracesSaved = new();

    /// <summary>The tour's section on tail recursion, which a program that ran out of stack is pointed to.</summary>
    private const string TailRecursionDocs = "https://nanyx.dev/docs/tour/functions#tail-recursion";

    /// <summary>
    /// Runs the program the compile server built for this process's <c>nanyx run</c> (see <c>ProgramHandOff</c>), with
    /// <paramref name="arguments"/>, reading and writing <paramref name="directories"/>, as <see cref="RunProgram"/>
    /// runs one it built itself; gives its exit code.
    /// </summary>
    internal static int RunHandedOff(string[] arguments, string[] directories, byte[] wasm)
    {
        var outcome = WasmRunner.runBinaryWithDbg(ProgramIo.Inherited, ListModule.OfSeq(arguments), ListModule.OfSeq(directories), wasm, FuncConvert.FromFunc<DbgHit, bool>(Probing.leftToProgram));
        return outcome.IsOk ? 0 : ReportRunError(outcome.ErrorValue, Console.Error);
    }

    private static int ReportRunError(RunError error, TextWriter errors)
    {
        switch (error)
        {
            case RunError.InvalidModule invalid:
                errors.WriteLine($"Internal error in the compiler, whose WebAssembly is invalid ({invalid.Item}): report it at https://github.com/nanyx-lang/nanyx/issues");
                return 1;
            case RunError.Trapped trapped:
                errors.WriteLine($"Runtime error: {trapped.message}{WasmRunner.stackText(trapped.stack)}");
                return 1;
            // The program said why it stopped before it trapped, so only the stack follows.
            case RunError.Crashed crashed:
                if (!crashed.stack.IsEmpty)
                {
                    errors.WriteLine(WasmRunner.stackText(crashed.stack).TrimStart('\n'));
                }

                return 1;
            case var _ when error.IsOutOfMemory:
                errors.WriteLine("Runtime error: out of memory");
                return 1;
            case RunError.StackOverflow overflow:
                var where = FSharpOption<string>.get_IsSome(overflow.functionName) ? $" in '{overflow.functionName.Value}'" : "";
                errors.WriteLine(
                    $"Runtime error: the program ran out of stack{where}: a call that isn't a tail call keeps its caller's stack until it returns, so a function that calls itself that way uses stack for every call (see {TailRecursionDocs})");
                return 1;
            case RunError.ArithmeticError arithmetic:
                // The stack names the function, when there is one.
                var function = arithmetic.stack.IsEmpty ? arithmetic.functionName : FSharpOption<string>.None;
                errors.WriteLine($"Runtime error: {WasmRunner.describeFault(arithmetic.fault, function)}{WasmRunner.stackText(arithmetic.stack)}");
                return 1;
            // As the compiler writes a diagnostic with no place, and then the stack where the program asked.
            case RunError.ReplayDiverged diverged:
                errors.WriteLine($"error {DiagnosticCodes.ReplayDiverged.Code}: {DiagnosticCodes.ReplayDiverged.Title}\n  = {diverged.message}{WasmRunner.stackText(diverged.stack)}");
                return 1;
            // Whatever stopped it says so.
            case var _ when error.IsStopped:
                return StoppedExitCode;
            case RunError.CannotServe cannot:
                errors.WriteLine($"error: the program can't be served on port {cannot.port}: {cannot.reason}. Give the host another `port` in its `settings`");
                return 1;
            // The program said why it stopped (a deferred error writes itself to stderr) before it exited.
            case RunError.Exited exited:
                return exited.Item;
            default:
                errors.WriteLine($"Run failed: {error}");
                return 1;
        }
    }
}
