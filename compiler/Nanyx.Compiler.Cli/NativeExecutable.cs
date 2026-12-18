using System.Diagnostics;

/// <summary>
/// Writes a program as a native executable, for <c>nanyx build --native</c>: the native runner, a Wasmtime of its own
/// built from compiler/Nanyx.NativeRunner, with the program's component compiled ahead of time and appended to it. The
/// program is still a component in Wasmtime's sandbox; what it gains is starting without .NET and without compiling.
/// </summary>
internal static class NativeExecutable
{
    /// <summary>The runner's file name on this platform.</summary>
    private static string RunnerFile => OperatingSystem.IsWindows() ? "nanyx-native-runner.exe" : "nanyx-native-runner";

    /// <summary>The runner beside <c>nanyx</c>, which a release ships and a build with <c>-p:BuildNativeRunner=true</c>
    /// copies there; <c>null</c> when this <c>nanyx</c> has none.</summary>
    private static string? Runner()
    {
        var runner = Path.Combine(AppContext.BaseDirectory, RunnerFile);
        return File.Exists(runner) ? runner : null;
    }

    /// <summary>The executable a native build of the program writes by default, at <paramref name="component"/> without
    /// its extension, with <c>.exe</c> on Windows.</summary>
    internal static string PathFor(string component) =>
        Path.ChangeExtension(component, OperatingSystem.IsWindows() ? ".exe" : null);

    /// <summary>
    /// Writes <paramref name="executable"/> from the component at <paramref name="component"/>, and gives whether it
    /// did; when it can't, says why on the shell's stderr, the runner's reason included.
    /// </summary>
    internal static bool TryWrite(Shell shell, string component, string executable)
    {
        if (Runner() is not { } runner)
        {
            shell.Error.WriteLine($"This nanyx has no native runner ({RunnerFile} beside it), so it can't write a native executable. Build one with `dotnet build -p:BuildNativeRunner=true`, which needs Rust.");
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        var start = new ProcessStartInfo(runner, ["bundle", component, executable])
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var reason = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode == 0)
        {
            return true;
        }

        shell.Error.WriteLine($"The program can't be written as a native executable: {reason.Trim()}");
        return false;
    }
}
