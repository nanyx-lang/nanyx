using Consolo;
using NyxCompiler;

internal static partial class CliCommands
{
    /// <summary>
    /// Make a new package: a .nyxp manifest and src/main.nyx, whose @entry prints a greeting, with --host nanyx.http.host answers a request, or with --host nanyx.browser.host is a counter in a web page.
    /// </summary>
    /// <param name="name">The package's name: lower case, with words separated by dots, as in acme.web.</param>
    /// <param name="host">The host the package runs under: nanyx.cli.host, the console host, which is the default; nanyx.http.host, the HTTP host; or nanyx.browser.host, the browser host.</param>
    /// <param name="directory">Where to make it, which must be new or empty; the default is the name's last segment.</param>
    [Consolo("new")]
    public static int New(string name, [Consolo("host")] string? host = null, params string[] directory) => NewIn(Shell.Process, name, directory, host);

    /// <summary>What <c>nanyx new</c> does, run in <paramref name="shell"/>.</summary>
    internal static int NewIn(Shell shell, string name, string[] directory, string? host = null)
    {
        if (!TrySinglePath(shell, directory, out var single))
        {
            return UsageError;
        }

        var created = NewPackage.create(name, host ?? Hosts.consolePackage, Toolchain.version, shell.FullPath(single ?? NewPackage.defaultDirectory(name)));
        if (created.IsError)
        {
            shell.Error.WriteLine(created.ErrorValue);
            return 1;
        }

        shell.Out.WriteLine($"Created {name}: {shell.DisplayPath(created.ResultValue)}");
        return 0;
    }
}
