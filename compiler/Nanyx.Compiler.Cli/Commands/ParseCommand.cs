using Consolo;
using Microsoft.FSharp.Core;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Parse a Nanyx source file and print its syntax tree, without checking it.
    /// </summary>
    /// <param name="inputFile">The .nyx file to parse.</param>
    [Consolo("parse")]
    public static int Parse(string inputFile) => ParseIn(Shell.Process, inputFile);

    internal static int ParseIn(Shell shell, string inputFile) => Execute(shell, inputFile, Target.Parse, outputPath: null);

    /// <summary>
    /// What <c>nanyx parse</c> does: parses <paramref name="inputFile"/> and prints its syntax tree. Parsing and printing
    /// the tree recurse once per level it nests, so both run on a large stack, as checking does.
    /// </summary>
    private static int RunParse(Shell shell, string inputFile) =>
        Nanyx.LargeStack.run(FuncConvert.FromFunc(() => ParseAndPrint(shell, inputFile)));

    private static int ParseAndPrint(Shell shell, string inputFile)
    {
        var parsed = Parser.Program.Api.parseModuleFile(shell.FullPath(inputFile), SharedFiles.readText(shell.FullPath(inputFile)));

        if (parsed.IsError)
        {
            shell.Out.WriteLine($"Parse error: {parsed.ErrorValue}");
            return 1;
        }

        shell.Out.WriteLine("Parsed successfully:");
        foreach (var item in parsed.ResultValue)
        {
            shell.Out.WriteLine($"  {item}");
        }

        return 0;
    }
}
