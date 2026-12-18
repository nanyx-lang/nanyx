using Consolo;
using Microsoft.FSharp.Collections;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Format Nanyx source files in the standard style.
    /// </summary>
    /// <param name="check">Write nothing; list the files that are not formatted, and exit with 1 if there are any.</param>
    /// <param name="write">Rewrite the files that are not formatted, which is what happens without --check too.</param>
    /// <param name="stdin">Format standard input, as a file in the current directory, and write the result to standard output, for an editor to format a buffer it has not saved.</param>
    /// <param name="paths">Files or directories to format; a directory means every .nyx file under it, and none means the current directory.</param>
    [Consolo("format")]
    public static int Format(bool check = false, bool write = false, bool stdin = false, params string[] paths)
    {
        if (check && write)
        {
            Console.Error.WriteLine("`--check` and `--write` were both given: use one of them");
            return UsageError;
        }

        if (stdin && paths.Length > 0)
        {
            Console.Error.WriteLine("`--stdin` and files were both given: format one or the other");
            return UsageError;
        }

        var shell = Shell.Process;
        var mode = check ? Nanyx.Formatter.FormatCommand.Mode.Check : Nanyx.Formatter.FormatCommand.Mode.Write;
        FSharpList<Tuple<string, Nanyx.Formatter.FormatCommand.FileResult>> results;
        if (stdin)
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            results = ListModule.OfSeq([Nanyx.Formatter.FormatCommand.runInput(Nanyx.Formatter.Settings.cached(), mode, shell.Directory, input, output)]);
        }
        else
        {
            var found = Nanyx.Formatter.FormatCommand.findFiles(shell.Directory, ListModule.OfSeq(paths));
            if (found.IsError)
            {
                Console.Error.WriteLine(found.ErrorValue);
                return UsageError;
            }

            results = Nanyx.Formatter.FormatCommand.run(Nanyx.Formatter.Settings.cached(), mode, found.ResultValue);
        }

        // Every file under a manifest with bad settings fails the same way, so each message is printed once.
        var settingsErrors = new HashSet<string>();
        foreach (var (file, result) in results)
        {
            if (result.IsChanged && check)
            {
                Console.WriteLine(shell.DisplayPath(file));
            }
            else if (result is Nanyx.Formatter.FormatCommand.FileResult.Failed failed)
            {
                switch (failed.Item)
                {
                    case Nanyx.Formatter.FormatCommand.Formatting.NotParsed notParsed:
                        PrintDiagnostics(shell, ListModule.OfSeq([Compiler.syntaxError(notParsed.Item)]), Console.Error);
                        break;
                    case Nanyx.Formatter.FormatCommand.Formatting.NotSafe notSafe:
                        Console.Error.WriteLine($"{shell.DisplayPath(file)}: Internal error in the formatter ({notSafe.Item}), so the file was left as it is: report it at https://github.com/nanyx-lang/nanyx/issues");
                        break;
                    // A directive's error is the file's own, and starts with where in it the directive is.
                    case Nanyx.Formatter.FormatCommand.Formatting.BadSettings badSettings when badSettings.Item.StartsWith(file + ":", StringComparison.Ordinal):
                        Console.Error.WriteLine($"{shell.DisplayPath(file)}{badSettings.Item[file.Length..]}, so the file was left as it is");
                        break;
                    case Nanyx.Formatter.FormatCommand.Formatting.BadSettings badSettings:
                        if (settingsErrors.Add(badSettings.Item))
                        {
                            Console.Error.WriteLine($"{badSettings.Item}, so no file under it was formatted");
                        }
                        break;
                }
            }
        }

        return Nanyx.Formatter.FormatCommand.exitCode(mode, results);
    }
}
