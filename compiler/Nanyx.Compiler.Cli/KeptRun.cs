using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using NyxCompiler;

/// <summary>
/// What a plain <c>nanyx run</c>, <c>test</c>, <c>check</c> or <c>build</c> made, kept in the package cache's
/// <c>.runs</c> with everything its build read, so that the next one, if all of that reads the same, uses what was
/// kept and compiles nothing: a run its program, a test run its test build, and a check or a build what it wrote to
/// standard output. One is made as the command starts (see <see cref="For"/>), told of each file the build reads until
/// it is kept or disposed, and written once the command has what it keeps (see <see cref="Keep"/>); the next command
/// looks for it first (see <see cref="TryLoad"/>). Only a build that said nothing is kept: a warning would not be said
/// again.
/// </summary>
internal sealed class KeptRun : IDisposable
{
    /// <summary>What a kept run's file starts with: a file of another layout is not read.</summary>
    private const string Format = "nanyx kept run 2";

    /// <summary>How many kept runs the cache holds before the older half is deleted.</summary>
    private const int Most = 256;

    /// <summary>How long before the build started a file it didn't read must have been written, for the text it has
    /// now to be taken as the text it had then: file systems' clocks are coarse.</summary>
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(2);

    private readonly string _file;
    private readonly string _key;
    private readonly string _above;
    private readonly bool _named;
    private readonly Func<IEnumerable<string>> _roots;
    private readonly DateTime _started = DateTime.UtcNow;
    /// <summary>Each file the build read, by full path, with the hash of its text (see <see cref="HashOf"/>): the empty
    /// string for one that wasn't there.</summary>
    private readonly ConcurrentDictionary<string, string> _read = new(StringComparer.Ordinal);
    /// <summary>The directories whose every file counts, by full path, with whether the build read them, as a
    /// package's static files, or wrote them, as its <c>out</c>.</summary>
    private readonly ConcurrentDictionary<string, bool> _trees = new(StringComparer.Ordinal);
    private readonly IDisposable _recording;
    private volatile bool _dropped;
    private volatile bool _done;

    private KeptRun(string file, string key, string above, bool named, Func<IEnumerable<string>> roots)
    {
        _file = file;
        _key = key;
        _above = above;
        _named = named;
        _roots = roots;
        _recording = SharedFiles.recording(Microsoft.FSharp.Core.FuncConvert.FromAction<string, Microsoft.FSharp.Core.FSharpOption<string>>(Read));
    }

    /// <summary>
    /// Starts keeping what <c>nanyx</c> <paramref name="command"/> makes of <paramref name="path"/>, what it was given,
    /// in <paramref name="shell"/>, with <paramref name="options"/>, the options that change what is made, as one
    /// string. <paramref name="roots"/> gives, once the build is done, the directories of the packages it was built
    /// from, whose every source file and manifest counts (none for a script that is no package's file).
    /// </summary>
    public static KeptRun For(Shell shell, string command, string[] path, string options, Func<IEnumerable<string>> roots)
    {
        var key = KeyOf(shell, command, path, options);
        return new KeptRun(FileOf(shell, key), key, ManifestsAbove(StartOf(shell, path)), named: IsPackage(shell, path), roots);
    }

    /// <summary>The build is not to be kept: it said something, or isn't a program that runs once.</summary>
    public void Drop() => _dropped = true;

    /// <summary>Every file under <paramref name="directory"/> counts too, as it is when the build is kept: files the
    /// build copied without reading their text, as a package's static files.</summary>
    public void Reads(string directory) => _trees.TryAdd(Path.GetFullPath(directory), false);

    /// <summary>The build wrote <paramref name="directory"/>, which must hold what it holds when the build is kept
    /// for the build to be left out.</summary>
    public void Wrote(string directory) => _trees[Path.GetFullPath(directory)] = true;

    public void Dispose()
    {
        _done = true;
        _recording.Dispose();
    }

    private void Read(string path, Microsoft.FSharp.Core.FSharpOption<string> text)
    {
        // A thread the build left running reads for itself, not for the build.
        if (_done)
        {
            return;
        }

        var hash = text is null ? "" : HashOf(text.Value);
        // A file that read two ways in one build has no one text to keep the build by.
        if (_read.GetOrAdd(Path.GetFullPath(path), hash) != hash)
        {
            _dropped = true;
        }
    }

    /// <summary>
    /// Keeps <paramref name="made"/>, what the command made, for a run the program built, whose arguments start with
    /// <paramref name="name"/>, unless the build was dropped, or a file it should count can't be: one of its
    /// packages' files that it didn't read and that changed as it ran. Failing to write it is no error: the next
    /// command builds again.
    /// </summary>
    public void Keep(string name, byte[] made)
    {
        if (_done)
        {
            return;
        }

        _done = true;
        if (_dropped)
        {
            return;
        }

        try
        {
            var roots = new List<(string Root, string Names)>();
            foreach (var root in _roots().Select(Path.GetFullPath).Order(StringComparer.Ordinal))
            {
                var files = SourcesIn(root);
                roots.Add((root, NamesOf(root, files)));
                foreach (var file in files.Where(file => !_read.ContainsKey(file)))
                {
                    if (File.GetLastWriteTimeUtc(file) > _started - Settled)
                    {
                        return;
                    }

                    _read[file] = HashOf(SharedFiles.readText(file));
                }
            }

            var trees = new List<(string Tree, string Files)>();
            foreach (var (tree, wrote) in _trees.OrderBy(tree => tree.Key, StringComparer.Ordinal))
            {
                if (!wrote && Directory.Exists(tree) && Directory.EnumerateFiles(tree, "*", SearchOption.AllDirectories).Any(file => File.GetLastWriteTimeUtc(file) > _started - Settled))
                {
                    return;
                }

                trees.Add((tree, FilesOf(tree)));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var writing = _file + "." + Environment.ProcessId + ".tmp";
            using (var writer = new BinaryWriter(File.Create(writing), Encoding.UTF8))
            {
                writer.Write(Format);
                writer.Write(_key);
                writer.Write(_above);
                writer.Write(_named ? name : "");
                writer.Write(roots.Count);
                foreach (var (root, names) in roots)
                {
                    writer.Write(root);
                    writer.Write(names);
                }

                writer.Write(_read.Count);
                foreach (var (file, hash) in _read.OrderBy(read => read.Key, StringComparer.Ordinal))
                {
                    writer.Write(file);
                    writer.Write(hash);
                }

                writer.Write(trees.Count);
                foreach (var (tree, files) in trees)
                {
                    writer.Write(tree);
                    writer.Write(files);
                }

                writer.Write(made.Length);
                writer.Write(made);
            }

            File.Move(writing, _file, overwrite: true);
            Prune(Path.GetDirectoryName(_file)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// What <c>nanyx</c> <paramref name="command"/> of <paramref name="path"/> in <paramref name="shell"/> with
    /// <paramref name="options"/> kept, and for a run the name its program's arguments start with, if something is
    /// kept and everything its build read reads the same now: each file's text, which files its packages have, which
    /// manifests are above it, and what is in the directories it counted whole.
    /// </summary>
    public static (string Name, byte[] Made)? TryLoad(Shell shell, string command, string[] path, string options)
    {
        try
        {
            var key = KeyOf(shell, command, path, options);
            var file = FileOf(shell, key);
            if (!File.Exists(file))
            {
                return null;
            }

            using var reader = new BinaryReader(File.OpenRead(file), Encoding.UTF8);
            if (reader.ReadString() != Format || reader.ReadString() != key || reader.ReadString() != ManifestsAbove(StartOf(shell, path)))
            {
                return null;
            }

            var name = reader.ReadString();
            for (var roots = reader.ReadInt32(); roots > 0; roots--)
            {
                var root = reader.ReadString();
                var names = reader.ReadString();
                if (!Directory.Exists(root) || NamesOf(root, SourcesIn(root)) != names)
                {
                    return null;
                }
            }

            for (var files = reader.ReadInt32(); files > 0; files--)
            {
                var read = reader.ReadString();
                var hash = reader.ReadString();
                if (HashNow(read) != hash)
                {
                    return null;
                }
            }

            for (var trees = reader.ReadInt32(); trees > 0; trees--)
            {
                var tree = reader.ReadString();
                var files = reader.ReadString();
                if (FilesOf(tree) != files)
                {
                    return null;
                }
            }

            var made = reader.ReadBytes(reader.ReadInt32());
            return (name.Length == 0 && path.Length > 0 ? path[0] : name, made);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The hash of the text of <paramref name="file"/> as a build would read it now; the empty string if it
    /// can't be read.</summary>
    private static string HashNow(string file)
    {
        try
        {
            return HashOf(SharedFiles.readText(file));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string HashOf(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));

    /// <summary>Whether <paramref name="path"/> names a package, by its directory or manifest or by naming nothing,
    /// whose program is named after it, rather than a file, whose program is named as the file was given.</summary>
    private static bool IsPackage(Shell shell, string[] path) =>
        path.Length == 0 || Directory.Exists(shell.FullPath(path[0])) || Path.GetExtension(path[0]) == ManifestModule.extension;

    /// <summary>The directory the search for what <paramref name="path"/> names starts from.</summary>
    private static string StartOf(Shell shell, string[] path) =>
        path.Length == 0 ? shell.Directory
        : Directory.Exists(shell.FullPath(path[0])) ? shell.FullPath(path[0])
        : Path.GetDirectoryName(shell.FullPath(path[0])) ?? shell.Directory;

    /// <summary>
    /// The manifests in <paramref name="directory"/> and each directory above it, a line each: which package a file
    /// belongs to, or a directory is in, is found by them, so a new one changes what a run builds.
    /// </summary>
    private static string ManifestsAbove(string directory)
    {
        var found = new StringBuilder();
        for (var each = new DirectoryInfo(directory); each is not null; each = each.Parent)
        {
            if (each.Exists)
            {
                foreach (var manifest in each.EnumerateFiles("*" + ManifestModule.extension).Select(file => file.FullName).Order(StringComparer.Ordinal))
                {
                    found.Append(manifest).Append('\n');
                }
            }
        }

        return found.ToString();
    }

    /// <summary>
    /// Everything but the files' text that decides what a command makes: this compiler and what it ships, the command, what was asked
    /// for and where, the options, and the package cache and index.
    /// </summary>
    private static string KeyOf(Shell shell, string command, string[] path, string options)
    {
        var compiler = string.Join(",", new[] { typeof(KeptRun), typeof(PackageStore), typeof(Nanyx.Runtime.WasmRunner), typeof(Transpiler.Wasm.Backend.WasmOptions) }
            .Select(type => type.Assembly.ManifestModule.ModuleVersionId.ToString()).Distinct());
        // What the compiler ships beside itself, its packages, their checks and its lint builds, is part of it, though
        // in no assembly: a compiler built again with a package changed is another compiler.
        var beside = new DirectoryInfo(AppContext.BaseDirectory).EnumerateFiles("*", SearchOption.AllDirectories)
            .Aggregate((Count: 0, Length: 0L, Written: 0L), (all, file) => (all.Count + 1, all.Length + file.Length, Math.Max(all.Written, file.LastWriteTimeUtc.Ticks)));
        compiler += $",{beside.Count},{beside.Length},{beside.Written}";
        var target = path.Length == 0 ? "" : shell.FullPath(path[0]);
        return string.Join("\n",
            compiler, RuntimeInformation.RuntimeIdentifier, target, // A run names nothing by where it was run from; what the others write does.
            path.Length == 0 || command != "run" ? shell.Directory : "", command, options,
            Path.GetFullPath(shell.Packages.Cache), shell.Packages.Index,
            Environment.GetEnvironmentVariable("NANYX_CHECK_IR") ?? "", Environment.GetEnvironmentVariable("NANYX_SPIKE_BOXES") ?? "", Environment.GetEnvironmentVariable("NANYX_SPIKE_REPORT") ?? "", Environment.GetEnvironmentVariable("NANYX_SPIKE_DUMP") ?? "", Environment.GetEnvironmentVariable("CI") ?? "");
    }

    private static string FileOf(Shell shell, string key) =>
        Path.Combine(shell.Packages.Cache, ".runs", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + ".run");

    /// <summary>The source files, manifests and lockfiles under <paramref name="root"/>, a package's directory: what
    /// <see cref="SourceWatcher"/> watches there, and its <c>nanyx.lock</c>.</summary>
    private static List<string> SourcesIn(string root)
    {
        var found = new List<string>();
        void Walk(string directory, bool top)
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (SourceWatcher.IsSource(root, file, staticFiles: false) || (top && Path.GetFileName(file) == LockfileModule.fileName))
                {
                    found.Add(file);
                }
            }

            foreach (var inner in Directory.EnumerateDirectories(directory))
            {
                // What a build writes is no source (see `SourceWatcher.IsSource`).
                if (!(top && Path.GetFileName(inner) is "out" or ".nanyx"))
                {
                    Walk(inner, top: false);
                }
            }
        }

        Walk(root, top: true);
        found.Sort(StringComparer.Ordinal);
        return found;
    }

    /// <summary>A hash of every file under <paramref name="directory"/>, its name and its bytes; the empty string
    /// for a directory that isn't there.</summary>
    private static string FilesOf(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return "";
        }

        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(file => Path.GetRelativePath(directory, file) + "\n" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));
        return HashOf(string.Join("\n", files));
    }

    private static string NamesOf(string root, List<string> files) =>
        HashOf(string.Join("\n", files.Select(file => Path.GetRelativePath(root, file))));

    /// <summary>Deletes the older half of the kept runs in <paramref name="directory"/> once there are more than <see cref="Most"/>.</summary>
    private static void Prune(string directory)
    {
        var kept = new DirectoryInfo(directory).GetFiles("*.run");
        if (kept.Length > Most)
        {
            foreach (var old in kept.OrderBy(file => file.LastWriteTimeUtc).Take(kept.Length / 2))
            {
                old.Delete();
            }
        }
    }
}
