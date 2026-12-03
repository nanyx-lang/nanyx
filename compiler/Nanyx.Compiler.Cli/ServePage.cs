using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;

/// <summary>
/// <c>nanyx run</c> for a package whose host runs its program in a web page, as the browser host does
/// (<see cref="Host.RunsInPage"/>): the program is built as <c>nanyx build</c> builds it, and the directory it was
/// written to is served, until Ctrl+C, and built again when a source file changes, for the page to reload.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// Builds the package <paramref name="package"/>, which <paramref name="path"/> names (none for the shell's
    /// directory's) and whose host <paramref name="host"/> chooses if it names one, into its <c>out</c> directory, and
    /// serves that on its host's port (see <c>SiteServer</c>), building it again each time one of its source files or its
    /// manifest changes. A build that fails is said, and the last one that didn't is served on. With
    /// <paramref name="refused"/>, an option that changes how a program runs, which a page's program can't have, it
    /// builds nothing and says why.
    /// </summary>
    private static int ServePage(Shell shell, Package package, string[] path, string? host, string? refused)
    {
        if (refused is not null)
        {
            shell.Error.WriteLine($"error: {refused} changes how nanyx runs a program, and {package.Manifest.Name}'s runs in a web page under {package.Host.Value.Package}, which nanyx only serves: leave it out.");
            return UsageError;
        }

        if (BuildIn(shell, null, false, path, host: host, core: true) is var first and not 0)
        {
            return first;
        }

        var root = package.Manifest.Root;
        var output = Path.Combine(root, "out");
        var build = 1;
        var gate = new object();
        void Report(string line)
        {
            lock (gate)
            {
                shell.Error.WriteLine(line);
            }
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

        using var changed = new SemaphoreSlim(0);
        using var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true };
        void Changed(object _, FileSystemEventArgs change)
        {
            if (IsPageSource(root, change.FullPath))
            {
                changed.Release();
            }
        }

        watcher.Changed += Changed;
        watcher.Created += Changed;
        watcher.Deleted += Changed;
        watcher.Renamed += (sender, renamed) => Changed(sender, renamed);
        watcher.EnableRaisingEvents = true;
        var rebuilding = Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    changed.Wait(stopping.Token);
                    // An editor's save is often more than one write: build once they have all been made.
                    if (stopping.Token.WaitHandle.WaitOne(200))
                    {
                        return;
                    }

                    while (changed.Wait(0))
                    {
                    }

                    // What the build says is said in one piece, between what the server says.
                    var said = new StringWriter();
                    var built = BuildIn(shell with { Out = said, Error = said }, null, false, path, host: host, core: true);
                    if (said.ToString().TrimEnd() is { Length: > 0 } text)
                    {
                        Report(text);
                    }

                    if (built == 0)
                    {
                        Interlocked.Increment(ref build);
                        Report("Built again: the page reloads.");
                    }
                    else
                    {
                        Report("The build failed, so the page keeps the last one.");
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });

        try
        {
            var outcome = SiteServer.serve(
                output,
                HostSettings.port(package.Host, package.Manifest.Host),
                FuncConvert.FromFunc(() => Volatile.Read(ref build)),
                stopping.Token,
                FuncConvert.FromAction<string>(address => Report($"Serving {address} (Ctrl+C to stop): the page reloads when a source file changes")));
            return outcome.IsOk ? 0 : ReportRunError(outcome.ErrorValue, shell.Error);
        }
        finally
        {
            stopping.Cancel();
            rebuilding.Wait();
            if (own)
            {
                Console.CancelKeyPress -= interrupted;
            }
        }
    }

    /// <summary>
    /// Whether a change to <paramref name="file"/> in the package at <paramref name="root"/> means building it again: a
    /// source file or a manifest, but none of what a build writes, in <c>out</c> and <c>.nanyx</c>.
    /// </summary>
    private static bool IsPageSource(string root, string file)
    {
        var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        var extension = Path.GetExtension(file);
        return !relative.StartsWith("out/", StringComparison.Ordinal)
            && !relative.StartsWith(".nanyx/", StringComparison.Ordinal)
            && (extension == ".nyx" || extension == ManifestModule.extension);
    }
}
