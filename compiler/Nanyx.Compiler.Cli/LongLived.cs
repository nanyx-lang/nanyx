using System.Diagnostics;

/// <summary>
/// A command that goes on compiling for as long as it runs: the compile server, <c>--watch</c> and the language server.
/// The binary starts with tiered compilation off (see the project file), which suits a command that compiles once and
/// ends: nothing is compiled twice, and a cold <c>nanyx check</c> takes about a sixth less time. A process that compiles
/// again and again is the other way about, a fifth slower without the second tier, and the setting is fixed when a
/// process starts; so such a command runs in a process started with it on.
/// </summary>
internal static class LongLived
{
    /// <summary>The runtime's setting, which wins over the binary's own.</summary>
    private const string Variable = "DOTNET_TieredCompilation";

    /// <summary>
    /// Whether this process should start another to run its command, with tiered compilation on: not when it was
    /// started with the setting given, as that other is, nor under <c>dotnet</c>, as the tests run it.
    /// </summary>
    private static bool StartsAnother => ServerSocket.Binary() is not null && Environment.GetEnvironmentVariable(Variable) is null;

    /// <summary>Runs <paramref name="start"/>, which starts a long-lived process, so that the process has tiered compilation on.</summary>
    internal static void Starting(Action start)
    {
        var given = Environment.GetEnvironmentVariable(Variable);
        Environment.SetEnvironmentVariable(Variable, given ?? "1");
        try
        {
            start();
        }
        finally
        {
            Environment.SetEnvironmentVariable(Variable, given);
        }
    }

    /// <summary>
    /// Runs this process's command again in a process with tiered compilation on, with this one's terminal or pipes, and
    /// waits for it: its exit code, or none when this process is that one, or can't start it, and runs the command itself.
    /// </summary>
    internal static int? RunAgain()
    {
        if (!StartsAnother)
        {
            return null;
        }

        var start = new ProcessStartInfo(ServerSocket.Binary()!) { UseShellExecute = false };
        foreach (var argument in Environment.GetCommandLineArgs().Skip(1))
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[Variable] = "1";
        try
        {
            var again = Process.Start(start);
            if (again is null)
            {
                return null;
            }

            // Ctrl+C reaches both processes: the other ends as the command does, and this one with it.
            Console.CancelKeyPress += (_, pressed) => pressed.Cancel = true;
            // This process stopped, as an editor stops its language server, stops the other.
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try
                {
                    if (!again.HasExited)
                    {
                        again.Kill(entireProcessTree: true);
                    }
                }
                catch (InvalidOperationException)
                {
                    // It has ended.
                }
            };
            again.WaitForExit();
            return again.ExitCode;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return null;
        }
    }
}
