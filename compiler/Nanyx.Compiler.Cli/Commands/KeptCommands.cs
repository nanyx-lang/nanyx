using System.Text;
using NyxCompiler;

/// <summary>
/// How <c>nanyx run</c>, <c>check</c>, <c>build</c> and <c>test</c> keep what they made for the next one of the same
/// (see <see cref="KeptRun"/>).
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// The directories whose every source file and manifest a kept build of what <paramref name="single"/> names counts
    /// (see <see cref="KeptRun"/>): those <c>--watch</c> watches for it (see <see cref="WatchedRoots(Shell, string?, string?)"/>),
    /// but none for a script that is no package's file, which is built from the files it reads alone.
    /// </summary>
    private static IEnumerable<string> KeptRoots(Shell shell, string? single, string? host) =>
        single is not null && !IsPackagePath(shell, single) && PackageModule.fileOf(shell.FullPath(single)) is null ? [] : WatchedRoots(shell, single, host);

    /// <summary>
    /// Does <paramref name="run"/>, <c>nanyx</c> <paramref name="command"/> of <paramref name="path"/> in
    /// <paramref name="shell"/> with <paramref name="options"/>, the options that change what it makes, keeping what it
    /// makes for the next one (see <see cref="KeptRun"/>): <paramref name="run"/> gives its shell's
    /// <see cref="Shell.Kept"/> what to keep.
    /// </summary>
    internal static int KeepingIn(Shell shell, string command, string[] path, string options, string? host, Func<Shell, int> run)
    {
        using var keeping = KeptRun.For(shell, command, path, options, () => KeptRoots(shell, path.FirstOrDefault(), host));
        return run(shell with { Kept = keeping });
    }

    /// <summary>
    /// <see cref="KeepingIn"/>, for a command that makes what it writes to standard output, as a check does: when it
    /// ends with 0, that text is kept.
    /// </summary>
    internal static int KeepingOutputIn(Shell shell, string command, string[] path, string options, string? host, Func<Shell, int> run) =>
        KeepingIn(shell, command, path, options, host, keeping =>
        {
            var said = new StringWriter();
            using var both = new Tee(keeping.Out, said);
            if (Terminal.ScreenOf(keeping.Out) is { } screen)
            {
                Terminal.Show(both, screen);
            }

            var exitCode = run(keeping with { Out = both });
            both.Flush();
            if (exitCode == 0)
            {
                keeping.Kept!.Keep("", Encoding.UTF8.GetBytes(said.ToString()));
            }

            return exitCode;
        });

    /// <summary>
    /// Writes what the last <c>nanyx</c> <paramref name="command"/> of <paramref name="path"/> with
    /// <paramref name="options"/> wrote to standard output, if it was kept and nothing it was made from has changed
    /// (see <see cref="KeepingOutputIn"/>); false when the command is to run. In the compile server nothing is looked
    /// for: its client has looked.
    /// </summary>
    private static bool WroteKept(string command, string[] path, string options)
    {
        if (Shell.Served is not null || KeptRun.TryLoad(Shell.Process, command, path, options) is not var (_, said))
        {
            return false;
        }

        Console.Out.Write(Encoding.UTF8.GetString(said));
        return true;
    }

    /// <summary>A writer that writes to two: the command's own, and one that keeps what it wrote.</summary>
    private sealed class Tee(TextWriter first, TextWriter second) : TextWriter
    {
        public override Encoding Encoding => first.Encoding;

        public override void Write(char value)
        {
            first.Write(value);
            second.Write(value);
        }

        public override void Write(string? value)
        {
            first.Write(value);
            second.Write(value);
        }

        public override void Flush()
        {
            first.Flush();
            second.Flush();
        }
    }
}
