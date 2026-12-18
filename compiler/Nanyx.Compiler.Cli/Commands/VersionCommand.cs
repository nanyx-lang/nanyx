using Consolo;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Print the compiler's version.
    /// </summary>
    [Consolo("--version")]
    public static int PrintVersion() => VersionIn(Shell.Process);

    /// <summary>
    /// Print the release version, the &lt;Version&gt; in Directory.Build.props, such as 0.28.0 (see <c>Toolchain.version</c>).
    /// </summary>
    internal static int VersionIn(Shell shell)
    {
        shell.Out.WriteLine(Toolchain.version);
        return 0;
    }
}
