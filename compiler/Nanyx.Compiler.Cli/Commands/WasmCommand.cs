using Consolo;
using Microsoft.FSharp.Collections;
using NyxCompiler;
using Transpiler.Wasm;

internal static partial class CliCommands
{
#if DEBUG
    /// <summary>
    /// Compile a Nanyx source file to WebAssembly: a .wasm module, or WebAssembly text with --wat.
    /// </summary>
    /// <param name="inputFile">The .nyx file to compile.</param>
    /// <param name="outputPath">Where to write the program; the default is the input's name with .wasm (or .wat, or .ir), beside it.</param>
    /// <param name="release">Refuse any error. Without it, type and name errors are deferred: the program is written, and reports one if it reaches it.</param>
    /// <param name="wat">Write WebAssembly text (.wat) rather than the binary format (.wasm).</param>
    /// <param name="ir">Write the compiler's core IR (.ir), as it is after inlining and reference counting, just before it is emitted: for working on the compiler. Only a debug build of the compiler has it.</param>
    [Consolo("wasm")]
    public static int Wasm(
        string inputFile,
        [Consolo("out", Alias = "o")] string? outputPath = null,
        [Consolo("release")] bool release = false,
        [Consolo("wat")] bool wat = false,
        [Consolo("ir")] bool ir = false)
    {
        var format = ir ? ProgramFormat.CoreIr : wat ? ProgramFormat.Text : ProgramFormat.Binary;
        return WasmIn(Shell.Process, inputFile, outputPath, release, format);
    }
#else
    /// <summary>
    /// Compile a Nanyx source file to WebAssembly: a .wasm module, or WebAssembly text with --wat.
    /// </summary>
    /// <param name="inputFile">The .nyx file to compile.</param>
    /// <param name="outputPath">Where to write the program; the default is the input's name with .wasm (or .wat), beside it.</param>
    /// <param name="release">Refuse any error. Without it, type and name errors are deferred: the program is written, and reports one if it reaches it.</param>
    /// <param name="wat">Write WebAssembly text (.wat) rather than the binary format (.wasm).</param>
    [Consolo("wasm")]
    public static int Wasm(
        string inputFile,
        [Consolo("out", Alias = "o")] string? outputPath = null,
        [Consolo("release")] bool release = false,
        [Consolo("wat")] bool wat = false)
    {
        return WasmIn(Shell.Process, inputFile, outputPath, release, wat ? ProgramFormat.Text : ProgramFormat.Binary);
    }
#endif

    /// <summary>What <c>nanyx wasm</c> does, run in <paramref name="shell"/>.</summary>
    internal static int WasmIn(Shell shell, string inputFile, string? outputPath, bool release, ProgramFormat format = ProgramFormat.Binary) =>
        Execute(shell, inputFile, Target.Wasm, outputPath, release, format: format);

    private static int RunWasm(Shell shell, CompileResult result, string inputFile, string? outputPath, bool release, ProgramFormat format)
    {
        var deferred = !release && ErrorsDeferred(result);
        var exportStart = Script.hostOf(shell.Packages, shell.FullPath(inputFile)) is { } host && host.Value.ExportsStart;
        var options = new Backend.WasmOptions(false, true, release, SourceRoot(null), true, false, crashToRuntime: false, dbgToEmbedder: false, exportStart: exportStart, component: null, componentExports: FSharpList<Tuple<string, ComponentFunction>>.Empty, yieldAtEveryWait: false, frameDrops: false, frameCopies: false, showValuesIn: Microsoft.FSharp.Collections.FSharpList<string>.Empty, coverageIn: Microsoft.FSharp.Collections.FSharpList<string>.Empty);
        if (format == ProgramFormat.CoreIr)
        {
            return RunCoreIr(shell, result, inputFile, outputPath, options, deferred);
        }

        if (!TryEmitWat(shell, result, shell.Out, out var wat, options, deferred))
        {
            return 1;
        }

        var written = WriteProgram(shell, wat, format, string.IsNullOrWhiteSpace(outputPath) ? DefaultWasmOutputPath(inputFile, format) : outputPath!);
        if (written is null)
        {
            return 1;
        }

        var what = format == ProgramFormat.Binary ? "WebAssembly" : "WebAssembly text";
        shell.Out.WriteLine($"{what} written{WithDeferred(deferred, result.Diagnostics)}: {written}");
        return 0;
    }

    private static string DefaultWasmOutputPath(string inputFile, ProgramFormat format)
    {
        var directory = Path.GetDirectoryName(inputFile) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(inputFile);
        return Path.Combine(directory, stem + Extension(format));
    }
}
