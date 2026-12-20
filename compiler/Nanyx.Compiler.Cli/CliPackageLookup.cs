using Microsoft.FSharp.Collections;
using NyxCompiler;

/// <summary>Finding the package a command works on, and bringing its lockfile up to date.</summary>
internal static partial class CliCommands
{
    /// <summary>
    /// The one path a command was given, or <c>null</c> for none. Paths are taken as a <c>params</c> array only so that
    /// the path can be left out and still be positional.
    /// </summary>
    private static bool TrySinglePath(Shell shell, string[] paths, out string? path)
    {
        path = paths.FirstOrDefault();
        if (paths.Length > 1)
        {
            shell.Error.WriteLine($"{paths.Length} paths were given: give one file, directory or manifest");
            return false;
        }

        return true;
    }

    /// <summary>
    /// The full path of the manifest <paramref name="path"/> names: a .nyxp file, or the manifest of the package a
    /// directory is in, the nearest in it or above it; none means the current directory. What is wrong is written to
    /// stderr, with the exit code it comes to in <paramref name="failed"/>.
    /// </summary>
    private static bool TryFindManifest(Shell shell, string? path, out string manifestPath, out int failed)
    {
        manifestPath = string.Empty;
        failed = 0;
        var full = path is null ? shell.Directory : shell.FullPath(path);
        if (File.Exists(full) && full.EndsWith(ManifestModule.extension, StringComparison.OrdinalIgnoreCase))
        {
            manifestPath = full;
            return true;
        }

        if (!Directory.Exists(full))
        {
            shell.Error.WriteLine($"'{path}' is neither a directory nor a {ManifestModule.extension} manifest");
            failed = UsageError;
            return false;
        }

        var found = ManifestModule.tryFind(full);
        if (found.IsError)
        {
            shell.Error.WriteLine(found.ErrorValue);
            failed = 1;
            return false;
        }

        if (found.ResultValue is null)
        {
            shell.Error.WriteLine($"There is no {ManifestModule.extension} manifest in '{full}' or any directory above it");
            failed = 1;
            return false;
        }

        manifestPath = found.ResultValue.Value;
        return true;
    }

    /// <summary>
    /// The package a path names, or the one the shell's directory is in, under the host <paramref name="host"/> names if
    /// it names one (<c>--host</c>), in place of its manifest's; otherwise reports why there is none, or why the host
    /// can't be chosen, and gives the exit code in <paramref name="failed"/>.
    /// </summary>
    private static bool TryFindPackage(Shell shell, string? path, string? host, out Package package, out int failed)
    {
        if (!TryFindPackage(shell, path, out package, out failed))
        {
            return false;
        }

        if (host is null)
        {
            return true;
        }

        var chosen = PackageModule.withHost(shell.Packages, shell.Directory, host, package);
        if (chosen.IsError)
        {
            shell.Error.WriteLine($"--host: {chosen.ErrorValue}");
            failed = UsageError;
            return false;
        }

        package = chosen.ResultValue;
        return true;
    }

    /// <summary>
    /// Brings the lockfile of the package a path names, or of the one the shell's directory is in, up to date before it
    /// is built, as <see cref="PackageDependencies.update"/> does: when the manifest asks for something it doesn't lock,
    /// chooses versions again, writes it and downloads what it locks, saying so on stderr. With <paramref name="frozen"/>
    /// (<c>--locked</c>), that is an error. A path that names no package is left for the build to report.
    /// </summary>
    private static bool TryUpdateLockfile(Shell shell, string? path, bool frozen, out int failed)
    {
        using var reading = PhaseReport.Within(Nanyx.Phases.Phase.Packages);
        WarnOfCheckedLibrary(shell);
        failed = 0;
        var full = path is null ? shell.Directory : shell.FullPath(path);
        string? manifestPath = null;
        if (File.Exists(full) && full.EndsWith(ManifestModule.extension, StringComparison.OrdinalIgnoreCase))
        {
            manifestPath = full;
        }
        else if (Directory.Exists(full) && ManifestModule.tryFind(full) is { IsOk: true } found && found.ResultValue is { } inside)
        {
            manifestPath = inside.Value;
        }

        if (manifestPath is null)
        {
            return true;
        }

        var updated = PackageDependencies.update(PackageStoreModule.downloading(shell.Packages), manifestPath, frozen);
        if (updated.IsError)
        {
            PrintLockFailure(shell, updated.ErrorValue);
            failed = 1;
            return false;
        }

        foreach (var line in updated.ResultValue.Lines)
        {
            shell.Error.WriteLine(line);
        }

        PrintWarnings(shell, updated.ResultValue.Warnings);
        return true;
    }

    /// <summary>Reports why a lockfile can't be brought up to date: a version conflict as a diagnostic, and anything
    /// else as errors.</summary>
    private static void PrintLockFailure(Shell shell, LockFailure failure)
    {
        if (failure is LockFailure.NoVersions conflict)
        {
            PrintDiagnostics(shell, ListModule.OfSeq([conflict.Item]), shell.Error);
            return;
        }

        foreach (var error in ((LockFailure.LockErrors)failure).Item)
        {
            shell.Error.WriteLine($"error: {error}");
        }
    }

    /// <summary>
    /// The package a path names, or the one the shell's directory is in; otherwise reports why there is none, and gives
    /// the exit code in <paramref name="failed"/>.
    /// </summary>
    private static bool TryFindPackage(Shell shell, string? path, out Package package, out int failed)
    {
        using var reading = PhaseReport.Within(Nanyx.Phases.Phase.Packages);
        package = null!;
        failed = UsageError;
        if (path is not null && !File.Exists(shell.FullPath(path)) && !Directory.Exists(shell.FullPath(path)))
        {
            shell.Error.WriteLine($"There is no file or directory '{path}'");
            return false;
        }

        var found = PackageModule.findIn(shell.Packages, path is null ? shell.Directory : shell.FullPath(path));
        if (found.IsError)
        {
            foreach (var error in found.ErrorValue)
            {
                shell.Error.WriteLine(error);
            }

            failed = 1;
            return false;
        }

        // Its linter packages run as lint builds, which the CLI can build and run and the compiler's core can't.
        package = PackageModule.withLinters(LintRunners.MakerFor(shell.Packages), found.ResultValue);
        return true;
    }
}
