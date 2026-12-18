using Consolo;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Compile and run a built-in "hello world" program, to check that the compiler works.
    /// </summary>
    [Consolo("hello")]
    public static int Hello()
    {
        var shell = Shell.Process;
        var result = Compiler.compile(HelloWorldSource);
        PrintDiagnostics(shell, result.Diagnostics, shell.Error);
        return RunProgram(shell, result);
    }

    private const string HelloWorldSource = """
        println("Hello, World!")
        """;
}
