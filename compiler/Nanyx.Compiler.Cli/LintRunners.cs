using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// What runs a linter package's lint build: the WebAssembly backend, which assembles it, and the runtime, which runs it,
/// neither of which the compiler's core references (see <c>LintBuilds</c>).
/// </summary>
internal static class LintRunners
{
    /// <summary>The runner the CLI, and the language server it starts, make linters from linter packages with.</summary>
    internal static LintRunner Wasm { get; } = LintBuild.runner(FuncConvert.FromFunc((string start, byte[] wasm) => WasmLinter.load(start, wasm)));

    /// <summary>
    /// <see cref="Wasm"/>, which keeps each lint build as Wasmtime compiled it in the cache of <paramref name="store"/>,
    /// beside the lint builds it keeps there: a command's first lint reads it rather than compile the linter again.
    /// </summary>
    internal static LintRunner KeepingIn(PackageStore store)
    {
        var kept = FSharpOption<string>.Some(Path.Combine(store.Cache, ".lint", "compiled"));
        return LintBuild.runner(FuncConvert.FromFunc((string start, byte[] wasm) => WasmLinter.loadKeptIn(kept, start, wasm)));
    }

    /// <summary>Makes linters from linter packages read from <paramref name="store"/>, with <see cref="KeepingIn"/>.</summary>
    internal static FSharpFunc<LinterPackage, FSharpResult<Linter, string>> MakerFor(PackageStore store)
    {
        var runner = KeepingIn(store);
        return FuncConvert.FromFunc((LinterPackage linter) => LintBuilds.make(store, runner, linter));
    }
}
