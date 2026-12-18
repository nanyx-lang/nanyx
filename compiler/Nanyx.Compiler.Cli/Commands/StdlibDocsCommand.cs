using Consolo;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Write the reference of each standard-library page on the docs site from the library's doc comments, and the
    /// list of the nominal types it exports beside them, nominal-types.json
    /// (see docs/src/content/deep-dives/standard-library-implementation.md).
    /// </summary>
    /// <param name="check">Write nothing; list the pages that are out of date, and exit with 1 if there are any.</param>
    /// <param name="directory">The docs site's standard-library pages: docs/src/content/stdlib.</param>
    [Consolo("stdlib-docs")]
    public static int StdlibDocs(string directory, bool check = false)
    {
        var shell = Shell.Process;
        var path = Path.GetFullPath(directory, shell.Directory);
        if (!Directory.Exists(path))
        {
            Console.Error.WriteLine($"'{directory}' is not a directory");
            return UsageError;
        }

        // An example in a doc comment is a test or a fragment, so that it is either checked or plainly not (see DocTests).
        foreach (var fence in StandardLibraryDocs.unmarkedExamples())
        {
            Console.Error.WriteLine($"warning: {shell.DisplayPath(fence.File)}:{fence.StartLine + 1}:{fence.StartColumn + 1}: an example in a doc comment fenced ```nanyx is neither a test nor a fragment: fence it ```nanyx test, which nanyx test runs, or ```nanyx fragment");
        }

        var failed = false;
        foreach (var (page, update) in StandardLibraryDocs.update(shell.Packages, path))
        {
            switch (update)
            {
                case StandardLibraryDocs.PageUpdate.OutOfDate outOfDate when check:
                    Console.WriteLine(shell.DisplayPath(page));
                    failed = true;
                    break;
                case StandardLibraryDocs.PageUpdate.OutOfDate outOfDate:
                    File.WriteAllText(page, outOfDate.Item);
                    Console.WriteLine($"Wrote {shell.DisplayPath(page)}");
                    break;
                case StandardLibraryDocs.PageUpdate.Unwritable unwritable:
                    Console.Error.WriteLine($"{shell.DisplayPath(page)} {unwritable.Item}");
                    failed = true;
                    break;
            }
        }

        return failed ? 1 : 0;
    }
}
