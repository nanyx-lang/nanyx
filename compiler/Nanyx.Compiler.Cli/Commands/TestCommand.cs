using Consolo;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using Nanyx.Runtime.Recording;
using NyxCompiler;
using System.Globalization;
using System.Text.RegularExpressions;
using Transpiler.Wasm;

/// <summary>
/// <c>nanyx test</c>: builds the tests of a package or a script as a test build, under the test host, and runs each in
/// an instance of its own (see <see cref="WasmTester"/>), reporting each as it ends.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// Run the tests of a package, the defs marked @test, beside its code and in the files its manifest's tests field selects, or of a script, whose top-level statements are not run.
    /// </summary>
    /// <param name="path">A .nyx script, a source file or test file of a package, whose tests alone run, in its package's test build, or a package's directory or .nyxp manifest; none means the package the current directory is in.</param>
    /// <param name="filter">Run only the tests whose full name, as geometry.`adds points`, contains this text.</param>
    /// <param name="seed">The seed of each test's Random, as random.seeded takes one. Without it, a seed is chosen at random, and printed when a test fails, so that a run can be repeated.</param>
    /// <param name="timeout">How many seconds a test may run before it is stopped, and fails; 10 by default.</param>
    /// <param name="release">Refuse any error. Without it, type and name errors are deferred, as nanyx run defers them.</param>
    /// <param name="timings">Write how long each module took to check to stderr, as a tree of the modules each one imported. On a terminal, the tree is shown live while the compile runs.</param>
    /// <param name="format">How to write the report: text, for a person to read, as without it, or json, one JSON object on each line, for a tool such as an editor to read.</param>
    /// <param name="list">List the tests that would run, each with where it is written, and run none.</param>
    /// <param name="test">Run only the test of this full name, as the report writes it, geometry.`adds points`; several, one on each line. A name that names no test is an error.</param>
    /// <param name="module">Run only the tests of the module of this name. A name that names no module with tests is an error.</param>
    /// <param name="filesInMemory">Run each @test(#io) test with its files in memory, over the real ones: it reads the real files, and nothing it writes, appends, makes or deletes reaches the disk. The tests are built from the test host's root for this.</param>
    /// <param name="showOutput">Write what each test printed, each dbg it reached among it, under its line, a passing test's too. Without it, only a failing test's is written: a passing test's is dropped.</param>
    /// <param name="noTraces">Keep no traces of the tests' runs. Without it, each test's run is kept in the project's .nanyx/traces, to be shown and replayed in the editor, unless the CI environment variable is true.</param>
    /// <param name="debug">Run the tests under the debugger, as nanyx run --debug runs a program: built with debug probes, it speaks the Debug Adapter Protocol on stdin and stdout, for an editor such as VS Code, which stops them at breakpoints in the tests and in the code they call. The report goes to stderr, and no test is stopped for running long, nor traced.</param>
    /// <param name="dapPort">With --debug, speak the protocol on this port of 127.0.0.1 instead, and write the report to stdout: 0 has the system choose the port, which is written to stderr.</param>
    /// <param name="dapPortFile">With --dap-port, write the port the debugger listens on to this file too, for the editor that started it.</param>
    /// <param name="coverage">Record which places in the project's own files each test runs, its statements, the arms of its matches, the branches of its ifs and the bodies of its functions, and report how many of each file's the tests ran between them; with --format json, each test's, and where a failing test failed, for an editor to mark. Not with --debug.</param>
    /// <param name="stdlib">Run the standard library's tests, the examples in its doc comments fenced ```nanyx test, rather than a package's or a script's. With a path, a checkout of the library's source (stdlib in the repository), its examples are read from the files there, and failures are shown at them; the code they call is the compiler's own either way.</param>
    /// <param name="impacted">Run only the tests a change since their last run with --coverage reaches, as the project's .nanyx/coverage keeps it: those that ran a function whose definition has changed, or that ran in a file where something other than a function's definition has changed, and those it has nothing of, as a new test. A change to the manifest, the lockfile, a dependency or the compiler reaches every test. It records coverage, as --coverage does. Not with --debug.</param>
    /// <param name="watch">Run the tests, and again each time a source file or manifest of the package or script or of a local dependency changes, in this process, until Ctrl+C: a run still going is stopped first, and a line on stderr marks each run off. A run after the first runs only the tests the change reaches, those that didn't pass and those marked @test(#io), unless --all is given.</param>
    /// <param name="all">Run every test, not only those a change reaches: after each change with --watch, and in a run the compile server makes after an edit.</param>
    /// <param name="noServer">Run the command in this process, not in the compile server that keeps the compiler warm between commands.</param>
    /// <param name="fresh">Build the tests afresh, rather than run them from the build the last run kept, which is used while that build said nothing and every file it read reads the same.</param>
    [Consolo("test")]
    public static int Test(
        [Consolo("filter")] string? filter = null,
        [Consolo("seed")] string? seed = null,
        [Consolo("timeout")] string? timeout = null,
        [Consolo("release")] bool release = false,
        [Consolo("timings")] bool timings = false,
        [Consolo("format")] string? format = null,
        [Consolo("list")] bool list = false,
        [Consolo("test")] string? test = null,
        [Consolo("module")] string? module = null,
        [Consolo("files-in-memory")] bool filesInMemory = false,
        [Consolo("show-output")] bool showOutput = false,
        [Consolo("no-traces")] bool noTraces = false,
        [Consolo("debug")] bool debug = false,
        [Consolo("dap-port")] string? dapPort = null,
        [Consolo("dap-port-file")] string? dapPortFile = null,
        [Consolo("coverage")] bool coverage = false,
        [Consolo("impacted")] bool impacted = false,
        [Consolo("stdlib")] bool stdlib = false,
        [Consolo("watch")] bool watch = false,
        [Consolo("all")] bool all = false,
        [Consolo("no-server")] bool noServer = false,
        [Consolo("fresh")] bool fresh = false,
        params string[] path)
    {
        // A test build that said nothing, of files that all read the same now, is not built again: its tests are run
        // from the build the last run kept (see `KeptRun`).
        var keeps = !watch && !debug && !list && !coverage && !impacted && !stdlib && !timings && !fresh && dapPort is null && dapPortFile is null;
        var kept = $"{release}\n{filesInMemory}\n{noTraces}";
        if (keeps && Shell.Served is null && KeptRun.TryLoad(Shell.Process, "test", path, kept) is var (_, made) && TestProgram.Read(made) is { } program)
        {
            return TestIn(Shell.Process, path, filter, seed, timeout, release, timings, format, list, test, module, filesInMemory, showOutput, noTraces, kept: program);
        }

        // What a watch keeps of its tests between its runs: none for one that runs every test each time, or that
        // chooses its tests from their coverage, or reports to a tool, which is given every test's result. The compile
        // server keeps the same for the plain runs it is asked for, of each program and set of options (see
        // `WatchedTests.Served`): a run after an edit there runs the tests the edit reaches.
        var reaching = !all && !coverage && !impacted && format is null or "text";
        var watched = !reaching ? null
            : watch ? new WatchedTests()
            : Shell.Served is { } serving && !debug && !list ? WatchedTests.Served($"{serving.FullPath(path.FirstOrDefault() ?? ".")}\n{kept}")
            : null;
        return !watch && !debug && !list && ServerClient.TryRun(noServer, out var served)
            ? served
            : watch
            ? Unwatched(Shell.Process, (debug, "--debug"), (list, "--list"), (stdlib, "--stdlib"))
                ?? LongLived.RunAgain() ?? RunWatching(ProcessCaching(), path, null, shell => LintingLater(shell, lints => TestIn(shell, path, filter, seed, timeout, release, timings, format, list, test, module, filesInMemory, showOutput, noTraces, coverage: coverage, stdlib: stdlib, impacted: impacted, lintsLater: lints, watched: watched)))
            : TryDebugMode(Shell.Process, debug, dapPort, dapPortFile, out var mode)
            ? TellingWhyNot(Shell.Process, mode, shell => keeps
                ? KeepingIn(shell, "test", path, kept, null, keeping => TestIn(keeping, path, filter, seed, timeout, release, timings, format, list, test, module, filesInMemory, showOutput, noTraces, watched: watched))
                : TestIn(shell, path, filter, seed, timeout, release, timings, format, list, test, module, filesInMemory, showOutput, noTraces, debug: mode, coverage: coverage, stdlib: stdlib, impacted: impacted, watched: watched))
            : UsageError;
    }

    /// <summary>
    /// Runs <paramref name="run"/>, a test run whose build puts its linters' runs off (see <see cref="LaterLints"/>), and
    /// then writes what the linters said: the run's exit code, or 1 when it passed and a linter's rule set as an error
    /// didn't.
    /// </summary>
    private static int LintingLater(Shell shell, Func<LaterLints, int> run)
    {
        var lints = new LaterLints();
        var exitCode = run(lints);
        var reports = WorthStoppingFor(lints.Reports());
        if (!reports.IsEmpty)
        {
            PrintDiagnostics(shell, reports, shell.Error);
        }

        return exitCode == 0 && HasErrors(reports) ? 1 : exitCode;
    }

    /// <summary>What <c>nanyx test</c> does, run in <paramref name="shell"/>.</summary>
    internal static int TestIn(Shell shell, string[] path, string? filter = null, string? seed = null, string? timeout = null, bool release = false, bool timings = false, string? format = null, bool list = false, string? test = null, string? module = null, bool filesInMemory = false, bool showOutput = false, bool noTraces = false, Trace? replaying = null, string? dbgTo = null, DebugMode? debug = null, bool coverage = false, bool stdlib = false, bool impacted = false, LaterLints? lintsLater = null, TestProgram? kept = null, WatchedTests? watched = null)
    {
        using var phases = PhaseReport.Start(shell.Error, timings);
        using var checks = ModuleChecks.Start(shell);
        if (!TrySinglePath(shell, path, out var single))
        {
            return UsageError;
        }

        if (stdlib && single is not null && !Directory.Exists(shell.FullPath(single)))
        {
            shell.Error.WriteLine($"error: with --stdlib, the path is a checkout of the standard library's source, a directory, and there is none at '{single}'");
            return UsageError;
        }

        if (format is not null && format != TextFormat && format != JsonFormat)
        {
            shell.Error.WriteLine($"error: --format is {TextFormat} or {JsonFormat}, not '{format}'");
            return UsageError;
        }

        var json = format == JsonFormat;
        var refused = json ? "--format json" : debug is not null ? "--debug" : replaying is not null ? "--replay" : dbgTo is not null ? "--dbg-to" : list ? "--list" : null;
        // Each member of a project keeps its own coverage, so --impacted runs what a change reaches in each.
        if (kept is null && ForEachMember(shell, single, "Tested", member => TestIn(shell with { Kept = null }, [member], filter, seed, timeout, release, timings, format, list, test, module, filesInMemory, showOutput, noTraces, coverage: coverage, impacted: impacted, watched: watched), refused) is { } project)
        {
            return project;
        }

        if ((coverage || impacted) && debug is not null)
        {
            shell.Error.WriteLine("error: --coverage records what a test runs in a build of its own, which can't be debugged: give --coverage or --debug");
            return UsageError;
        }

        // What a change reaches is told from what each test last ran, so the tests that run record it again.
        coverage |= impacted;

        long? givenSeed = null;
        if (seed is not null)
        {
            if (!long.TryParse(seed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
            {
                shell.Error.WriteLine($"error: --seed is a whole number, as a failed run prints it, not '{seed}'");
                return UsageError;
            }

            givenSeed = parsed;
        }

        var limit = WasmTester.defaultTimeout;
        if (timeout is not null)
        {
            if (!double.TryParse(timeout, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
            {
                shell.Error.WriteLine($"error: --timeout is how many seconds a test may run, a number more than 0, not '{timeout}'");
                return UsageError;
            }

            limit = TimeSpan.FromSeconds(seconds);
        }

        var notBuilt = 0;
        if ((kept ?? BuildTests(shell, single, json, release, timings, filesInMemory, noTraces, replaying, debug, coverage, stdlib, lintsLater, out notBuilt)) is not { } program)
        {
            return notBuilt;
        }

        var (name, packageRoot, directory, onlyFile, diagnostics, root, traced, coveredFiles, options, wasm) = (program.Name, program.PackageRoot, program.Directory, program.OnlyFile, program.Diagnostics, program.Root, program.Traced, program.CoveredFiles, program.Options, program.Wasm);
        single = program.Single;
        // Under a package's root, or else beside the script.
        var tracesIn = packageRoot ?? directory;
        var chosenSeed = givenSeed ?? Random.Shared.NextInt64();
        var tests = TestTable.read(wasm);
        // What the project keeps of its tests' last runs, under its root, as traces are, but for CI's and the standard
        // library's runs, and a replay's, which keep none.
        var keepsCoverage = replaying is null && !stdlib && !EnvironmentOf(shell).Any(variable => variable.Item1 == "CI" && variable.Item2 == "true");
        var session = coverage
            ? new CoverageSession(
                CoveragePointsOf(coveredFiles, root!.Typed.Value, packageRoot),
                DependenciesOf(root!.Typed.Value, coveredFiles, packageRoot),
                keepsCoverage ? tracesIn : null,
                packageRoot is not null)
            : null;
        // The tests --test names, exactly, by the name the report writes or the name without backticks, and those of the
        // module --module names: each must be one, so that a list of tests that has gone stale doesn't run nothing. A
        // test marked @test(#cases(rows)) is named by its own name, which runs every row, or by a row's.
        var named = test?.Split('\n').Select(written => written.TrimEnd('\r')).Where(written => written.Length > 0).ToList() ?? [];
        bool IsNamed(ListedTest listed) => NamesOf(listed).Any(named.Contains);
        if (named.FirstOrDefault(written => !tests.Any(listed => NamesOf(listed).Contains(written))) is { } unknown)
        {
            shell.Error.WriteLine($"error: --test names {unknown}, which is no test of {name}: nanyx test --list lists them");
            return UsageError;
        }

        if (module is not null && !tests.Any(listed => listed.Module == module))
        {
            shell.Error.WriteLine($"error: --module names {module}, which is no module of {name} with tests: nanyx test --list lists them");
            return UsageError;
        }

        var chosen = tests
            .Where(listed => onlyFile is null || listed.File == onlyFile)
            .Where(listed => (named.Count == 0 && module is null) || IsNamed(listed) || listed.Module == module)
            .Where(listed => filter is null || Shown(listed).Contains(filter, StringComparison.Ordinal))
            .ToList();
        // A watch's run after its first runs the tests its build's changes reach (see `WatchedTests`), told from the
        // build's stamp of each test, in the order the build lists them, which is the module's.
        var stamps = new Dictionary<ListedTest, long>();
        if (watched is not null && root is not null && TestBuild.stamps(options, root.Typed.Value) is { } stamped && stamped.Value.Length == tests.Length)
        {
            foreach (var (listed, stamp) in tests.Zip(stamped.Value))
            {
                stamps[listed] = stamp;
            }
        }

        var reached = impacted || stamps.Count > 0;
        var selected = impacted
            ? chosen.Where(session!.Impacted).ToList()
            : stamps.Count > 0
            ? chosen.Where(listed => watched!.Due(name, Shown(listed), stamps[listed], listed.Io)).ToList()
            : chosen;
        var notImpacted = chosen.Count - selected.Count;
        if (list)
        {
            foreach (var listed in selected)
            {
                if (json)
                {
                    WriteJsonListedTest(shell.Out, listed);
                }
                else
                {
                    var crashes = FSharpOption<Nanyx.Runtime.ExpectedCrash>.get_IsSome(listed.Crashes) ? " (crashes)" : "";
                    shell.Out.WriteLine($"{Shown(listed)}{Values(listed)}{Io(listed)}{crashes}  {listed.File}:{listed.Line}:{listed.Column}");
                }
            }

            if (json)
            {
                WriteJsonSummary(shell.Out, true, 0, 0, null);
            }

            return 0;
        }

        if (debug is not null)
        {
            var deferredErrors = HasErrors(diagnostics) ? diagnostics.Count(diagnostic => diagnostic.Severity.IsError) : 0;
            return DebugTests(shell, root!, wasm, selected, json, name, deferredErrors, chosenSeed, directory, packageRoot, packageRoot is null ? shell.FullPath(single!) : name, debug);
        }

        // The functions a replay may enter, for an editor to fade those it didn't.
        var shownFunctions = root is null ? [] : ShownFunctionsOf(options.ShowValuesIn, root.Typed.Value).ToList();
        var points = session?.Points;
        var ran = new List<TestRun>();
        if (json)
        {
            WriteJsonStart(shell.Out, name, selected.Count, chosenSeed, HasErrors(diagnostics) ? diagnostics.Count(diagnostic => diagnostic.Severity.IsError) : 0, impacted ? selected.Select(Shown) : null, notImpacted);
            if (replaying is not null)
            {
                WriteJsonFunctions(shell.Out, shownFunctions, packageRoot);
            }

            if (points is not null)
            {
                WriteJsonPoints(shell.Out, points);
            }
        }
        else
        {
            var notRun = reached && notImpacted > 0 ? $", and not {Count(notImpacted, "other test")}, which no change reaches" : "";
            shell.Out.WriteLine($"Running {Count(selected.Count, "test")} in {name}{notRun}{WithDeferred(HasErrors(diagnostics), diagnostics)}");
            shell.Out.WriteLine();
        }

        var passed = 0;
        using var channel = dbgTo is null ? null : DbgChannel.Open(shell.FullPath(dbgTo), root!, packageRoot, shell.Error);
        if (dbgTo is not null && channel is null)
        {
            return 1;
        }

        channel?.WriteFunctions(shownFunctions);

        var recording = replaying is not null ? TestRecording.NewReplayedFrom(replaying.Entries) : traced ? TestRecording.Recorded : TestRecording.Unrecorded;
        if (recording.IsRecorded)
        {
            TraceStore.make(tracesIn);
        }

        // A watch's run that no change reaches a test of has no test to run, and no module to compile for one.
        var runs = stamps.Count > 0 && selected.Count == 0
            ? FSharpResult<FSharpList<TestRun>, RunError>.NewOk(FSharpList<TestRun>.Empty)
            : WasmTester.run(
            wasm,
            directory,
            EnvironmentOf(shell),
            FuncConvert.FromFunc<ListedTest, bool>(selected.Contains),
            chosenSeed,
            limit,
            options.ExportStart ? FSharpOption<string>.Some(Backend.CheckedExports.start) : FSharpOption<string>.None,
            recording,
            shell.Stop,
            // A test's trace is saved as soon as it ends, by the thread that ran it, and so before it is reported:
            // each function's traces are in a directory of their own, in a store made before any test runs.
            FuncConvert.FromAction<TestRun>(run =>
            {
                if (FSharpOption<FSharpList<Entry>>.get_IsSome(run.Calls))
                {
                    // A row's traces are kept apart from its test's other rows', so that each row keeps as many.
                    var traced = FSharpOption<ListedRow>.get_IsSome(run.Test.Row) ? $"{run.Test.Name} [{run.Test.Row.Value.Number}]" : run.Test.Name;
                    var header = new TraceHeader(new TracedFunction(run.Test.Module, traced), TraceStart.NewTest(Shown(run.Test)), DateTimeOffset.Now, Toolchain.version);
                    TraceStore.save(tracesIn, header, run.Calls.Value);
                }
            }),
            FuncConvert.FromAction<TestRun>(run =>
            {
                // A replay's values go to the channel, for an editor to show where they are, or else under its line.
                foreach (var hit in channel is null ? [] : run.Dbg)
                {
                    channel!.Write(hit);
                }

                if (run.Outcome.IsPassed)
                {
                    passed++;
                }

                ran.Add(run);
                if (stamps.TryGetValue(run.Test, out var stamp))
                {
                    watched!.Ran(name, Shown(run.Test), stamp, run.Outcome.IsPassed);
                }

                session?.Record(run);
                if (json)
                {
                    WriteJsonTest(shell.Out, run, points is null ? null : test => WriteJsonCovered(test, run, points));
                }
                else
                {
                    Report(shell.Out, run, showOutput || (replaying is not null && channel is null));
                }
            }));
        // What the tests that ended ran is kept, a run stopped part way among them, as a watch stops one when a file
        // changes: those tests' results are shown, so the next run tells what reaches them from what they ran then.
        session?.Save(tests);
        if (runs.IsError)
        {
            return ReportRunError(runs.ErrorValue, shell.Error);
        }

        var failedCount = selected.Count - passed;
        if (json)
        {
            if (session is not null)
            {
                WriteJsonCoverage(shell.Out, session, tests);
            }

            WriteJsonSummary(shell.Out, true, passed, failedCount, chosenSeed);
            return failedCount == 0 ? 0 : 1;
        }

        shell.Out.WriteLine();
        shell.Out.WriteLine(failedCount == 0 ? $"{passed} passed" : $"{passed} passed, {failedCount} failed");
        if (failedCount > 0)
        {
            shell.Out.WriteLine($"Seed {chosenSeed}: run them again with the same random numbers with --seed {chosenSeed}");
        }

        if (session is not null)
        {
            // Every test's last run counts, from the store, those that didn't run again among them.
            var everyRun = new SortedDictionary<string, SortedSet<int>>(StringComparer.Ordinal);
            foreach (var (_, _, covered, _) in session.Carried(tests))
            {
                foreach (var (file, indexes) in covered)
                {
                    if (!everyRun.TryGetValue(file, out var all))
                    {
                        everyRun[file] = all = [];
                    }

                    all.UnionWith(indexes);
                }
            }

            WriteCoverageSummary(shell.Out, session.Points, everyRun);
        }

        return failedCount == 0 ? 0 : 1;
    }

    /// <summary>
    /// The tests of what <paramref name="single"/> names, built for <see cref="TestIn"/> to run: a script's, a package's,
    /// one file of a package's, or with <paramref name="stdlib"/> the standard library's.
    /// </summary>
    internal sealed record TestProgram(string Name, string? PackageRoot, string Directory, string? Single, string? OnlyFile, FSharpList<Diagnostic> Diagnostics, CompileResult? Root, bool Traced, FSharpList<string> CoveredFiles, Backend.WasmOptions Options, byte[] Wasm)
    {
        /// <summary>This test build as the next run keeps it (see <see cref="KeptRun"/>): all but its root's result,
        /// which only a run that isn't kept reads, to debug the tests or record what they cover.</summary>
        public byte[] Written(bool release)
        {
            using var written = new MemoryStream();
            using (var writer = new BinaryWriter(written, System.Text.Encoding.UTF8))
            {
                writer.Write(Name);
                writer.Write(PackageRoot ?? "");
                writer.Write(Directory);
                writer.Write(Single ?? "");
                writer.Write(OnlyFile ?? "");
                writer.Write(Traced);
                writer.Write(release);
                writer.Write(Wasm.Length);
                writer.Write(Wasm);
            }

            return written.ToArray();
        }

        /// <summary>The test build <see cref="Written"/> wrote as <paramref name="written"/>, with no diagnostics,
        /// as only a build that has none is kept; none if it doesn't read.</summary>
        public static TestProgram? Read(byte[] written)
        {
            try
            {
                using var reader = new BinaryReader(new MemoryStream(written), System.Text.Encoding.UTF8);
                string? Given(string text) => text.Length == 0 ? null : text;
                var (name, packageRoot, directory, single, onlyFile, traced, release) = (reader.ReadString(), Given(reader.ReadString()), reader.ReadString(), Given(reader.ReadString()), Given(reader.ReadString()), reader.ReadBoolean(), reader.ReadBoolean());
                var wasm = reader.ReadBytes(reader.ReadInt32());
                return new TestProgram(name, packageRoot, directory, single, onlyFile, FSharpList<Diagnostic>.Empty, null, traced, FSharpList<string>.Empty, TestOptions(release, packageRoot, debug: false, exportStart: traced, [], FSharpList<string>.Empty), wasm);
            }
            catch (Exception error) when (error is IOException or ArgumentException or FormatException)
            {
                return null;
            }
        }
    }

    /// <summary>How a test build is compiled: as <c>nanyx run</c> compiles a program, giving its dbgs and crashes to
    /// the runtime (see <c>TestBuild.assemble</c>).</summary>
    private static Backend.WasmOptions TestOptions(bool release, string? packageRoot, bool debug, bool exportStart, IEnumerable<string> shownFiles, FSharpList<string> coveredFiles) =>
        new(false, true, release, SourceRoot(packageRoot), true, debug, crashToRuntime: true, dbgToEmbedder: true, exportStart: exportStart, component: null, componentExports: FSharpList<Tuple<string, ComponentFunction>>.Empty, yieldAtEveryWait: false, frameDrops: false, showValuesIn: ListModule.OfSeq(shownFiles), coverageIn: coveredFiles);

    /// <summary>
    /// Builds the tests <see cref="TestIn"/> runs, reporting the build's diagnostics as it does; none, with the
    /// command's exit code in <paramref name="exitCode"/>, when there is nothing to run: the build failed, or it has no
    /// tests.
    /// </summary>
    private static TestProgram? BuildTests(Shell shell, string? single, bool json, bool release, bool timings, bool filesInMemory, bool noTraces, Trace? replaying, DebugMode? debug, bool coverage, bool stdlib, LaterLints? lintsLater, out int exitCode)
    {
        exitCode = 0;
        // The package's build and the compile of the root its tests run from read each file once between them.
        using var readingOnce = SharedFiles.readingOnce();

        string name;
        string? packageRoot;
        string directory;
        FSharpList<Diagnostic> diagnostics;
        bool deferred;
        FSharpOption<CompileResult> root;
        // A source file or a test file of a package is no script: its tests run as part of its package's test build, where
        // its module is imported by its name, and only they run.
        string? onlyFile = null;
        if (!stdlib && single is not null && !IsPackagePath(shell, single) && PackageModule.fileOf(shell.FullPath(single)) is { } tested)
        {
            onlyFile = Path.GetRelativePath(tested.Value.Root, shell.FullPath(single)).Replace('\\', '/');
            single = tested.Value.Path;
        }

        if (!stdlib && single is not null && !IsPackagePath(shell, single))
        {
            if (!File.Exists(shell.FullPath(single)))
            {
                shell.Error.WriteLine($"There is no file or directory '{single}'");
                exitCode = UsageError;
                return null;
            }

            if (!TryPullScript(shell, single))
            {
                exitCode = 1;
                return null;
            }

            name = shell.DisplayPath(shell.FullPath(single));
            packageRoot = null;
            directory = Path.GetDirectoryName(shell.FullPath(single))!;
            using var progress = CompileProgress.Start(shell.Error, $"{name} tests", shell.DisplayPath, timings);
            var built = Script.testBuild(shell.Packages, progress.Listener, filesInMemory, shell.FullPath(single), SharedFiles.readText(shell.FullPath(single)));
            progress.Finish();
            if (built.IsError)
            {
                if (json)
                {
                    WriteJsonDiagnostics(shell.Out, built.ErrorValue, false, null);
                    WriteJsonSummary(shell.Out, false, 0, 0, null);
                }
                else
                {
                    PrintDiagnostics(shell, built.ErrorValue, shell.Error);
                }

                exitCode = 1;
                return null;
            }

            var (script, scriptRoot) = built.ResultValue;
            root = scriptRoot;
            diagnostics = root is null ? script.Diagnostics : root.Value.Diagnostics;
            deferred = ErrorsDeferred(root is null ? script : root.Value);
        }
        else
        {
            Package package;
            if (stdlib)
            {
                // The standard library's tests run in a package made for them (see StandardLibraryTests).
                var made = StandardLibraryTests.package(shell.Packages, single is null ? null : FSharpOption<string>.Some(shell.FullPath(single)));
                if (made.IsError)
                {
                    shell.Error.WriteLine($"error: {made.ErrorValue}");
                    exitCode = 1;
                    return null;
                }

                package = made.ResultValue;
            }
            else
            {
                // Bringing the lockfile up to date may say so on stderr, so its line is written once it is done.
                var reading = System.Diagnostics.Stopwatch.StartNew();
                if (!TryUpdateLockfile(shell, single, frozen: false, out var failed) || !TryFindPackage(shell, single, out package, out failed))
                {
                    exitCode = failed;
                    return null;
                }

                CompileProgress.Took(shell.Error, $"Read {package.Manifest.Name}'s manifest and dependencies", reading.Elapsed);
            }

            FSharpResult<PackageBuild, string> built;
            using (var checking = CompileProgress.Start(shell.Error, $"{package.Manifest.Name} ({FileCount(package)})", shell.DisplayPath, timings, "Checking", "Checked"))
            {
                if (lintsLater is not null && !json)
                {
                    (built, var lints) = PackageModule.testBuildLintingLater(shell.Packages, checking.Listener, filesInMemory, package);
                    lintsLater.Start(lints);
                }
                else
                {
                    built = PackageModule.testBuildReporting(shell.Packages, checking.Listener, filesInMemory, package);
                }
            }

            if (built.IsError)
            {
                shell.Error.WriteLine($"error: the test host can't be read: {built.ErrorValue}");
                exitCode = 1;
                return null;
            }

            name = package.Manifest.Name;
            packageRoot = package.Manifest.Root;
            directory = package.Manifest.Root;
            using var progress = CompileProgress.Start(shell.Error, $"{name} tests", shell.DisplayPath, timings);
            var build = built.ResultValue;
            root = PackageModule.testResult(build);
            progress.Finish();
            // A module's errors are reported once, though the root, which imports it, reports them too (see PackageModule.buildReporting).
            diagnostics = root is null ? build.Diagnostics : ListModule.Distinct(ListModule.Map(FuncConvert.FromFunc<Diagnostic, Diagnostic>(NyxCompiler.Diagnostics.inItsModule), ListModule.Append(build.Diagnostics, root.Value.Diagnostics)));
            deferred = ErrorsDeferred(build);
        }

        var stops = HasErrors(diagnostics) && (release || !deferred || root is { Value.Typed: null });
        if (json)
        {
            WriteJsonDiagnostics(shell.Out, WorthStoppingFor(diagnostics), !stops, packageRoot);
        }
        else
        {
            PrintDiagnostics(shell, WorthStoppingFor(diagnostics), shell.Error);
        }

        if (stops)
        {
            if (json)
            {
                WriteJsonSummary(shell.Out, false, 0, 0, null);
            }

            exitCode = 1;
            return null;
        }

        if (root is null)
        {
            if (json)
            {
                WriteJsonSummary(shell.Out, true, 0, 0, null);
            }
            else
            {
                shell.Out.WriteLine($"{name} has no tests: mark a def @test, or write a ```nanyx test block in a doc comment, to make one");
            }

            exitCode = 0;
            return null;
        }

        // As nanyx run compiles a program, without debug probes, which nothing listens to; the test build gives its dbgs
        // and crashes to the runtime itself (see TestBuild.assemble).
        // Each test's run is kept as a trace, recorded through its start function, which the build exports for it, unless
        // that is turned off, or the run is CI's, which leaves the project's files alone. A test replayed from a trace
        // (see `nanyx traces replay`) keeps none, and shows each value its project's own code binds or gives.
        // A run under the debugger keeps none either: its probes would be in the trace's code.
        // The standard library's tests leave no traces: they would be kept in its checkout.
        var traced = replaying is null && debug is null && !noTraces && !stdlib && !EnvironmentOf(shell).Any(variable => variable.Item1 == "CI" && variable.Item2 == "true");
        var shownFiles = replaying is null ? [] : OwnFiles(root.Value, packageRoot ?? shell.FullPath(single!));
        // A build that records coverage points runs each test from its exported start function, so that the runner reads
        // what a test ran from its instance however the test ended (see `WasmTester`).
        var coveredFiles = ListModule.OfSeq(coverage ? OwnFiles(root.Value, packageRoot ?? shell.FullPath(single!)) : []);
        var options = TestOptions(release, packageRoot, debug is not null, traced || replaying is not null || coverage, shownFiles, coveredFiles);
        FSharpResult<byte[], Diagnostic> assembled;
        using (var generating = CompileProgress.Start(shell.Error, $"{name} tests", shell.DisplayPath, doing: "Generating WebAssembly for", done: "Generated WebAssembly for"))
        {
            assembled = TestBuild.assemble(options, root.Value.Typed.Value);
        }

        if (assembled.IsError)
        {
            var notCompiled = ListModule.OfSeq(new[] { assembled.ErrorValue });
            if (json)
            {
                WriteJsonDiagnostics(shell.Out, notCompiled, false, packageRoot);
                WriteJsonSummary(shell.Out, false, 0, 0, null);
            }
            else
            {
                PrintDiagnostics(shell, notCompiled, shell.Error);
            }

            exitCode = 1;
            return null;
        }

        var program = new TestProgram(name, packageRoot, directory, single, onlyFile, diagnostics, root.Value, traced, coveredFiles, options, assembled.ResultValue);
        // A build that said nothing, built as a plain `nanyx test` builds it, is one the next run needn't build.
        if (diagnostics.IsEmpty && !deferred && replaying is null && debug is null && !coverage && !stdlib)
        {
            shell.Kept?.Keep("", program.Written(release));
        }

        return program;
    }

    /// <summary>"1 test", "3 tests".</summary>
    private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>A test's full name as the runner shows it and filters it (see <see cref="TestListing.fullName"/>):
    /// geometry.`adds points`, or a row's, geometry.`polish notation` [2] (see <see cref="TestListing.rowName"/>).</summary>
    private static string Shown(ListedTest test) =>
        FSharpOption<ListedRow>.get_IsSome(test.Row)
            ? TestListing.rowName(test.Module, test.Name, test.Row.Value.Number)
            : TestListing.fullName(test.Module, test.Name);

    /// <summary>
    /// The names --test runs <paramref name="test"/> by: the one the report writes, and without backticks; and for a row of
    /// a test marked <c>@test(#cases(rows))</c>, its test's too, which runs every row.
    /// </summary>
    private static IEnumerable<string> NamesOf(ListedTest test)
    {
        yield return Shown(test);
        yield return test.FullName;
        if (FSharpOption<ListedRow>.get_IsSome(test.Row))
        {
            yield return TestListing.fullName(test.Module, test.Name);
            yield return $"{test.Module}.{test.Name}";
        }
    }

    /// <summary>
    /// " (input = "42", expected = 42.0)", the values of a row of a test marked <c>@test(#cases(rows))</c>, after its
    /// name; nothing after any other test's.
    /// </summary>
    private static string Values(ListedTest test) => FSharpOption<ListedRow>.get_IsSome(test.Row) ? $" {test.Row.Value.Values}" : "";

    /// <summary>The environment variables a test marked <c>@test(#io)</c> sees: the shell's.</summary>
    private static FSharpList<Tuple<string, string>> EnvironmentOf(Shell shell) =>
        shell.Io is ProgramIo.Redirected redirected
            ? redirected.variables
            : ListModule.OfSeq(Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().Select(entry => Tuple.Create((string)entry.Key, (string?)entry.Value ?? "")));

    /// <summary>" (io)" after the name of a test marked <c>@test(#io)</c>, which ran with the console host's real
    /// contexts; nothing after any other's.</summary>
    private static string Io(ListedTest test) => test.Io ? " (io)" : "";

    /// <summary>" (crashes)" after the name of a test marked <c>@test(#crashes)</c> that passed, by crashing as it
    /// expected (#3078); nothing after any other's.</summary>
    private static string Crashes(TestRun run) => run.Outcome.IsPassed && FSharpOption<Nanyx.Runtime.ExpectedCrash>.get_IsSome(run.Test.Crashes) ? " (crashes)" : "";

    /// <summary>
    /// Writes how <paramref name="run"/> ended to <paramref name="writer"/>: PASS and its name, or FAIL, its name and
    /// where it is written, then why it failed, and what it printed, each <c>dbg</c> it reached among it, indented under
    /// it. A passing test's output is dropped, but with <paramref name="showOutput"/> (#2103).
    /// </summary>
    private static void Report(TextWriter writer, TestRun run, bool showOutput)
    {
        if (run.Outcome.IsPassed)
        {
            writer.WriteLine($"PASS {Shown(run.Test)}{Values(run.Test)}{Io(run.Test)}{Crashes(run)}");
            if (showOutput && run.Output.Length > 0)
            {
                writer.WriteLine("  Output:");
                WriteIndented(writer, run.Output, "    ");
            }

            return;
        }

        writer.WriteLine($"FAIL {Shown(run.Test)}{Values(run.Test)}{Io(run.Test)}  {run.Test.File}:{run.Test.Line}:{run.Test.Column}");
        var why = new StringWriter();
        if (run.Outcome is TestOutcome.CrashedOtherwise expectedOther)
        {
            why.WriteLine($"It was expected to crash with a message that contains \"{expectedOther.expected}\", and crashed with another:");
        }

        why.Write(CrashPlace(run));
        why.Write(run.Errors);
        switch (run.Outcome)
        {
            case TestOutcome.TimedOut timedOut:
                why.WriteLine($"It ran for longer than {timedOut.Item.TotalSeconds:0.###} seconds, and was stopped: give it longer with --timeout");
                break;
            case TestOutcome.Failed failed:
                ReportRunError(failed.Item, why);
                break;
            case var outcome when outcome.IsDidNotCrash:
                why.WriteLine("It finished, and was expected to crash");
                break;
            case TestOutcome.CrashedOtherwise otherwise:
                ReportRunError(otherwise.error, why);
                break;
        }

        WriteIndented(writer, why.ToString(), "  ");
        if (run.Output.Length > 0)
        {
            writer.WriteLine("  Output:");
            WriteIndented(writer, run.Output, "    ");
        }
    }

    /// <summary>
    /// Where the program's code that <paramref name="run"/> crashed in is, <c>src/geometry.nyx:14:5: </c>, to start what
    /// it wrote with, as a crash's report gives it (#2950); nothing for a run that didn't crash with a place, or one whose
    /// message starts with a place already, as an <c>assert</c>'s does, and a deferred error's, which names where the
    /// error is, though its trap may be in code inlined where it was called.
    /// </summary>
    private static string CrashPlace(TestRun run)
    {
        var crashed = run.Outcome switch
        {
            TestOutcome.Failed { Item: RunError.Crashed crash } => crash,
            TestOutcome.CrashedOtherwise { error: RunError.Crashed crash } => crash,
            _ => null
        };
        if (crashed is { place: { } place } && FSharpOption<Tuple<string, int, int>>.get_IsSome(place) && !StartsWithPlace.IsMatch(run.Errors))
        {
            var (file, line, column) = place.Value;
            return column > 0 ? $"{file}:{line}:{column}: " : $"{file}:{line}: ";
        }

        return "";
    }

    /// <summary>A message that starts with a place, <c>src/geometry.nyx:14:5: </c>.</summary>
    private static readonly Regex StartsWithPlace = new(@"^[^\s:]*(:\d+){1,2}: ");

    /// <summary>
    /// What <c>nanyx run</c> does with the file <paramref name="path"/>, which has tests and no program: a test file of a
    /// package, or a script with no statements and no <c>@entry</c>. It runs the tests, as <c>nanyx test</c> on the file
    /// does, or refuses <paramref name="programOption"/>, an option given that only a program takes.
    /// </summary>
    internal static int RunTestsOf(Shell shell, string path, string? programOption, bool timings, bool filesInMemory)
    {
        // In the compile server, a `run` that runs tests has no program to give the client: what it writes is sent.
        shell.HandOff?.Settle();
        if (programOption is not null)
        {
            var instead = programOption == "--debug" ? $": debug its tests with `nanyx test --debug {path}`" : "";
            shell.Error.WriteLine($"error: {path} has no program, only tests, which `run` runs as `nanyx test` does: {programOption} is for a program{instead}.");
            return UsageError;
        }

        return TestIn(shell, [path], timings: timings, filesInMemory: filesInMemory);
    }

    /// <summary>The first option given to <c>nanyx run</c> that only a program takes, as it is written, or null.</summary>
    internal static string? ProgramOption(string[] programArguments, MemoryCheck memoryCheck, string? profile, string? dbgTo, bool showValues, DebugMode? debug, RecordMode? record, string? host, bool yieldAtEveryWait, bool inlineCalls, string[] allowedDirectories) =>
        programArguments.Length > 0 ? "a program's argument"
        : memoryCheck == MemoryCheck.Report ? "--memory"
        : memoryCheck == MemoryCheck.Check ? "--check-memory"
        : profile is not null ? "--profile"
        : dbgTo is not null ? "--dbg-to"
        : showValues ? "--show-values"
        : debug is not null ? "--debug"
        : record?.Replay is not null ? "--replay"
        : record is not null ? "--record"
        : host is not null ? "--host"
        : yieldAtEveryWait ? "--yield-at-every-wait"
        : !inlineCalls ? "--no-inline"
        : allowedDirectories.Length > 0 ? "--allow-dir"
        : null;

    /// <summary>Whether the script compiled to <paramref name="result"/> has tests and no program to run.</summary>
    internal static bool HasOnlyTests(CompileResult result) =>
        result.Typed is { } typed && LiveMode.entryOf(typed.Value) is null && !typed.Value.Tests.IsEmpty;

    /// <summary>
    /// What <c>nanyx run</c> says of the script <paramref name="path"/>, compiled to <paramref name="result"/> without
    /// errors, when it has neither a program nor tests; null when it has one of them. A script with a def <c>main</c>
    /// is told to mark it <c>@entry</c> first.
    /// </summary>
    internal static string? NothingToRun(string path, CompileResult result)
    {
        if (result.Typed is not { } typed || HasErrors(result.Diagnostics) || LiveMode.entryOf(typed.Value) is not null || !typed.Value.Tests.IsEmpty)
        {
            return null;
        }

        var ways = typed.Value.Types.ContainsKey("main")
            ? "mark its def main @entry, write statements at its top level, or mark a def @test"
            : "mark a def @entry, write statements at its top level, or mark a def @test";
        return $"{path} has nothing to run: {ways}";
    }

    /// <summary>Writes each line of <paramref name="text"/> to <paramref name="writer"/>, after <paramref name="indent"/>.</summary>
    private static void WriteIndented(TextWriter writer, string text, string indent)
    {
        foreach (var line in text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
        {
            if (line.Length > 0)
            {
                writer.WriteLine(indent + line);
            }
        }
    }
}
