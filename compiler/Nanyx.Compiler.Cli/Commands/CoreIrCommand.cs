using Microsoft.FSharp.Collections;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// <c>nanyx wasm --ir</c>, in a debug build of the compiler: the program's core IR as text, for working on the compiler.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>What <c>nanyx wasm --ir</c> does: writes the program's core IR (see <see cref="ProgramFormat.CoreIr"/>).</summary>
    private static int RunCoreIr(Shell shell, CompileResult result, string inputFile, string? outputPath, Backend.WasmOptions options, bool deferred)
    {
        if (result.Typed is null || (HasErrors(result.Diagnostics) && !deferred))
        {
            return 1;
        }

        var lowered = CodeGen.tryCoreIrWith(options, result.Typed.Value);
        if (lowered.IsError)
        {
            PrintDiagnostics(shell, ListModule.OfSeq(new[] { lowered.ErrorValue }), shell.Out);
            return 1;
        }

        var fullPath = shell.FullPath(string.IsNullOrWhiteSpace(outputPath) ? DefaultWasmOutputPath(inputFile, ProgramFormat.CoreIr) : outputPath!);
        var written = WriteOutput(shell, fullPath, path => File.WriteAllText(path, lowered.ResultValue + "\n"));
        if (written is null)
        {
            return 1;
        }

        shell.Out.WriteLine($"Core IR written{WithDeferred(deferred, result.Diagnostics)}: {written}");
        return 0;
    }
}
