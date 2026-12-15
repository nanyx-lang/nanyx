using System.Diagnostics;
using Consolo;
using Microsoft.FSharp.Collections;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// <c>nanyx compile-times</c>: how long a script takes to compile once the compiler is warm, compiled again and again in
/// one process, as the Timing workflow records it each night (see <c>.github/scripts/compile-times.sh</c>).
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// For working on the compiler: compile a script to WebAssembly again and again in this process, and write how long checking and emitting took each time, then the median of every run after the first, which is the one the JIT compiles the compiler in.
    /// </summary>
    /// <param name="inputFile">The .nyx script to compile.</param>
    /// <param name="runs">How many times to compile it, at least 2.</param>
    [Consolo("compile-times")]
    public static int CompileTimes(string inputFile, [Consolo("runs")] int runs = 11) => CompileTimesIn(Shell.Process, inputFile, runs);

    /// <summary>What <c>nanyx compile-times</c> does, run in <paramref name="shell"/>.</summary>
    internal static int CompileTimesIn(Shell shell, string inputFile, int runs)
    {
        if (runs < 2)
        {
            shell.Error.WriteLine($"error: --runs is how many times to compile, at least 2, not {runs}");
            return UsageError;
        }

        var path = shell.FullPath(inputFile);
        if (!File.Exists(path))
        {
            PrintDiagnostics(shell, General(DiagnosticCodes.FileNotFound, inputFile, "There is no file at this path"), shell.Error);
            return UsageError;
        }

        var options = new Backend.WasmOptions(false, true, false, SourceRoot(null), true, false, crashToRuntime: false, dbgToEmbedder: false, exportStart: false, component: null, componentExports: FSharpList<Tuple<string, ComponentFunction>>.Empty, yieldAtEveryWait: false, frameDrops: false, frameCopies: false, showValuesIn: FSharpList<string>.Empty, coverageIn: FSharpList<string>.Empty);
        var times = new List<(double Check, double Emit)>();
        shell.Out.WriteLine("run\tcheck ms\temit ms\ttotal ms");
        for (var run = 1; run <= runs; run++)
        {
            var stopwatch = Stopwatch.StartNew();
            var result = Script.compileFileMakingIn(LintRunners.MakerFor(shell.Packages), shell.Packages, CompileListenerModule.none, path);
            var check = stopwatch.Elapsed.TotalMilliseconds;
            stopwatch.Restart();
            if (!TryEmitWat(shell, result, shell.Error, out _, options, ErrorsDeferred(result)))
            {
                PrintDiagnostics(shell, result.Diagnostics, shell.Error);
                return 1;
            }

            var emit = stopwatch.Elapsed.TotalMilliseconds;
            times.Add((check, emit));
            shell.Out.WriteLine($"{run}\t{check:0}\t{emit:0}\t{check + emit:0}");
        }

        var warm = times.Skip(1).ToList();
        shell.Out.WriteLine($"median\t{Median(warm.Select(time => time.Check)):0}\t{Median(warm.Select(time => time.Emit)):0}\t{Median(warm.Select(time => time.Check + time.Emit)):0}");
        return 0;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
