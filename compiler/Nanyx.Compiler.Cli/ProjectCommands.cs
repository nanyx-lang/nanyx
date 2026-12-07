using NyxCompiler;

/// <summary>
/// Projects: a <c>.nyxproj</c> lists packages developed together (see <see cref="ProjectModule"/>). Given a project, or
/// run in its directory, <c>nanyx check</c>, <c>build</c>, <c>test</c> and <c>pull</c> work on each of its packages in
/// turn, each after those it depends on, as they would on each package on its own, and <c>nanyx run</c> runs the package
/// its <c>run</c> names.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// The project <paramref name="path"/> names, or the one in the shell's directory: null when it names none, as a
    /// package's directory, a script or a directory with neither doesn't. A project that can't be read is reported, with
    /// the exit code it comes to in <paramref name="failed"/>.
    /// </summary>
    private static Project? FindProject(Shell shell, string? path, out int failed)
    {
        failed = 0;
        var at = ProjectModule.tryAt(path is null ? shell.Directory : shell.FullPath(path));
        if (at.IsError)
        {
            shell.Error.WriteLine($"error: {at.ErrorValue}");
            failed = 1;
            return null;
        }

        if (at.ResultValue is null)
        {
            return null;
        }

        var read = ProjectModule.read(at.ResultValue.Value);
        if (read.IsError)
        {
            PrintDiagnostics(shell, read.ErrorValue, shell.Error);
            failed = 1;
            return null;
        }

        return read.ResultValue;
    }

    /// <summary>
    /// When <paramref name="path"/> names a project, <paramref name="command"/> run on the directory of each of its
    /// packages in turn, each after those it depends on, and the exit code of the first that failed, or 0; the packages
    /// that failed are named at the end. Null when it names no project, for the command to go on with a package or a
    /// script. <paramref name="refused"/>, when given, is an option that can't be given for a whole project.
    /// </summary>
    private static int? ForEachMember(Shell shell, string? path, string done, Func<string, int> command, string? refused = null)
    {
        var project = FindProject(shell, path, out var failed);
        if (failed != 0)
        {
            return failed;
        }

        if (project is null)
        {
            return null;
        }

        if (refused is not null)
        {
            shell.Error.WriteLine($"error: {refused} can't be given for a whole project, '{project.Name}': give it with one of its packages' directories");
            return UsageError;
        }

        var first = 0;
        var failedNames = new List<string>();
        foreach (var member in project.Members)
        {
            var code = command(Path.Combine(project.Root, member.Directory));
            if (code != 0)
            {
                first = first == 0 ? code : first;
                failedNames.Add(member.Manifest.Name);
            }
        }

        var count = project.Members.Length == 1 ? "the 1 package" : $"the {project.Members.Length} packages";
        if (failedNames.Count == 0)
        {
            shell.Out.WriteLine($"{done} {count} of project {project.Name}.");
        }
        else
        {
            var which = string.Join(", ", failedNames.Select(name => $"'{name}'"));
            shell.Error.WriteLine($"error: {failedNames.Count} of {count} of project {project.Name} failed: {which}");
        }

        return first;
    }

    /// <summary>
    /// <paramref name="path"/>, or, when it names a project, the directory of the package its <c>run</c> names, which
    /// <c>nanyx run</c> runs. A project that names none, or can't be read, is reported, with the exit code it comes to.
    /// </summary>
    private static int? RunTarget(Shell shell, ref string[] path)
    {
        if (path.Length > 1)
        {
            return null;
        }

        var project = FindProject(shell, path.FirstOrDefault(), out var failed);
        if (failed != 0)
        {
            return failed;
        }

        if (project is null)
        {
            return null;
        }

        if (project.Run is not { } run)
        {
            var listed = string.Join(", ", project.Members.Select(member => $"'{member.Directory}'"));
            shell.Error.WriteLine($"error: project {project.Name} names no package to run: give it `run = \"<directory>\"`, one of {listed}, or run one of them by its directory");
            return 1;
        }

        path = [Path.Combine(project.Root, run.Value.Directory)];
        return null;
    }
}
