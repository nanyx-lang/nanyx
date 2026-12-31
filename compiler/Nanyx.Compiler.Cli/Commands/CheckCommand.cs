using Consolo;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Check a Nanyx source file, or every source file of a package, and write nothing.
    /// </summary>
    /// <param name="path">A .nyx file, or a package's directory or .nyxp manifest; none means the package the current directory is in.</param>
    /// <param name="timings">Write how long each module took to check to stderr, as a tree of the modules each one imported. On a terminal, the tree is shown live while the compile runs.</param>
    /// <param name="host">The host to run the package's @entry under, in place of its manifest's host: a host package the compiler ships, such as nanyx.cli.host, or the directory of one. A script names its host with a ::host directive.</param>
    /// <param name="noServer">Run the command in this process, not in the compile server that keeps the compiler warm between commands.</param>
    /// <param name="fresh">Check afresh, rather than write what the last check wrote, which is written again while it found nothing and every file it read reads the same.</param>
    [Consolo("check")]
    public static int Check(
        [Consolo("timings")] bool timings = false,
        [Consolo("host")] string? host = null,
        [Consolo("no-server")] bool noServer = false,
        [Consolo("fresh")] bool fresh = false,
        params string[] path)
    {
        // A check that found nothing, of files that all read the same now, is not made again (see `KeptRun`).
        var kept = !timings && !fresh;
        if (kept && WroteKept("check", path, host ?? ""))
        {
            return 0;
        }

        return ServerClient.TryRun(noServer, out var served) ? served
            : kept ? KeepingOutputIn(Shell.Process, "check", path, host ?? "", host, shell => CheckIn(shell, path, timings, host))
            : CheckIn(Shell.Process, path, timings, host);
    }

    /// <summary>What <c>nanyx check</c> does, run in <paramref name="shell"/>.</summary>
    internal static int CheckIn(Shell shell, string[] path, bool timings = false, string? host = null)
    {
        using var phases = PhaseReport.Start(shell.Error, timings);
        using var checks = ModuleChecks.Start(shell);
        if (!TrySinglePath(shell, path, out var single))
        {
            return UsageError;
        }

        // A project's check is its members', each kept on its own when it is checked alone.
        if (ForEachMember(shell, single, "Checked", member => CheckIn(shell with { Kept = null }, [member], timings), host is null ? null : "--host") is { } project)
        {
            shell.Kept?.Drop();
            return project;
        }

        if (single is not null && !IsPackagePath(shell, single))
        {
            return NoHostForScript(shell, host) ?? Execute(shell, single, Target.Check, outputPath: null, timings: timings);
        }

        // As a build does, the lockfile is brought up to date first, so that a check needs no `nanyx pull` before it. A
        // resolution that fails is reported, and the check goes on, since what it finds wrong with the package (a host
        // with no path, a linter for another compiler) says more than the resolver can.
        var resolved = TryUpdateLockfile(shell, single, frozen: false, out _);
        if (!TryFindPackage(shell, single, host, out var package, out var failed))
        {
            return failed;
        }

        // A test package has only test files, so it is checked as its test build compiles them.
        if (ManifestModule.isTestPackage(package.Manifest))
        {
            var withTests = PackageModule.withTests(shell.Packages, package);
            if (withTests.IsError)
            {
                shell.Error.WriteLine($"error: the test host can't be read: {withTests.ErrorValue}");
                return 1;
            }

            package = withTests.ResultValue;
        }

        var build = BuildPackage(shell, package, timings);
        // A check that says something is not kept: what it said is to be found again, where it is now.
        if (!build.Diagnostics.IsEmpty || !resolved)
        {
            shell.Kept?.Drop();
        }

        PrintDiagnostics(shell, build.Diagnostics, shell.Out);
        shell.Out.WriteLine($"{Checked(package)}.");
        return HasErrors(build.Diagnostics) || !resolved ? 1 : 0;
    }

    /// <summary>
    /// The type of each top-level def <paramref name="inputFile"/> declares, not the prelude's or an import's, in source
    /// order, written as hover writes it, with type variables <c>a</c>, <c>b</c>, ... since this is a terminal.
    /// </summary>
    private static void PrintTypes(Shell shell, string inputFile, CompileResult result)
    {
        var types = TypeHints.topLevelTypes(TypeNotation.Ascii, shell.FullPath(inputFile), result);
        if (types.IsEmpty)
        {
            shell.Out.WriteLine("(no definitions)");
            return;
        }

        foreach (var type in types)
        {
            shell.Out.WriteLine($"{type.Name} : {type.Type}");
        }
    }

    private static int RunCheck(Shell shell, CompileResult result, string inputFile)
    {
        if (result.Typed is null || !result.TypeChecked)
        {
            return 1;
        }

        shell.Out.WriteLine("Types:");
        PrintTypes(shell, inputFile, result);

        // The module type-checked, but a linter rule configured as an error fails the check all the same.
        return HasErrors(result.Diagnostics) ? 1 : 0;
    }
}
