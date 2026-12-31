using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;

/// <summary>
/// Where a command runs: the directory it reads relative paths from and shows paths relative to, the writers it reports
/// to, the standard streams of a program it runs, and the package cache and index it finds packages in. The CLI's is the
/// process's own (see <see cref="Process"/>); the Wasm tests give their own, to run commands in their process.
/// </summary>
internal sealed record Shell(string Directory, TextWriter Out, TextWriter Error, ProgramIo Io)
{
    /// <summary>The package cache, the index and GitHub, as a build reads them, with the packages the compiler ships
    /// seeded: the user's (see <c>SeededPackages.user</c>).</summary>
    public PackageStore Packages { get; init; } = SeededPackages.user();

    /// <summary>What <c>nanyx publish</c> and <c>nanyx unlist</c> send requests to GitHub with: none for GitHub itself,
    /// signed in with <c>GITHUB_TOKEN</c> or the GitHub CLI's login (see <c>GitHubApi.token</c>); the Wasm tests give a
    /// fake one.</summary>
    public FSharpFunc<GitHubRequest, FSharpResult<GitHubResponse, string>>? GitHub { get; init; }

    /// <summary>What stops a program the command serves, as `nanyx run` serves one whose host answers HTTP requests, or
    /// runs, as `nanyx run --watch` stops a run when a file changes: none for the process's own, which Ctrl+C stops.</summary>
    public CancellationToken Stop { get; init; } = CancellationToken.None;

    /// <summary>Under `nanyx run --watch`, the build a served program serves, which a later run's build is swapped in for
    /// in place of a restart (see <see cref="ServedReloads"/>): none otherwise.</summary>
    public ServedReloads? Reloads { get; init; }

    /// <summary>Under `nanyx run --watch`, the recording of the last run of a program that runs once, which the next
    /// run is answered from (see <see cref="WatchedReplays"/>): none otherwise, or with `--no-replay`.</summary>
    public WatchedReplays? Replays { get; init; }

    /// <summary>In the compile server, how a `nanyx run` it runs for a client gives the client the program it built, or
    /// leaves the command to it (see <see cref="ProgramHandOff"/>): none otherwise.</summary>
    internal ProgramHandOff? HandOff { get; init; }

    /// <summary>The run a plain `nanyx run` is keeping for the next one, which is told what the build read and given
    /// the program it built (see <see cref="KeptRun"/>): none otherwise.</summary>
    internal KeptRun? Kept { get; init; }

    /// <summary>Whether a command run in this shell reads its modules' checks from the files they are kept in, and
    /// writes them (see <see cref="ModuleChecks"/>): the process's own does, and the tests' don't.</summary>
    internal bool ChecksOnDisk { get; init; }

    /// <summary>The shell of the command the compile server is running for a client (see <see cref="CompileServer"/>):
    /// none in a process that runs its own commands.</summary>
    internal static Shell? Served { get; set; }

    /// <summary>The process's current directory and its standard streams; in the compile server, the shell of the
    /// client's command (see <see cref="Served"/>).</summary>
    public static Shell Process => Served ?? new(System.IO.Directory.GetCurrentDirectory(), Console.Out, Console.Error, ProgramIo.Inherited) { ChecksOnDisk = true };

    /// <summary>A path the user gave, made full from <see cref="Directory"/>.</summary>
    public string FullPath(string path) => Path.GetFullPath(path, Directory);

    /// <summary>A diagnostic's file, relative to <see cref="Directory"/> when it is under it, and after its package's name
    /// when it is in a package the compiler ships.</summary>
    public string DisplayPath(string file)
    {
        if (string.IsNullOrEmpty(file) || !Path.IsPathRooted(file))
        {
            return file;
        }

        if (ShippedPackages.tryDisplay(file) is { } shipped)
        {
            return shipped.Value;
        }

        var relative = Path.GetRelativePath(Directory, file);
        return relative.StartsWith("..", StringComparison.Ordinal) ? file : relative;
    }
}
