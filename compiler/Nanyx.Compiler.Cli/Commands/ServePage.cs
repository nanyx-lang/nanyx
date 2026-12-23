using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;

/// <summary>
/// <c>nanyx run</c> for a package whose host runs its program in a web page, as the browser host does
/// (<see cref="Host.RunsInPage"/>): the program is built as <c>nanyx build</c> builds it, and the directory it was
/// written to is served, until Ctrl+C, and built again when a source file changes, for the page to reload, its app
/// keeping its model. Each build is a development build, with the shape hashes the page compares the model's type by. A
/// change to a file of the package's <c>static</c> directory is copied beside the page, which restyles itself when it is
/// a stylesheet, and reloads otherwise. The page asks it to replay its app from the start, and tells it what each reload
/// did, which it prints.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// Builds the package <paramref name="package"/>, which <paramref name="path"/> names (none for the shell's
    /// directory's) and whose host <paramref name="host"/> chooses if it names one, into its <c>out</c> directory, and
    /// serves that on its host's port (see <c>SiteServer</c>), building it again each time one of its source files or its
    /// manifest changes, or a local dependency's (see <see cref="SourceWatcher"/>). A build that fails is said, and the last one that didn't is served on. With
    /// <paramref name="refused"/>, an option that changes how a program runs, which a page's program can't have, it
    /// builds nothing and says why. With <paramref name="record"/>'s <c>Replay</c>, a saved timeline of the app (see
    /// <c>SavedTimelines</c>), the page opens it: it replays the timeline's messages from the first model and pauses at its last
    /// step. A timeline saved by a build whose model's or messages' types differ from this one's is refused (NYX0320), or,
    /// with <c>Live</c>, read as this build's types are, going on live where the code diverges.
    /// </summary>
    private static int ServePage(Shell shell, Package package, string[] path, string? host, string? refused, RecordMode? record = null)
    {
        if (refused is not null)
        {
            shell.Error.WriteLine($"error: {refused} changes how nanyx runs a program, and {package.Manifest.Name}'s runs in a web page under {package.Host.Value.Package}, which nanyx only serves: leave it out.");
            return UsageError;
        }

        if (BuildIn(shell, null, false, path, host: host, core: true, development: true) is var first and not 0)
        {
            return first;
        }

        var root = package.Manifest.Root;
        var output = Path.Combine(root, "out");
        string? opened = null;
        if (record?.Replay is { } replay)
        {
            if (OpenTimeline(shell, replay, output, record.Live) is not { } text)
            {
                return 1;
            }

            opened = text;
        }

        var build = 1;
        var replays = 0;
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

        using var watcher = new SourceWatcher(WatchedRoots(shell, package), staticFiles: true);
        var staticFiles = Path.Combine(root, HostPackages.staticDirectory) + Path.DirectorySeparatorChar;
        var rebuilding = Task.Run(() =>
        {
            while (watcher.NextChange(stopping.Token) is { } changed)
            {
                // A static file is copied beside the page, with no build: a stylesheet restyles the page where it is, and
                // any other file reloads it.
                if (changed.StartsWith(staticFiles, StringComparison.OrdinalIgnoreCase))
                {
                    HostPackages.writeStatic(root, output);
                    var name = Path.GetRelativePath(staticFiles, changed);
                    if (Path.GetExtension(changed).Equals(".css", StringComparison.OrdinalIgnoreCase))
                    {
                        Report($"Copied {name}: the page restyles.");
                    }
                    else
                    {
                        Interlocked.Increment(ref build);
                        Report($"Copied {name}: the page reloads.");
                    }

                    continue;
                }

                // What the build says is said in one piece, between what the server says.
                var said = new StringWriter();
                var built = BuildIn(shell with { Out = said, Error = said }, null, false, path, host: host, core: true, development: true);
                if (said.ToString().TrimEnd() is { Length: > 0 } text)
                {
                    Report(text);
                }

                if (built == 0)
                {
                    // A timeline the new build's types no longer fit isn't opened again, unless it is read as they are.
                    if (opened is not null && record is { Live: false } && SavedTimelines.read(opened) is { IsOk: true } read
                        && !read.ResultValue.SequenceEqual(SavedTimelines.shapesIn(output)))
                    {
                        Volatile.Write(ref opened, null);
                        Report("The build changed the app's types, so a page opened now starts from the first model, not from the timeline.");
                    }

                    Interlocked.Increment(ref build);
                    Report("Built again: the page reloads.");
                }
                else
                {
                    Report("The build failed, so the page keeps the last one.");
                }

                // A local dependency the manifest names since is watched too.
                if (TryFindPackage(shell with { Out = TextWriter.Null, Error = TextWriter.Null }, path.FirstOrDefault(), host, out var rebuilt, out _))
                {
                    watcher.Watch(WatchedRoots(shell, rebuilt));
                }
            }
        });

        try
        {
            // Asked to replay from the start, the page reloads too, replaying its app's messages.
            var development = new SiteServer.Development(
                FuncConvert.FromFunc(() => Volatile.Read(ref build)),
                FuncConvert.FromFunc(() => Volatile.Read(ref replays)),
                FuncConvert.FromAction(() =>
                {
                    Interlocked.Increment(ref replays);
                    Report("Replaying from the start: the page reloads.");
                }),
                FuncConvert.FromAction<string>(line => Report($"[reload] {line}")),
                FuncConvert.FromFunc(() => Volatile.Read(ref opened) is { } text ? FSharpOption<string>.Some(text) : FSharpOption<string>.None));
            var outcome = SiteServer.serve(
                output,
                HostSettings.port(package.Host, package.Manifest.Host),
                development,
                stopping.Token,
                FuncConvert.FromAction<string>(address => Report(opened is null
                    ? $"Serving {address} (Ctrl+C to stop): the page reloads when a source file changes"
                    : $"Serving {address} (Ctrl+C to stop): open it to see the timeline, paused at its last step")));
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
    /// The text of the saved timeline at <paramref name="file"/>, checked to be one, saved by a build whose model's and
    /// messages' types are those of the build in <paramref name="output"/>, unless <paramref name="live"/>; or none,
    /// having said why it can't be opened (NYX0322, NYX0320).
    /// </summary>
    private static string? OpenTimeline(Shell shell, string file, string output, bool live)
    {
        string? Refuse(DiagnosticCode code, string message)
        {
            PrintDiagnostics(shell, ListModule.Singleton(Diagnostics.general(code, message)), shell.Error);
            return null;
        }

        var full = shell.FullPath(file);
        if (!File.Exists(full))
        {
            return Refuse(DiagnosticCodes.UnreadableRecording, $"there is no timeline at {shell.DisplayPath(full)}");
        }

        var text = File.ReadAllText(full);
        var read = SavedTimelines.read(text);
        if (read.IsError)
        {
            return Refuse(DiagnosticCodes.UnreadableRecording, $"{shell.DisplayPath(full)} can't be opened: {read.ErrorValue}");
        }

        if (!live && !read.ResultValue.SequenceEqual(SavedTimelines.shapesIn(output)))
        {
            return Refuse(
                DiagnosticCodes.RecordingOfAnotherProgram,
                "the timeline was saved by a build whose model's or messages' types differ from this one's: give --live to read them as this build's types are");
        }

        return text;
    }
}
