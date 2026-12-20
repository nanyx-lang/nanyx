using Consolo;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Compile and run a built-in "hello world" program, to check that the compiler works.
    /// </summary>
    /// <param name="timings">Write how long each phase of the work took to stderr: starting the compiler, loading the standard library, checking, generating WebAssembly and running.</param>
    [Consolo("hello")]
    public static int Hello([Consolo("timings")] bool timings = false)
    {
        var shell = Shell.Process;
        using var phases = PhaseReport.Start(shell.Error, timings);
        var result = Compiler.compile(HelloWorldSource);
        PrintDiagnostics(shell, result.Diagnostics, shell.Error);
        return RunProgram(shell, result);
    }

    private const string HelloWorldSource = """
        println("Hello, World!")
        """;
}
