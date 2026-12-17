using Consolo;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Run a Nanyx program: a .nyx file, or the @entry of a package.
    /// </summary>
    /// <param name="path">A .nyx file to run as a script, or a package's directory or .nyxp manifest, followed by the program's arguments; none means the package the current directory is in. Put -- before arguments that start with -, so that they are not read as run's options.</param>
    /// <param name="checkMemory">Check the program's reference counting as it runs: stop at a block freed twice or an object used after it was freed, and fail if anything is left on the heap at the end.</param>
    /// <param name="memory">Check the program's memory as --check-memory does, and once it stops, write to stderr how many blocks it allocated and freed, how many objects it built in the block of one it gave up, how many bytes it allocated, the most it held at once, and how far the heap grew.</param>
    /// <param name="timings">Write how long each module took to check to stderr, as a tree of the modules each one imported, and how long the program took to emit. On a terminal, the tree is shown live while the compile runs.</param>
    /// <param name="host">The host to run the package's @entry under, in place of its manifest's host: a host package the compiler ships, such as nanyx.cli.host, or the directory of one. A script names its host with a ::host directive.</param>
    /// <param name="noInline">Compile every call as a call, without inlining: for working on the compiler, to tell whether a misbehaving program is the inliner's doing.</param>
    /// <param name="yieldAtEveryWait">Make every call that can wait stop once and be resumed: for working on the compiler, to run each way a function that waits has of stopping and carrying on.</param>
    /// <param name="allowDir">A directory the program may read and write besides the current directory, which it always may. A path outside them is #permissionDenied.</param>
    /// <param name="profile">Sample the run with Wasmtime's guest profiler and write the profile to this file, in the Firefox profiler's format, to open at profiler.firefox.com.</param>
    /// <param name="dbgTo">Write each dbg the program reaches to this file, made anew, as a line of JSON (its file, line, column, value and sequence number), and none to stderr: for an editor, to show the values where they are written.</param>
    /// <param name="showValues">With --dbg-to, write to its file each value the program's own code binds or gives as well, as a line whose kind is value: what each def that isn't a function binds, and what each statement gives that isn't (). A dbg's line has the kind dbg.</param>
    /// <param name="debug">Run the program under the debugger: built with debug probes, it speaks the Debug Adapter Protocol on stdin and stdout, for an editor such as VS Code, which stops it at breakpoints, steps it and shows its stack and variables. What the program writes is sent to the editor, and its input is empty.</param>
    /// <param name="dapPort">With --debug, speak the protocol on this port of 127.0.0.1 instead, for one editor to connect to, and give the program this process's standard streams, a terminal's: 0 has the system choose the port, which is written to stderr.</param>
    /// <param name="dapPortFile">With --dap-port, write the port the debugger listens on to this file too, for the editor that started it.</param>
    /// <param name="record">Record the run to this file: every call the program makes to read or write, its files, its environment, the clock and random numbers, so that --replay can run it again exactly. The recording holds everything the program reads, in full.</param>
    /// <param name="replay">Replay the recording in this file, made by --record of the same program on this compiler: the program is given what the recorded run read, whatever is there now, and stopped where it asks for something else.</param>
    /// <param name="live">With --replay, go on live where the program asks for something the recording doesn't have, or the recording ends, rather than stopping: each call from there is made for real, and where it went live is written to stderr. The program may have changed since the recording was made.</param>
    /// <param name="noTraces">Keep no traces of a served program's requests. Without it, each request is kept in the project's .nanyx/traces, in full, to be shown and replayed in the editor, unless the CI environment variable is true.</param>
    /// <param name="filesInMemory">Run the program with its files in memory: it reads the real files until it writes, appends to or deletes them, and nothing it does reaches the disk. The program is built from its host's root for this, which the console host has.</param>
    /// <param name="watch">Run the program, and again each time a source file or manifest of it or of a local dependency changes, in this process, until Ctrl+C: a run still going is stopped first, a line on stderr marks each run off, and a run's input is empty. A program that runs once is recorded as it runs, and the next run, of the changed program, is given what the last one read, its input, files, HTTP responses and the clock, going on live where the new code asks for something else; a line says how many recorded calls it replayed, and where it went live.</param>
    /// <param name="step">With --debug, debug one recorded step of a browser app's timeline, in this file, which the Timeline view's Debug this update writes: its update runs once, on the model before the step and its message, with its effects answered from what the step recorded, and stops where it makes a call the step doesn't have.</param>
    /// <param name="noReplay">With --watch, start each run afresh, reading its inputs as they are now, rather than answering it from the last run's recording: for a program whose run is long, which a replay would take as long to run again.</param>
    /// <param name="noServer">Build the program in this process, not in the compile server that keeps the compiler warm between commands.</param>
    /// <param name="fresh">Build the program afresh, rather than run the one kept from its last run, which is run again while every file it was built from reads the same.</param>
    [Consolo("run")]
    public static int Run(
        [Consolo("check-memory")] bool checkMemory = false,
        [Consolo("memory")] bool memory = false,
        [Consolo("timings")] bool timings = false,
        [Consolo("host")] string? host = null,
        [Consolo("no-inline")] bool noInline = false,
        [Consolo("yield-at-every-wait")] bool yieldAtEveryWait = false,
        [Consolo("allow-dir")] string[]? allowDir = null,
        [Consolo("profile")] string? profile = null,
        [Consolo("dbg-to")] string? dbgTo = null,
        [Consolo("files-in-memory")] bool filesInMemory = false,
        [Consolo("show-values")] bool showValues = false,
        [Consolo("debug")] bool debug = false,
        [Consolo("dap-port")] string? dapPort = null,
        [Consolo("dap-port-file")] string? dapPortFile = null,
        [Consolo("record")] string? record = null, [Consolo("replay")] string? replay = null,
        [Consolo("live")] bool live = false,
        [Consolo("no-traces")] bool noTraces = false,
        [Consolo("watch")] bool watch = false,
        [Consolo("no-replay")] bool noReplay = false,
        [Consolo("step")] string? step = null,
        [Consolo("no-server")] bool noServer = false,
        [Consolo("fresh")] bool fresh = false,
        params string[] path)
    {
        var memoryCheck = memory ? MemoryCheck.Report : checkMemory ? MemoryCheck.Check : MemoryCheck.Off;
        if (RunTarget(Shell.Process, ref path) is { } noTarget)
        {
            return noTarget;
        }

        if (noReplay && !watch)
        {
            Shell.Process.Error.WriteLine("error: --no-replay says how --watch starts a run again: give it with --watch.");
            return UsageError;
        }

        if (watch)
        {
            return Unwatched(Shell.Process, (debug, "--debug"), (profile is not null, "--profile"), (memoryCheck != MemoryCheck.Off, "--check-memory or --memory"), (record is not null || replay is not null || live, "--record, --replay or --live"))
                ?? LongLived.RunAgain() ?? RunWatching(ProcessCaching(), path, host, shell => RunIn(shell, memoryCheck, path, timings, host, !noInline, allowDir ?? [], null, yieldAtEveryWait, dbgTo, filesInMemory, showValues, noTraces: noTraces), replaysInputs: !noReplay);
        }

        // A plain run is built by the compile server, warm, and its program run here (see `ProgramHandOff`).
        var plain = memoryCheck == MemoryCheck.Off && profile is null && dbgTo is null && !filesInMemory && !showValues && !debug && dapPort is null
            && dapPortFile is null && record is null && replay is null && !live && step is null;
        // And one that was built before, from files that all read the same now, is not built at all (see `KeptRun`).
        var kept = plain && !fresh;
        if (kept && !timings && Shell.Served is null && (allowDir ?? []).All(directory => Directory.Exists(Shell.Process.FullPath(directory)))
            && KeptRun.TryLoad(Shell.Process, path, host, !noInline, yieldAtEveryWait) is var (name, wasm))
        {
            return RunHandedOff([name, .. path.Skip(1)], [Shell.Process.Directory, .. (allowDir ?? []).Select(Shell.Process.FullPath)], wasm);
        }

        if (plain && ServerClient.TryRun(noServer, out var served, RunHandedOff))
        {
            return served;
        }

        if (!TryDebugMode(Shell.Process, debug, dapPort, dapPortFile, out var mode))
        {
            return UsageError;
        }

        var recordMode = record is null && replay is null && !live ? null : new RecordMode(record, replay, live);
        int RunWith(Shell shell) => RunIn(shell, memoryCheck, path, timings, host, !noInline, allowDir ?? [], profile, yieldAtEveryWait, dbgTo, filesInMemory, showValues, mode, recordMode, noTraces, step);
        return TellingWhyNot(Shell.Process, mode, shell => kept ? RunKeepingIn(shell, path, host, !noInline, yieldAtEveryWait, RunWith) : RunWith(shell));
    }

    /// <summary>
    /// Does <paramref name="run"/>, a plain <c>nanyx run</c> of <paramref name="path"/> in <paramref name="shell"/> with
    /// these options, keeping the program it builds for the next run of it (see <see cref="KeptRun"/>).
    /// </summary>
    internal static int RunKeepingIn(Shell shell, string[] path, string? host, bool inlineCalls, bool yieldAtEveryWait, Func<Shell, int> run)
    {
        using var keeping = KeptRun.For(shell, path, host, inlineCalls, yieldAtEveryWait, () => KeptRoots(shell, path.FirstOrDefault(), host));
        return run(shell with { Kept = keeping });
    }

    /// <summary>
    /// The directories whose every source file and manifest a kept run of what <paramref name="single"/> names counts
    /// (see <see cref="KeptRun"/>): those <c>--watch</c> watches for it (see <see cref="WatchedRoots(Shell, string?, string?)"/>),
    /// but none for a script that is no package's file, which is built from the files it reads alone.
    /// </summary>
    private static IEnumerable<string> KeptRoots(Shell shell, string? single, string? host) =>
        single is not null && !IsPackagePath(shell, single) && PackageModule.fileOf(shell.FullPath(single)) is null ? [] : WatchedRoots(shell, single, host);

    /// <summary>
    /// What <c>nanyx run</c> does, run in <paramref name="shell"/>. The program may read and write the shell's directory
    /// and each of <paramref name="allowedDirectories"/>. With <paramref name="profile"/>, the run is profiled into that
    /// file (see <see cref="RunProgram"/>), and with <paramref name="record"/>, recorded or replayed (see <see cref="RunRecorded"/>).
    /// </summary>
    internal static int RunIn(Shell shell, MemoryCheck memoryCheck, string[] path, bool timings = false, string? host = null, bool inlineCalls = true, string[]? allowedDirectories = null, string? profile = null, bool yieldAtEveryWait = false, string? dbgTo = null, bool filesInMemory = false, bool showValues = false, DebugMode? debug = null, RecordMode? record = null, bool noTraces = false, string? step = null)
    {
        if (RunTarget(shell, ref path) is { } noTarget)
        {
            return noTarget;
        }
        if (RunModesRefused(shell, debug, ref record, profile is not null || memoryCheck != MemoryCheck.Off || dbgTo is not null) is { } refused)
        {
            return refused;
        }

        if (profile is not null && memoryCheck != MemoryCheck.Off)
        {
            shell.Error.WriteLine("error: --profile can't be given with --check-memory or --memory, whose checks would be in the profile: give one or the other.");
            return UsageError;
        }

        if (showValues && dbgTo is null)
        {
            shell.Error.WriteLine("error: --show-values writes the values to the file --dbg-to names: give it --dbg-to too.");
            return UsageError;
        }

        // What follows the program is its own: its arguments, which it reads through `Env`.
        var single = path.FirstOrDefault();
        var programArguments = path.Skip(1).ToArray();
        var directories = allowedDirectories?.Select(shell.FullPath).ToArray() ?? [];
        if (directories.FirstOrDefault(directory => !Directory.Exists(directory)) is { } missing)
        {
            shell.Error.WriteLine($"error: --allow-dir names {shell.DisplayPath(missing)}, which is not a directory.");
            return UsageError;
        }

        if (step is not null && debug is null)
        {
            shell.Error.WriteLine("error: --step names a step of a browser app's timeline to debug: give --debug too.");
            return UsageError;
        }

        if (step is not null && single is not null && !IsPackagePath(shell, single))
        {
            shell.Error.WriteLine("error: --step debugs a step of a browser app's timeline, which a script isn't: give the app's package.");
            return UsageError;
        }

        if (single is not null && !IsPackagePath(shell, single))
        {
            // A test file of a package has no program: running it runs its tests.
            if (PackageModule.testFileOf(shell.FullPath(single)) is not null)
            {
                return RunTestsOf(shell, single, ProgramOption(programArguments, memoryCheck, profile, dbgTo, showValues, debug, record, host, yieldAtEveryWait, inlineCalls, directories), timings, filesInMemory);
            }

            return NoHostForScript(shell, host)
                ?? Execute(shell, single, Target.Run, outputPath: null, memoryCheck: memoryCheck, timings: timings, programArguments: programArguments, inlineCalls: inlineCalls, allowedDirectories: directories, profile: profile, yieldAtEveryWait: yieldAtEveryWait, dbgTo: dbgTo, filesInMemory: filesInMemory, showValues: showValues, debug: debug, record: record, noTraces: noTraces);
        }

        if (!TryUpdateLockfile(shell, single, frozen: false, out var failed) || !TryFindPackage(shell, single, host, out var package, out failed))
        {
            return failed;
        }

        if (NoProgramInTestPackage(shell, package) is { } testPackage)
        {
            return testPackage;
        }

        // A program that runs in a web page is built and served, for the browser to run, or one step of its timeline
        // debugged.
        if (package.Host is { } pageHost && pageHost.Value.RunsInPage)
        {
            // Served from this process, which the compile server is not the one to do.
            if (shell.HandOff is { } handOff)
            {
                handOff.Decline();
                return 0;
            }

            if (step is not null && debug is not null)
            {
                return DebugStep(shell, package, step, debug, timings);
            }

            var pageRefused = memoryCheck == MemoryCheck.Check ? "--check-memory" : memoryCheck == MemoryCheck.Report ? "--memory"
                : profile is not null ? "--profile" : dbgTo is not null ? "--dbg-to" : filesInMemory ? "--files-in-memory"
                : debug is not null ? "--debug" : record?.Record is not null ? "--record" : null;
            // `--replay` opens a saved timeline of the app (see `ServePage`).
            return ServePage(shell, package, single is null ? [] : [single], host, pageRefused, record);
        }

        if (step is not null)
        {
            shell.Error.WriteLine($"error: --step debugs a step of a browser app's timeline, and {package.Manifest.Name} doesn't run in a web page.");
            return UsageError;
        }

        if (filesInMemory)
        {
            if (PackageModule.inMemory(package) is not { } inMemory)
            {
                return NoFilesInMemory(shell, package.Host);
            }

            package = inMemory.Value;
        }

        // As for a script, stdout belongs to the program, so the build's diagnostics go to stderr, in the run's box.
        using var box = RunBox.For(shell, $"run {package.Manifest.Name}");
        var compiling = box is null ? shell : shell with { Error = box.Lines };
        var build = BuildPackage(compiling, package, timings);
        // A build that says something is not kept: the kept program would not say it again.
        if (!build.Diagnostics.IsEmpty)
        {
            shell.Kept?.Drop();
        }

        PrintDiagnostics(compiling, WorthStoppingFor(build.Diagnostics), compiling.Error);
        var deferred = ErrorsDeferred(build);
        if (HasErrors(build.Diagnostics) && !deferred)
        {
            return 1;
        }

        var entry = PackageModule.entryResult(build);
        if (entry is null)
        {
            var nothing = package.Host is null
                ? $"It names no host, so it is a library, which can't be run: name the host its `@entry` runs under in its manifest, as `host = (package = \"{Hosts.consolePackage}\")`"
                : "It has no `@entry`, so there is nothing to run";
            PrintDiagnostics(compiling, General(DiagnosticCodes.NothingToRun, package.Manifest.Name, nothing), compiling.Error);
            return 1;
        }

        ReportDeferredRun(compiling, deferred, build.Diagnostics);
        return RunProgram(compiling, entry.Value, deferred, memoryCheck, timings, [package.Manifest.Name, .. programArguments], inlineCalls, directories, HostSettings.port(package.Host, package.Manifest.Host), package.Manifest.Root, profile, yieldAtEveryWait, dbgTo, showValues ? package.Manifest.Root : null, debug is null ? null : package.Manifest.Root, debug, record, noTraces: noTraces);
    }

    /// <summary>Says on stderr, before a debug run in spite of errors, how many there are.</summary>
    private static void ReportDeferredRun(Shell shell, bool deferred, FSharpList<Diagnostic> diagnostics)
    {
        if (deferred)
        {
            shell.Error.WriteLine($"Running{WithDeferred(deferred, diagnostics)}");
        }
    }

    /// <summary>
    /// The error for <c>run --files-in-memory</c> with a program whose host, <paramref name="host"/>, has no root that runs
    /// it with its files in memory (see <c>Host.InMemory</c>).
    /// </summary>
    private static int NoFilesInMemory(Shell shell, FSharpOption<Host>? host)
    {
        var named = host is null ? "Its host" : $"The host '{host.Value.Package}'";
        shell.Error.WriteLine($"error: --files-in-memory needs a host that can run a program with its files in memory, and {named.ToLowerInvariant()[0]}{named[1..]} can't: a host declares the root that does it with `filesInMemory` in its manifest.");
        return UsageError;
    }

    /// <summary>
    /// What <c>nanyx run</c> does with the script <paramref name="inputFile"/>, which exists: compiles and runs it in
    /// <paramref name="shell"/>, and gives the exit code. The compiler's diagnostics and the run's own errors go to the
    /// shell's stderr. The program's command-line arguments are <paramref name="inputFile"/> followed by
    /// <paramref name="programArguments"/>, and it may read and write the shell's directory and each of
    /// <paramref name="allowedDirectories"/>, full paths. The Wasm tests call this to run programs in their own process.
    /// </summary>
    internal static int RunScript(Shell shell, string inputFile, MemoryCheck memoryCheck, bool timings = false, string[]? programArguments = null, bool inlineCalls = true, string[]? allowedDirectories = null, string? profile = null, bool yieldAtEveryWait = false, string? dbgTo = null, bool filesInMemory = false, bool showValues = false, DebugMode? debug = null, RecordMode? record = null, bool noTraces = false) =>
        RunScriptProgram(shell, inputFile, memoryCheck, timings, programArguments, inlineCalls, allowedDirectories, profile, yieldAtEveryWait, dbgTo, filesInMemory, showValues, debug, record, noTraces)
        ?? RunTestsOf(shell, inputFile, ProgramOption(programArguments ?? [], memoryCheck, profile, dbgTo, showValues, debug, record, null, yieldAtEveryWait, inlineCalls, allowedDirectories ?? []), timings, filesInMemory);

    /// <summary>What <see cref="RunScript"/> does with a script that has a program; null for one with only tests.</summary>
    private static int? RunScriptProgram(Shell shell, string inputFile, MemoryCheck memoryCheck, bool timings, string[]? programArguments, bool inlineCalls, string[]? allowedDirectories, string? profile, bool yieldAtEveryWait, string? dbgTo, bool filesInMemory, bool showValues, DebugMode? debug, RecordMode? record, bool noTraces)
    {
        // `run` is the user-facing command: its stdout belongs to the program, so compiler chatter is kept off it, and
        // on a terminal it goes in the run's box.
        using var box = RunBox.For(shell, $"run {shell.DisplayPath(shell.FullPath(inputFile))}");
        var compiling = box is null ? shell : shell with { Error = box.Lines };

        // Script mode: the file's :: directives say what a package's manifest would. The packages from the index they
        // pin are downloaded first, as `nanyx pull` downloads them.
        if (!TryPullScript(compiling, inputFile))
        {
            return 1;
        }

        if (filesInMemory && Script.hostOf(compiling.Packages, compiling.FullPath(inputFile)) is { } host && host.Value.InMemory is null)
        {
            return NoFilesInMemory(compiling, host);
        }

        var result = CompileScript(compiling, inputFile, timings, filesInMemory);
        if (HasOnlyTests(result))
        {
            return null;
        }

        // A script with nothing to run is still compiled and instantiated, as a program is, and then said to have
        // nothing to run; its exit code stays that of `nanyx test` of a file with no tests.
        var exitCode = RunCompiledScript(compiling, inputFile, result, memoryCheck, timings, programArguments, inlineCalls, allowedDirectories, profile, yieldAtEveryWait, dbgTo, showValues, debug, record, noTraces);
        if (exitCode == 0 && NothingToRun(shell.DisplayPath(shell.FullPath(inputFile)), result) is { } nothing)
        {
            compiling.Error.WriteLine(nothing);
        }

        return exitCode;
    }

    /// <summary>Runs the script <paramref name="inputFile"/>, compiled to <paramref name="result"/>, as <c>run</c> does
    /// once it has compiled it: so a caller can compile a script once and run it more than one way, as the tests of the
    /// docs' examples run each with and without inlining.</summary>
    internal static int RunCompiledScript(Shell shell, string inputFile, CompileResult result, MemoryCheck memoryCheck, bool timings = false, string[]? programArguments = null, bool inlineCalls = true, string[]? allowedDirectories = null, string? profile = null, bool yieldAtEveryWait = false, string? dbgTo = null, bool showValues = false, DebugMode? debug = null, RecordMode? record = null, bool noTraces = false)
    {
        PrintDiagnostics(shell, WorthStoppingFor(result.Diagnostics), shell.Error);
        // A debug run: type and name errors the compiler deferred do not stop it. Each is reported again if the
        // program reaches it.
        var deferred = ErrorsDeferred(result);
        ReportDeferredRun(shell, deferred, result.Diagnostics);
        // A file of a package runs as its package's program does: served on the port its manifest's host settings give,
        // naming its files from the package's root, and keeping its traces there.
        var package = ManifestOf(shell, shell.FullPath(inputFile)) is { } manifest && PackageModule.findIn(shell.Packages, manifest) is { IsOk: true } found ? found.ResultValue : null;
        var port = package is null
            ? HostSettings.port(Script.hostOf(shell.Packages, shell.FullPath(inputFile)), FSharpOption<HostEntry>.None)
            : HostSettings.port(package.Host, package.Manifest.Host);
        var packageRoot = package?.Manifest.Root;
        return RunProgram(shell, result, deferred, memoryCheck, timings, [inputFile, .. programArguments ?? []], inlineCalls, allowedDirectories, port, packageRoot, profile, yieldAtEveryWait, dbgTo, showValues ? shell.FullPath(inputFile) : null, debug is null ? null : packageRoot ?? Path.GetDirectoryName(shell.FullPath(inputFile)), debug, record, noTraces: noTraces);
    }
}
