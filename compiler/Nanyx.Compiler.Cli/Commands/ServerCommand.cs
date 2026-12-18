using Consolo;

internal static partial class CliCommands
{
    /// <summary>
    /// Start, stop or ask after the compile server, which keeps the compiler warm between commands (see docs/src/content/standard-tools/command-line.md).
    /// </summary>
    /// <param name="action">start (serve commands in this process until idle for 3 hours), stop, or status.</param>
    [Consolo("server")]
    public static int Server(string action) =>
        action == "start" && LongLived.RunAgain() is { } served ? served : ServerIn(Shell.Process, action);

    /// <summary>
    /// <c>nanyx server start</c> serves commands in this process (see <see cref="CompileServer.Serve"/>); <c>stop</c>
    /// stops the server, and <c>status</c> says how it is, or that none is running.
    /// </summary>
    internal static int ServerIn(Shell shell, string action)
    {
        switch (action)
        {
            case "start":
                return CompileServer.Serve();
            case "stop":
            case "status":
                using (var socket = ServerSocket.Connect())
                {
                    if (socket is null)
                    {
                        shell.Out.WriteLine("No compile server is running.");
                        return 0;
                    }

                    using var stream = new System.Net.Sockets.NetworkStream(socket, ownsSocket: false);
                    var kind = action == "stop" ? ServerRequestKind.Stop : ServerRequestKind.Status;
                    new ServerRequest(kind, [], "", new Dictionary<string, string>(), null, null, shell.Out.Encoding).Write(stream);
                    ServerClient.Copy(stream, shell.Out, shell.Error, out var exitCode);
                    if (action == "stop")
                    {
                        shell.Out.WriteLine("Stopped the compile server.");
                    }

                    return exitCode;
                }
            default:
                shell.Error.WriteLine($"Unknown action '{action}': give start, stop or status.");
                return UsageError;
        }
    }
}
