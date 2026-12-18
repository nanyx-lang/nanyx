using System.Runtime.InteropServices.JavaScript;
using Microsoft.FSharp.Core;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// Runs linter packages' lint builds with the browser's WebAssembly engine, as the CLI runs them with Wasmtime
/// (<c>Nanyx.Runtime.WasmLinter</c>), the browser having no Wasmtime. <c>compiler.js</c> compiles each build and lints a
/// module with it in an instance of its own; its <c>nanyx:lint</c> imports ask <see cref="Answer"/> each question, which
/// the shared answerer answers from the checked module (<c>LintAnswers.lintWith</c>), and give <see cref="Report"/> what
/// it reports. The browser runs .NET on one thread, so the build runs on it, inside the compile, and calls back in.
/// </summary>
public static partial class BrowserLinter
{
    /// <summary>The name <c>compiler.js</c> gives the module of the functions below, which it writes.</summary>
    private const string Module = "lint-runner";

    /// <summary>Compiles the lint build <paramref name="wasm"/>, and gives its number, or -1 with why, through <see cref="Fail"/>.</summary>
    [JSImport("load", Module)]
    private static partial int LoadBuild(byte[] wasm);

    /// <summary>
    /// Lints with the build numbered <paramref name="build"/>, in an instance of its own, calling the start it exports as
    /// <paramref name="start"/>: it ends with <see cref="Report"/> or <see cref="Fail"/>.
    /// </summary>
    [JSImport("run", Module)]
    private static partial void RunBuild(int build, string start);

    /// <summary>What answers the questions of the run under way.</summary>
    private static FSharpFunc<byte[], FSharpResult<byte[], string>>? answering;

    /// <summary>What the run under way reported, or why it failed.</summary>
    private static FSharpResult<byte[], string>? outcome;

    /// <summary>The answer to <paramref name="question"/> from the run under way, or null, with why it failed, when it has none.</summary>
    [JSExport]
    public static byte[]? Answer(byte[] question)
    {
        var answer = answering!.Invoke(question);
        if (answer.IsOk)
        {
            return answer.ResultValue;
        }

        outcome = FSharpResult<byte[], string>.NewError($"it asked what can't be answered: {answer.ErrorValue}");
        return null;
    }

    /// <summary>What the run under way reported.</summary>
    [JSExport]
    public static void Report(byte[] reports) => outcome ??= FSharpResult<byte[], string>.NewOk(reports);

    /// <summary>Why the run under way, or the build being compiled, failed, as <c>WasmLinter.describe</c> says it.</summary>
    [JSExport]
    public static void Fail(string reason) => outcome ??= FSharpResult<byte[], string>.NewError(reason);

    /// <summary>
    /// The lint build <paramref name="wasm"/>, which exports its start as <paramref name="start"/>, compiled once, as a function that lints a module (see <c>LintRunner.Load</c>);
    /// or why it can't be run.
    /// </summary>
    private static FSharpResult<FSharpFunc<FSharpFunc<byte[], FSharpResult<byte[], string>>, FSharpResult<byte[], string>>, string> Load(string start, byte[] wasm)
    {
        outcome = null;
        var build = LoadBuild(wasm);
        if (build < 0)
        {
            var reason = outcome is { IsError: true } failed ? failed.ErrorValue : "it can't be compiled";
            outcome = null;
            return FSharpResult<FSharpFunc<FSharpFunc<byte[], FSharpResult<byte[], string>>, FSharpResult<byte[], string>>, string>.NewError(reason);
        }

        return FSharpResult<FSharpFunc<FSharpFunc<byte[], FSharpResult<byte[], string>>, FSharpResult<byte[], string>>, string>.NewOk(
            FuncConvert.FromFunc((FSharpFunc<byte[], FSharpResult<byte[], string>> answer) => Run(build, start, answer)));
    }

    /// <summary>Lints with the build numbered <paramref name="build"/>, which exports its start as <paramref name="start"/>, answering its questions with <paramref name="answer"/>.</summary>
    private static FSharpResult<byte[], string> Run(int build, string start, FSharpFunc<byte[], FSharpResult<byte[], string>> answer)
    {
        answering = answer;
        outcome = null;
        try
        {
            RunBuild(build, start);
            return outcome ?? FSharpResult<byte[], string>.NewError("it finished without reporting");
        }
        finally
        {
            answering = null;
            outcome = null;
        }
    }

    /// <summary>
    /// The runner the compiler built for the browser makes linters from linter packages with: a lint build is assembled
    /// by the backend, as the CLI's is, though the playground loads <c>nanyx.lint</c>'s, which the compiler ships, and
    /// run here.
    /// </summary>
    public static LintRunner Runner { get; } = LintBuild.runner(FuncConvert.FromFunc((string start, byte[] wasm) => Load(start, wasm)));
}
