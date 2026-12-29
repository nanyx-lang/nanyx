using NyxCompiler;

/// <summary>
/// Watches the directories of a program's code for a change to a source file or a manifest, for <c>nanyx run</c> to
/// build it again: the browser host's serving (see <c>ServePage</c>) and <c>nanyx run --watch</c> and
/// <c>nanyx test --watch</c> (see <c>RunWatching</c>). What a build writes, in a directory's <c>out</c> and
/// <c>.nanyx</c>, is no change, and nor is a file whose text is what it was when it last changed: a save is often more
/// than one write, and the events of one can come far apart.
/// </summary>
internal sealed class SourceWatcher : IDisposable
{
    /// <summary>How long writes must have stopped for before a change is given: an editor's save is often more than one write.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(40);

    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _changed = new(0);
    private readonly object _gate = new();
    /// <summary>The files that changed since the last change given, in the order they did.</summary>
    private readonly List<string> _pending = [];
    /// <summary>The text of each file a change was given for, as it was then, or null for one that was gone.</summary>
    private readonly Dictionary<string, string?> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The files whose text changed in the changes given since <see cref="TakeChanged"/> last took them.</summary>
    private readonly List<string> _given = [];
    /// <summary>Whether a watcher has failed to tell of a change, so that what changed isn't known.</summary>
    private bool _missed;

    /// <summary>Whether a change to a file in a watched directory's <c>static</c> directory is one too (see <see cref="IsSource"/>).</summary>
    private readonly bool _staticFiles;

    /// <summary>
    /// Watches <paramref name="directories"/>, for a source file or a manifest, and, with <paramref name="staticFiles"/>, any
    /// file of a package's <c>static</c> directory, which the browser host's serving copies beside the page.
    /// </summary>
    public SourceWatcher(IEnumerable<string> directories, bool staticFiles = false)
    {
        _staticFiles = staticFiles;
        Watch(directories);
    }

    /// <summary>Watches each of <paramref name="directories"/>, and what is under it, that isn't watched already.</summary>
    public void Watch(IEnumerable<string> directories)
    {
        lock (_gate)
        {
            foreach (var directory in directories.Select(Path.GetFullPath).Where(Directory.Exists))
            {
                if (_watchers.ContainsKey(directory))
                {
                    continue;
                }

                var watcher = new FileSystemWatcher(directory) { IncludeSubdirectories = true };
                void Changed(object _, FileSystemEventArgs change)
                {
                    if (IsSource(directory, change.FullPath, _staticFiles))
                    {
                        lock (_gate)
                        {
                            _pending.Add(change.FullPath);
                        }

                        _changed.Release();
                    }
                }

                watcher.Changed += Changed;
                watcher.Created += Changed;
                watcher.Deleted += Changed;
                watcher.Renamed += (sender, renamed) => Changed(sender, renamed);
                // A watcher that loses changes, as one whose buffer fills does, has told of fewer than there were.
                watcher.Error += (_, _) =>
                {
                    lock (_gate)
                    {
                        _missed = true;
                    }
                };
                watcher.EnableRaisingEvents = true;
                // What changed under it before now went unheard.
                _missed = _watchers.Count > 0 || _missed;
                _watchers[directory] = watcher;
            }
        }
    }

    /// <summary>
    /// Waits for a change, and then for writes to stop for <see cref="Quiet"/>, and gives the full path of the first file
    /// whose text it changed; <c>null</c> once <paramref name="stop"/> is cancelled.
    /// </summary>
    public string? NextChange(CancellationToken stop)
    {
        while (true)
        {
            try
            {
                _changed.Wait(stop);
                while (_changed.Wait(Quiet, stop))
                {
                }
            }
            catch (OperationCanceledException)
            {
                return null;
            }

            lock (_gate)
            {
                string? first = null;
                foreach (var file in _pending.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var text = TextOf(file);
                    if (!_known.TryGetValue(file, out var known) || known != text)
                    {
                        _known[file] = text;
                        _given.Add(file);
                        first ??= file;
                    }
                }

                _pending.Clear();
                if (first is not null)
                {
                    return first;
                }
            }
        }
    }

    /// <summary>
    /// The full path of every file whose text changed in the changes <see cref="NextChange"/> has given since this was
    /// last asked, and of those it has heard of and not yet given; or null when a watcher lost changes, or a directory
    /// has come to be watched since, so that the files that changed are not all known.
    /// </summary>
    public IReadOnlyList<string>? TakeChanged()
    {
        lock (_gate)
        {
            var taken = _missed ? null : _given.Concat(_pending).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _given.Clear();
            _missed = false;
            return taken;
        }
    }

    /// <summary>
    /// The text of <paramref name="file"/>, or null when it is gone or can't be read. It is read letting others write and
    /// delete it meanwhile: an editor saving it again, or a build writing it, mustn't find it held.
    /// </summary>
    private static string? TextOf(string file)
    {
        try
        {
            return SharedFiles.readText(file);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a change to <paramref name="file"/> under the watched directory <paramref name="root"/> means building
    /// again: a source file or a manifest, but none of what a build writes, in <c>out</c> and <c>.nanyx</c>; and, with
    /// <paramref name="staticFiles"/>, any file of its <c>static</c> directory.
    /// </summary>
    internal static bool IsSource(string root, string file, bool staticFiles)
    {
        var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        var extension = Path.GetExtension(file);
        return !relative.StartsWith("out/", StringComparison.Ordinal)
            && !relative.StartsWith(".nanyx/", StringComparison.Ordinal)
            && (extension == ".nyx" || extension == ManifestModule.extension
                || (staticFiles && relative.StartsWith(HostPackages.staticDirectory + "/", StringComparison.Ordinal)));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var watcher in _watchers.Values)
            {
                watcher.Dispose();
            }

            _watchers.Clear();
        }

        // The semaphore is left to the collector: a watcher's event already raised may still release it.
    }
}
