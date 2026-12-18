using System.Collections.Concurrent;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;

/// <summary>
/// The browser app an HTTP server serves beside its routes, which its host's <c>client</c> setting names:
/// <c>host = (package = "nanyx.http.host", settings = (client = "../client"))</c>. <c>nanyx build</c> of the server builds
/// it into the server's <c>out/client</c>, and <c>nanyx run</c> serves that at <c>/</c>, wherever no route of the server's
/// matches, and builds it again when it changes, for the page to reload (see <c>WasmServer.serve</c>).
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// How many times each served client has been built in this process, by where it is built: the number its page asks
    /// for to know when to reload, which goes on rising across the restarts of <c>nanyx run --watch</c>, so a page reloads
    /// after one too. Each client counts its own builds, and only those it is served from, so that another build in the
    /// process, of another client or by <c>nanyx build</c>, doesn't tell its page to reload (#3578).
    /// </summary>
    private static readonly ConcurrentDictionary<string, int> clientBuilds = new();

    /// <summary>Where the client of <paramref name="server"/> is built: its <c>out/client</c>.</summary>
    private static string ClientOutput(Package server) => Path.Combine(server.Manifest.Root, "out", "client");

    /// <summary>The full path of the client <paramref name="server"/>'s host's <c>client</c> setting names, if it names one.</summary>
    private static string? ClientOf(Package server) =>
        HostSettings.client(server.Host, server.Manifest.Host, server.Manifest.Root) is { } client ? client.Value : null;

    /// <summary>
    /// Builds <paramref name="client"/>, the client of <paramref name="server"/>, into the server's <c>out/client</c>, its
    /// module and its page beside it, as <c>nanyx build</c> of it writes them, and gives the exit code. A client that isn't
    /// a package under a host whose program runs in a page, as the browser host's does, is an error.
    /// </summary>
    private static int BuildClient(Shell shell, Package server, string client)
    {
        // Its lockfile is brought up to date first, as `nanyx build` of it would.
        if (!TryUpdateLockfile(shell, client, frozen: false, out var failed) || !TryFindPackage(shell, client, null, out var package, out failed))
        {
            return failed;
        }

        if (package.Host is not { } host || !host.Value.RunsInPage)
        {
            shell.Error.WriteLine($"error: {server.Manifest.Name}'s host's `client` names {shell.DisplayPath(client)}, which isn't a browser app: name the directory of a package whose host runs its program in a page, as `nanyx.browser.host` does.");
            return 1;
        }

        return BuildIn(shell, Path.Combine(ClientOutput(server), package.Manifest.Name + ".wasm"), false, [client], core: true);
    }

    /// <summary>
    /// The client the served package at <paramref name="packageRoot"/> serves, if its host names one: built (see
    /// <see cref="BuildClient"/>), and built again, until <paramref name="stop"/> is cancelled, each time a source file or a
    /// manifest of it, or of a local dependency of its that the server doesn't depend on, changes, what the build says
    /// written to <paramref name="report"/>. A change to what the server depends on, the shared library among it, is the
    /// server's to rebuild, as <c>nanyx run --watch</c> does, building its client again too. <paramref name="watching"/> is
    /// what builds it again, to wait for once <paramref name="stop"/> is cancelled, and <paramref name="rebuild"/> builds it
    /// again at once, as a server's reload does, since the server may depend on what the client does. Null when there is no client;
    /// <paramref name="failed"/> when it doesn't build, which is said to <paramref name="report"/>.
    /// </summary>
    private static ClientSite? ServedClient(Shell shell, string? packageRoot, Action<string> report, CancellationToken stop, out Task? watching, out Action? rebuild, out bool failed)
    {
        watching = null;
        rebuild = null;
        failed = false;
        var quiet = shell with { Out = TextWriter.Null, Error = TextWriter.Null };
        if (packageRoot is null || !TryFindPackage(quiet, packageRoot, null, out var server, out _) || ClientOf(server) is not { } client)
        {
            return null;
        }

        // What the build says is said in one piece, between what the server says.
        int Build()
        {
            var said = new StringWriter();
            var built = BuildClient(shell with { Out = said, Error = said }, server, client);
            if (said.ToString().TrimEnd() is { Length: > 0 } text)
            {
                report(text);
            }

            return built;
        }

        // A build is counted once what it says is said: a page that sees the number rise, or a test, finds it written.
        var output = ClientOutput(server);
        void Counted() => clientBuilds.AddOrUpdate(output, 1, (_, builds) => builds + 1);
        void Rebuild()
        {
            var built = Build() == 0;
            report(built ? "Built the client again: the page reloads." : "The client's build failed, so the page keeps the last one.");
            if (built)
            {
                Counted();
            }
        }

        if (Build() != 0)
        {
            failed = true;
            return null;
        }

        Counted();

        IEnumerable<string> ClientRoots()
        {
            var serverRoots = WatchedRoots(shell, server).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return TryFindPackage(quiet, client, null, out var package, out _)
                ? WatchedRoots(shell, package).Where(root => !serverRoots.Contains(root))
                : [client];
        }

        rebuild = Rebuild;
        var watcher = new SourceWatcher(ClientRoots());
        watching = Task.Run(() =>
        {
            using (watcher)
            {
                while (watcher.NextChange(stop) is not null)
                {
                    Rebuild();
                    watcher.Watch(ClientRoots());
                }
            }
        });
        return new ClientSite(output, FuncConvert.FromFunc(() => clientBuilds.GetValueOrDefault(output)));
    }
}
