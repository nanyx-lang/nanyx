using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// <c>nanyx run --debug --step</c>: one recorded step of a browser app's timeline run under the debugger, rather than the
/// app served (see <c>BrowserStep</c>).
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// Debugs the step in <paramref name="stepFile"/>, what the Timeline view's <c>carry</c> command gave for a step of
    /// <paramref name="package"/>'s app: the package is built with debug probes, and its host's start runs
    /// <c>update</c> once, on the model before the step and its message, with its effects answered from what the step
    /// recorded, in the debugger that <paramref name="mode"/> says. Gives the exit code it ends with.
    /// </summary>
    private static int DebugStep(Shell shell, Package package, string stepFile, DebugMode mode, bool timings)
    {
        var full = shell.FullPath(stepFile);
        if (!File.Exists(full))
        {
            return Refuse(shell, mode, shell.Error, $"--step names {shell.DisplayPath(full)}, which is not a file.");
        }

        var step = File.ReadAllText(full).Trim();
        if (!step.StartsWith("(model="))
        {
            return Refuse(shell, mode, shell.Error, $"{shell.DisplayPath(full)} is not a step of a timeline: the Timeline view's Debug this update writes one.");
        }

        var build = BuildPackage(shell, package, timings);
        PrintDiagnostics(shell, WorthStoppingFor(build.Diagnostics), shell.Error);
        var deferred = ErrorsDeferred(build);
        if (HasErrors(build.Diagnostics) && !deferred || PackageModule.entryResult(build) is not { } entry)
        {
            return Refuse(shell, mode, shell.Error, $"{package.Manifest.Name} doesn't build, so its step can't be debugged.");
        }

        var root = package.Manifest.Root;
        // With debug probes, and its start exported, which the runtime calls once it has given the program its imports.
        var options = new Backend.WasmOptions(false, true, false, SourceRoot(root), true, true, crashToRuntime: true, dbgToEmbedder: false, exportStart: true, component: null, componentExports: FSharpList<Tuple<string, ComponentFunction>>.Empty, yieldAtEveryWait: false, frameDrops: false, frameCopies: false, showValuesIn: FSharpList<string>.Empty, coverageIn: FSharpList<string>.Empty);
        if (!TryEmitWat(shell, entry.Value, shell.Error, out var wat, options, deferred, timings) || !TryAssemble(shell.Error, wat, out var wasm))
        {
            return 1;
        }

        var errors = shell.Error;
        var run = FuncConvert.FromFunc<ProgramIo, IProbeListener, FSharpResult<Unit, RunError>>((io, listener) =>
            BrowserStep.runListening(io, wasm, Backend.CheckedExports.start, step, FuncConvert.FromAction<string>(note => errors.WriteLine(note)), listener));
        return Debug(shell, entry.Value, wasm, wat, ListModule.OfSeq([package.Manifest.Name]), ListModule.OfSeq([shell.Directory]), root, root, mode, errors, null, true, false, step: run);
    }
}
