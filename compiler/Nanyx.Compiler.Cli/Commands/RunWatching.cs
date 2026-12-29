using System.Diagnostics;
using Nanyx.Runtime;
using NyxCompiler;

/// <summary>
/// <c>nanyx run --watch</c> and <c>nanyx test --watch</c>: a run, and then another in the same process each time the
/// program's code changes, as the browser host's serving builds again (see <see cref="SourceWatcher"/>). The process
/// stays warm, so a run after the first is spared the start of a new one.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// Runs <paramref name="runOnce"/>, a run of the script, file or package <paramref name="path"/> names (none for the
    /// shell's directory's package), and again each time a source file or a manifest of it, or of a local dependency of
    /// it, changes (see <see cref="SourceWatcher.NextChange"/>), until Ctrl+C or the shell's Stop: a run still going then
    /// is stopped first, but for a served program, which is reloaded: the new build is swapped in under its listener (see
    /// <see cref="ReloadServer"/>). A line on stderr says what started each run, and how it ended and how long it took. A run sees
    /// the end of its input at once. A program that runs once, and that a recording can hold, is recorded as it runs, and
    /// the run after it is answered from that recording, going on live where the changed code diverges from it (see
    /// <see cref="RunReplayingLast"/>), unless <paramref name="replaysInputs"/> is false, `--no-replay`, when each run
    /// starts afresh. <paramref name="onRun"/> is given each run's number as it starts and as it ends, with whether it has, for the tests.
    /// </summary>
    /// <summary>
    /// The process's shell, for <c>--watch</c>, which compiles the same program again and again: what inlining makes of
    /// each function and its emitted text are kept from one run to the next (see <c>InlineCache</c> and <c>EmitCache</c>),
    /// and the tests' engine and each test build compiled for it (see <c>WasmTester.keepModules</c>).
    /// </summary>
    private static Shell ProcessCaching()
    {
        Transpiler.Wasm.CodeGen.cacheBetweenBuilds();
        Nanyx.Runtime.WasmTester.keepModules = true;
        return Shell.Process;
    }

    internal static int RunWatching(Shell shell, string[] path, string? host, Func<Shell, int> runOnce, Action<int, bool>? onRun = null, bool replaysInputs = true)
    {
        if (!TrySinglePath(shell, path.Take(1).ToArray(), out var single))
        {
            return UsageError;
        }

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

        try
        {
            using var watcher = new SourceWatcher(WatchedRoots(shell, single, host));
            // A served program, while it serves, is reloaded in place of being stopped (see `ReloadServer`).
            var reloads = new ServedReloads();
            // A program that runs once is answered, each run, from the last run's recording.
            var replays = replaysInputs ? new WatchedReplays() : null;

            CancellationTokenSource? run = null;
            Task<int>? running = null;
            var cause = "started";
            // The files seen to change since a run last found its package (see `PackageModule.findIn`), which a run
            // then finds by looking at them alone; null while they aren't all known, as before the first run.
            List<string>? changedSince = null;
            try
            {
                for (var number = 1; ; number++)
                {
                    shell.Error.WriteLine($"[watch] Run {number}: {cause} (Ctrl+C to stop)");
                    var changes = changedSince is null ? null : new PackageModulesModule.ChangedFiles(Microsoft.FSharp.Collections.ListModule.OfSeq(changedSince));
                    using var changedOnly = changes is null ? null : PackageModulesModule.changedOnly(changes);
                    // The process's own input is the watch's, which a run would compete for.
                    var io = own ? ProgramIo.WithoutInput : shell.Io;
                    var timer = Stopwatch.StartNew();

                    onRun?.Invoke(number, false);
                    var reloaded = running is { IsCompleted: false } && reloads.Serving is not null;
                    if (reloaded)
                    {
                        // The server goes on serving: this run builds the program and swaps the build in.
                        var built = runOnce(shell with { Io = io, Stop = run!.Token, Reloads = reloads });
                        shell.Error.WriteLine(built == 0
                            ? $"[watch] Run {number} reloaded the server in {Took(timer)}: new requests go to the new build"
                            : $"[watch] Run {number} failed in {Took(timer)}: the last build that compiled goes on serving");
                        onRun?.Invoke(number, true);
                    }
                    else
                    {
                        run?.Dispose();
                        run = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                        var runShell = shell with { Io = io, Stop = run.Token, Reloads = reloads, Replays = replays };
                        running = Task.Run(() => runOnce(runShell));
                    }

                    var changing = Task.Run(() => watcher.NextChange(stopping.Token));
                    var changedFirst = Task.WaitAny(running!, changing) == 1;
                    // A server, while it serves, waits for the next change to be reloaded; anything else is stopped.
                    if (changedFirst && (changing.Result is null || reloads.Serving is null))
                    {
                        run!.Cancel();
                    }

                    if (running!.IsCompleted || run!.IsCancellationRequested)
                    {
                        var exitCode = running.Result;
                        shell.Error.WriteLine(run!.IsCancellationRequested
                            ? $"[watch] Run {number} stopped after {Took(timer)}"
                            : $"[watch] Run {number} ended in {Took(timer)}, with exit code {exitCode}: waiting for a change");
                        if (!reloaded)
                        {
                            onRun?.Invoke(number, true);
                        }

                        // A run that ended by itself leaves the command idle, and the collector works then: in a process
                        // of the command's own, since a collection stops the whole process, and the tests' runs much
                        // else. A run a change stopped has the next behind it.
                        if (own && !changedFirst)
                        {
                            CollectedBetweenRuns.Ended();
                        }
                    }

                    watcher.Watch(WatchedRoots(shell, single, host));
                    if (changing.Result is not { } changed)
                    {
                        return 0;
                    }

                    cause = $"{shell.DisplayPath(changed)} changed";
                    // Finding the roots found the package afresh, where this run was told of no changes; one that was
                    // told of them has them once it has found a package by them.
                    var unseen = changes is { Seen: false } ? changedSince! : [];
                    changedSince = watcher.TakeChanged() is { } heard ? [.. unseen, .. heard] : null;
                }
            }
            finally
            {

                run?.Cancel();
                running?.Wait();
                run?.Dispose();
            }
        }
        finally
        {
            if (own)
            {
                Console.CancelKeyPress -= interrupted;
            }
        }
    }

    /// <summary>How long <paramref name="timer"/> has run, as a watch's lines say it: <c>0.31 s</c>.</summary>
    private static string Took(Stopwatch timer) => $"{timer.Elapsed.TotalSeconds:0.00} s";

    /// <summary>
    /// The usage error for <c>--watch</c> given with the first of <paramref name="options"/> that is given, each an option
    /// and its name, which runs once and can't be watched; null when none is.
    /// </summary>
    private static int? Unwatched(Shell shell, params (bool Given, string Name)[] options)
    {
        if (options.FirstOrDefault(option => option.Given) is not { Given: true, Name: var name })
        {
            return null;
        }

        shell.Error.WriteLine($"error: --watch runs again on each change, which can't be done with {name}: give one or the other.");
        return UsageError;
    }

    /// <summary>
    /// The directories whose code a run of what <paramref name="single"/> names is built from (none for the shell's
    /// directory's package), under the host <paramref name="host"/> if it names one: a package's, and its local
    /// dependencies' (see <see cref="WatchedRoots(Shell, Package)"/>); for a file of a package, that package's; and for
    /// a script, its directory. What can't be found is left out, to be watched once it can be.
    /// </summary>
    private static IEnumerable<string> WatchedRoots(Shell shell, string? single, string? host)
    {
        if (single is not null && !IsPackagePath(shell, single))
        {
            var file = shell.FullPath(single);
            if (PackageModule.fileOf(file) is not { } manifest)
            {
                return [Path.GetDirectoryName(file)!];
            }

            single = manifest.Value.Root;
        }

        // What finding it says is the run's to say.
        var quiet = shell with { Out = TextWriter.Null, Error = TextWriter.Null };
        if (TryFindPackage(quiet, single, host, out var package, out _))
        {
            return WatchedRoots(shell, package);
        }

        return TryFindManifest(quiet, single, out var manifestPath, out _) ? [Path.GetDirectoryName(manifestPath)!] : [];
    }

    /// <summary>
    /// The directories of <paramref name="package"/> and of each package it depends on, however deep, that isn't in the
    /// package cache: those found by their path.
    /// </summary>
    private static IEnumerable<string> WatchedRoots(Shell shell, Package package)
    {
        var cache = Path.TrimEndingDirectorySeparator(Path.GetFullPath(shell.Packages.Cache)) + Path.DirectorySeparatorChar;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(Package each)
        {
            var root = Path.GetFullPath(each.Manifest.Root);
            if (root.StartsWith(cache, StringComparison.OrdinalIgnoreCase) || !found.Add(root))
            {
                return;
            }

            foreach (var dependency in each.Dependencies)
            {
                Add(dependency);
            }
        }

        Add(package);
        return found;
    }
}
