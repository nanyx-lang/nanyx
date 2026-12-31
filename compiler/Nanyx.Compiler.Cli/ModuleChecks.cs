using NyxCompiler;

/// <summary>
/// The files a command's modules' checks are kept in (see <c>CheckedModuleFiles</c>), for the length of a command that
/// builds: a module's check is read from its file where one stands, and the first build a process makes writes the
/// checks it makes from source. A process that builds again, under <c>--watch</c> or as the compile server, keeps its
/// checks in memory from then on, and writes none.
/// </summary>
internal sealed class ModuleChecks : IDisposable
{
    /// <summary>How many builds this process has started.</summary>
    private static int _builds;

    private ModuleChecks()
    {
    }

    /// <summary>Starts a build in <paramref name="shell"/>: none for a shell that keeps no checks on disk.</summary>
    public static ModuleChecks? Start(Shell shell)
    {
        if (!shell.ChecksOnDisk)
        {
            return null;
        }

        ModuleChecksOnDisk.start(Interlocked.Increment(ref _builds) == 1);
        return new ModuleChecks();
    }

    /// <summary>Ends the build, once the files it asked for are written.</summary>
    public void Dispose() => ModuleChecksOnDisk.finish();
}