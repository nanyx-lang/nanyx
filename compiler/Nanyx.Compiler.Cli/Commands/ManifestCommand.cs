using Consolo;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Print a package's manifest, for tools outside the compiler, once it is checked.
    /// </summary>
    /// <param name="json">Print it as JSON: a record is an object, a list an array, and a tag such as #error the string "#error". This is the only form so far, so it is needed.</param>
    /// <param name="path">A package's directory or .nyxp manifest; none means the package the current directory is in.</param>
    [Consolo("manifest")]
    public static int PrintManifest([Consolo("json")] bool json = false, params string[] path) =>
        ManifestIn(Shell.Process, json, path);

    /// <summary>What <c>nanyx manifest</c> does, run in <paramref name="shell"/>.</summary>
    internal static int ManifestIn(Shell shell, bool json, string[] path)
    {
        if (!TrySinglePath(shell, path, out var single))
        {
            return UsageError;
        }

        if (!json)
        {
            shell.Error.WriteLine("`nanyx manifest` prints the manifest as JSON, so it needs `--json`: run `nanyx manifest --json`");
            return UsageError;
        }

        if (!TryFindManifest(shell, single, out var manifestPath, out var failed))
        {
            return failed;
        }

        var read = ManifestModule.read(manifestPath);
        if (read.IsError)
        {
            PrintDiagnostics(shell, read.ErrorValue, shell.Error);
            return 1;
        }

        shell.Out.WriteLine(ManifestModule.toJson(read.ResultValue.Value));
        return 0;
    }
}
