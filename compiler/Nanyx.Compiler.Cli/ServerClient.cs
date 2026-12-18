using System.Collections;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using NyxCompiler;

/// <summary>
/// Where the compile server listens (see <see cref="CompileServer"/>): a Unix domain socket in a directory only the user
/// can read, named by the compiler's version and its binary's path, so that two compilers never share a server.
/// </summary>
internal static class ServerSocket
{
    /// <summary>The directory the socket is in: <c>$XDG_RUNTIME_DIR/nanyx</c>, or else <c>~/.nanyx/server</c>, and
    /// <c>%LOCALAPPDATA%\nanyx\server</c> on Windows.</summary>
    internal static string Directory()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nanyx", "server");
        }

        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return string.IsNullOrEmpty(runtime)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nanyx", "server")
            : Path.Combine(runtime, "nanyx");
    }

    /// <summary>The binary this process runs: the <c>nanyx</c> executable, or none when it runs under <c>dotnet</c>, as
    /// the tests and <c>dotnet run</c> run it.</summary>
    internal static string? Binary()
    {
        var path = Environment.ProcessPath;
        return path is not null && Path.GetFileNameWithoutExtension(path) == "nanyx" ? path : null;
    }

    /// <summary>When the binary was last written, which a server that sees it change stops for.</summary>
    internal static DateTime BinaryStamp() => Binary() is { } binary ? File.GetLastWriteTimeUtc(binary) : default;

    /// <summary>The socket's path: <c>nanyx-0.82.0-1a2b3c4d5e6f.sock</c>, the version and a hash of the binary's path.</summary>
    /// <paramref name="directory"/> is the directory it is in, <see cref="Directory"/> unless a test gives its own.
    internal static string SocketPath(string? directory = null)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Binary() ?? AppContext.BaseDirectory)))[..12];
        return Path.Combine(directory ?? Directory(), $"nanyx-{Toolchain.version}-{hash}.sock");
    }

    /// <summary>
    /// A socket listening at <see cref="SocketPath"/>; none when another server already listens there. A socket file
    /// that nothing listens at, left by a server that didn't stop cleanly, is replaced.
    /// </summary>
    internal static Socket? Listen()
    {
        var path = SocketPath();
        var directory = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows())
        {
            System.IO.Directory.CreateDirectory(directory);
        }
        else
        {
            System.IO.Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        if (File.Exists(path))
        {
            using (var other = Connect())
            {
                if (other is not null)
                {
                    return null;
                }
            }

            File.Delete(path);
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(16);
            return listener;
        }
        catch (SocketException)
        {
            // Another server bound the socket first.
            listener.Dispose();
            return null;
        }
    }

    /// <summary>A connection to the server listening at <see cref="SocketPath"/>, in <paramref name="directory"/> when
    /// given; none when none does.</summary>
    internal static Socket? Connect(string? directory = null)
    {
        var path = SocketPath(directory);
        if (!File.Exists(path))
        {
            return null;
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Connect(new UnixDomainSocketEndPoint(path));
            return socket;
        }
        catch (SocketException)
        {
            socket.Dispose();
            return null;
        }
    }

    /// <summary>Where a server that crashes says why, as it has no terminal: <c>server.log</c>, beside its socket.</summary>
    internal static string CrashLog() => Path.Combine(Directory(), "server.log");

    /// <summary>Removes the socket's file, as the server stops.</summary>
    internal static void Remove()
    {
        try
        {
            File.Delete(SocketPath());
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>
/// Sends a command to the compile server (see <see cref="CompileServer"/>) rather than run it in this process, which
/// would start cold: <c>nanyx check</c>, <c>build</c> and <c>test</c> ask it first. When no server is listening, it
/// starts one for the next command, and the command runs here.
/// </summary>
internal static class ServerClient
{
    /// <summary>
    /// Runs this process's command in the compile server, giving its exit code in <paramref name="exitCode"/>; false,
    /// and the command runs here, when this process is the server, the server is turned off (see <see cref="Wanted"/>),
    /// or none is listening, or it stopped before it began the command.
    /// </summary>
    internal static bool TryRun(bool noServer, out int exitCode, Func<string[], string[], byte[], int>? program = null)
    {
        exitCode = 0;
        if (noServer || !Wanted())
        {
            return false;
        }

        using var socket = ServerSocket.Connect();
        if (socket is null)
        {
            Start();
            return false;
        }

        using var stream = new NetworkStream(socket, ownsSocket: false);
        var request = new ServerRequest(
            ServerRequestKind.Run,
            Environment.GetCommandLineArgs()[1..],
            Environment.CurrentDirectory,
            Variables(),
            Terminal.ScreenOf(Console.Out),
            Terminal.ScreenOf(Console.Error),
            Console.Error.Encoding);
        try
        {
            request.Write(stream);
        }
        catch (IOException)
        {
            return false;
        }

        var declined = false;
        if (Copy(stream, Console.Out, Console.Error, out exitCode, program, () => declined = true))
        {
            return true;
        }

        // The server left the command to this process; or it stopped for a new build of the compiler, whose server the
        // next command finds.
        if (!declined)
        {
            Start();
        }

        return false;
    }

    /// <summary>
    /// Whether to use the compile server: not in the server itself, nor when <c>NANYX_SERVER</c> is <c>0</c>, nor when
    /// <c>CI</c> is set, as CI services set it, nor when stderr is not a terminal, as a script's run of <c>nanyx</c> is
    /// not, unless <c>NANYX_SERVER</c> is <c>1</c>, as an editor that reads the command's output sets it, nor when the CLI
    /// runs under <c>dotnet</c> rather than as <c>nanyx</c>.
    /// </summary>
    internal static bool Wanted() =>
        !CompileServer.IsServing
        && Environment.GetEnvironmentVariable("NANYX_SERVER") is var setting && setting != "0"
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))
        && (setting == "1" || Terminal.IsTerminal(Console.Error))
        && ServerSocket.Binary() is not null;

    /// <summary>
    /// Starts a compile server in the background, for the next command to find, and doesn't wait for it. It must hold
    /// none of this process's handles: one that held its stdout, a pipe when the command's output is piped, would keep the
    /// pipe open after the command ends, and what reads it would wait for the server to stop. On Windows a process started
    /// with its streams redirected inherits every handle this one can pass on, the shell's pipe among them, so the server
    /// is started through the shell there, which passes none, in a hidden window. Elsewhere its streams are its own pipes,
    /// and this process's other descriptors are closed when it starts.
    /// </summary>
    private static void Start()
    {
        var binary = ServerSocket.Binary()!;
        try
        {
            LongLived.Starting(() =>
            {
                using var server = Process.Start(OperatingSystem.IsWindows()
                    ? new ProcessStartInfo(binary, ["server", "start"])
                    {
                        UseShellExecute = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        WorkingDirectory = Path.GetTempPath()
                    }
                    : new ProcessStartInfo(binary, ["server", "start"])
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        WorkingDirectory = Path.GetTempPath()
                    });
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            // The command runs here all the same.
        }
    }

    /// <summary>
    /// Copies the server's frames to <paramref name="output"/> and <paramref name="error"/>, this process's stdout and
    /// stderr, until the exit code; false when the server closed the connection before its first frame, as one that has
    /// stopped for a new build does, or left the command to this process (<paramref name="declined"/> is told), so the
    /// command runs here. A program the server built for a <c>run</c> is run by <paramref name="program"/>, given its
    /// arguments, the directories it may use and its WebAssembly; the command is the program's from then on, and ends
    /// with its exit code even if the connection doesn't last until the server's.
    /// </summary>
    internal static bool Copy(Stream stream, TextWriter output, TextWriter error, out int exitCode, Func<string[], string[], byte[], int>? program = null, Action? declined = null)
    {
        exitCode = 1;
        var ran = 0;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var begun = false;
        var handedOver = false;
        while (true)
        {
            byte kind;
            try
            {
                kind = reader.ReadByte();
            }
            catch (Exception ex) when (ex is EndOfStreamException or IOException)
            {
                if (!begun)
                {
                    return false;
                }

                if (handedOver)
                {
                    exitCode = ran;
                    return true;
                }

                error.WriteLine($"The compile server stopped before the command ended: run it again, or with --no-server.{CrashSaid()}");
                return true;
            }

            begun = true;
            switch (kind)
            {
                case ServerFrames.Out:
                    output.Write(reader.ReadString());
                    output.Flush();
                    break;
                case ServerFrames.Error:
                    error.Write(reader.ReadString());
                    error.Flush();
                    break;
                // The program a `run` built, which runs here, where its input and its terminal are; the command ends with
                // its exit code, unless the server's says the command failed.
                case ServerFrames.Program:
                    var (arguments, directories, wasm) = ServerFrames.ReadProgram(reader);
                    ran = program?.Invoke(arguments, directories, wasm) ?? 0;
                    handedOver = true;
                    break;
                // The server wrote nothing, and the command runs here.
                case ServerFrames.Decline:
                    declined?.Invoke();
                    return false;
                case ServerFrames.Exit:
                    exitCode = reader.ReadInt32();
                    exitCode = exitCode == 0 ? ran : exitCode;
                    return true;
            }
        }
    }

    /// <summary>
    /// Where the log is that says why the server stopped, when it crashed in the last minute; nothing when it didn't, as
    /// one that is stopped from outside doesn't.
    /// </summary>
    private static string CrashSaid()
    {
        var log = ServerSocket.CrashLog();
        return File.Exists(log) && DateTime.UtcNow - File.GetLastWriteTimeUtc(log) < TimeSpan.FromMinutes(1)
            ? $" It said why in {log}."
            : "";
    }

    /// <summary>This process's environment variables.</summary>
    private static Dictionary<string, string> Variables()
    {
        var variables = new Dictionary<string, string>();
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            variables[(string)entry.Key] = (string?)entry.Value ?? "";
        }

        return variables;
    }
}
