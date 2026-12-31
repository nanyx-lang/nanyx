using System.Collections;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Nanyx.Runtime;
using NyxCompiler;

/// <summary>
/// The compile server: a <c>nanyx</c> process that stays up between commands, so that <c>nanyx check</c>, <c>build</c>
/// and <c>test</c> skip starting up and find the compiler's caches full (see <see cref="ServerClient"/>, which sends it
/// commands, and docs/src/content/standard-tools/command-line.md#the-compile-server). It listens on a Unix domain socket
/// (see <see cref="ServerSocket"/>) and runs one command at a time, in the client's directory and environment, with the
/// client's terminal, sending back what the command writes as it writes it, then its exit code.
/// </summary>
internal static class CompileServer
{
    /// <summary>How long the server waits for a command before it exits.</summary>
    internal static readonly TimeSpan IdleLimit = TimeSpan.FromHours(3);

    /// <summary>
    /// How long a command may go on after its client has gone before the server exits, as it can't stop the command
    /// otherwise: the command is told to stop, which ends a test run, but a compile runs to its end.
    /// </summary>
    internal static readonly TimeSpan AbandonedLimit = TimeSpan.FromSeconds(30);

    /// <summary>How long a server that is stopping waits for its clients to read what it sent them and close their
    /// connections.</summary>
    internal static readonly TimeSpan ClosingLimit = TimeSpan.FromSeconds(10);

    /// <summary>The working set past which the server exits after the command it ran, if it can't give memory back
    /// (see <see cref="HoldsTooMuch"/>), rather than keep a compile's peak.</summary>
    internal const long MemoryLimit = 2L * 1024 * 1024 * 1024;

    /// <summary>The working set past which the server gives back what a command left it holding for no reason, before
    /// the next command: half the limit, which a check doesn't reach and a test run of a large package does.</summary>
    internal const long GiveBackFrom = MemoryLimit / 2;

    /// <summary>Whether this process is the compile server, so that the commands it runs don't send themselves to one.</summary>
    internal static bool IsServing { get; private set; }

    // Kept alive while the server runs: a Ctrl+C, or the terminal closing, in the terminal that started it would
    // otherwise end it with the client.
    private static readonly List<PosixSignalRegistration> Ignored = [];

    /// <summary>
    /// Serves commands on the socket until it has been idle for <see cref="IdleLimit"/>, it is stopped, or its binary has
    /// changed; exits at once, with 0, when another server already listens there.
    /// </summary>
    internal static int Serve()
    {
        IsServing = true;
        // The server compiles the same programs again and again, so what inlining makes of each function and its emitted
        // text are kept (see InlineCache and EmitCache), and the tests' engine and each test build compiled for it.
        Transpiler.Wasm.CodeGen.cacheBetweenBuilds();
        Nanyx.Runtime.WasmTester.keepModules = true;
        foreach (var signal in new[] { PosixSignal.SIGINT, PosixSignal.SIGQUIT, PosixSignal.SIGHUP })
        {
            Ignored.Add(PosixSignalRegistration.Create(signal, context => context.Cancel = true));
        }

        using var listener = ServerSocket.Listen();
        if (listener is null)
        {
            return 0;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, crashed) => LogCrash(crashed.ExceptionObject);
        var binary = ServerSocket.BinaryStamp();
        var started = DateTime.UtcNow;
        var removed = false;
        // The connections their clients have not closed yet, which the server waits for before it exits.
        var open = new List<Task>();
        try
        {
            while (true)
            {
                using var idle = new CancellationTokenSource(IdleLimit);
                Socket connection;
                try
                {
                    connection = listener.AcceptAsync(idle.Token).AsTask().GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    return 0;
                }

                // The connection is closed by its client, once it has read what the server sent: closed by the
                // server, it can lose the end of it on Windows.
                using var client = new ClientWatch(connection);
                using var stream = new NetworkStream(connection, ownsSocket: false);
                // A rebuilt compiler is a different compiler: the client runs the command itself and starts a server
                // of the new build, so the socket goes before the client is let go.
                if (ServerSocket.BinaryStamp() != binary)
                {
                    ServerSocket.Remove();
                    listener.Dispose();
                    removed = true;
                    return 0;
                }

                // A connection that asks nothing, as another server's check that this one listens is, is closed.
                if (ServerRequest.TryRead(stream) is not { } request)
                {
                    continue;
                }

                client.Watch();
                open.RemoveAll(closed => closed.IsCompleted);
                open.Add(client.Closed);

                switch (request.Kind)
                {
                    case ServerRequestKind.Stop:
                        ServerFrames.WriteExit(stream, 0);
                        return 0;
                    case ServerRequestKind.Status:
                        ServerFrames.WriteText(stream, ServerFrames.Out, Status(started));
                        ServerFrames.WriteExit(stream, 0);
                        continue;
                }

                if (!Run(request, client, stream) || HoldsTooMuch(WorkingSet, GiveBack, GiveBackFrom, MemoryLimit))
                {
                    return 0;
                }
            }
        }
        finally
        {
            if (!removed)
            {
                ServerSocket.Remove();
            }

            // The clients read what the server sent them before it goes.
            Task.WaitAll([.. open], ClosingLimit);
        }
    }

    private static long WorkingSet()
    {
        using var process = Process.GetCurrentProcess();
        return process.WorkingSet64;
    }

    /// <summary>
    /// Gives the memory a command's garbage took back to the system. Most of what a command leaves in the working set is
    /// not in use: a test run of a 10,000-line package leaves 2.1 GB, of which the collector holds 0.8 GB of garbage
    /// and of room it keeps for the next command, and the native memory of the Wasmtime modules that garbage owns is
    /// freed only when their finalizers run. An aggressive collection is the one that hands the room back, so it is not
    /// what the collector does by itself. It takes a third of a second, after the client has its answer.
    /// </summary>
    private static void GiveBack()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>
    /// Whether the server, whose working set <paramref name="workingSet"/> reads, holds more than
    /// <paramref name="limit"/> after the command it ran, and so exits. One that holds more than
    /// <paramref name="giveBackFrom"/> first gives back what it can with <paramref name="giveBack"/>: a command's peak
    /// is mostly memory nothing uses, and a server that exited for it would make the next command start cold, as every
    /// test run of a large package once did.
    /// </summary>
    internal static bool HoldsTooMuch(Func<long> workingSet, Action giveBack, long giveBackFrom, long limit)
    {
        if (workingSet() <= giveBackFrom)
        {
            return false;
        }

        giveBack();
        return workingSet() > limit;
    }

    /// <summary>Writes <paramref name="crash"/>, which ends the server, to <see cref="ServerSocket.CrashLog"/>, as the
    /// server has no terminal to write it to.</summary>
    private static void LogCrash(object crash)
    {
        try
        {
            File.AppendAllText(
                ServerSocket.CrashLog(),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} The compile server {Toolchain.version} (process {Environment.ProcessId}) stopped: {crash}\n\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>"Compile server 0.82.0, up 2h 3m, 812 MB": what <c>nanyx server status</c> says of a running server.</summary>
    private static string Status(DateTime started)
    {
        var up = DateTime.UtcNow - started;
        var memory = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        return $"Compile server {Toolchain.version} (process {Environment.ProcessId}), up {(int)up.TotalHours}h {up.Minutes}m, {memory} MB\n";
    }

    /// <summary>
    /// Runs <paramref name="request"/>'s command as the CLI would in the client's process, sending what it writes and
    /// its exit code on <paramref name="stream"/>; false when the server must stop after it, as the command threw, which
    /// may have left a cache half-written. A client that goes away, as one stopped with Ctrl+C or killed by an editor
    /// does, stops the command through its shell's <see cref="Shell.Stop"/>, and what it writes from then on goes
    /// nowhere; one that doesn't end within <see cref="AbandonedLimit"/> ends the server.
    /// </summary>
    private static bool Run(ServerRequest request, ClientWatch client, NetworkStream stream)
    {
        var frames = new HeldFrames(stream);
        using var output = new FramedWriter(stream, ServerFrames.Out, frames, request.Encoding);
        using var error = new FramedWriter(stream, ServerFrames.Error, frames, request.Encoding);
        var input = Path.GetTempFileName();
        var (savedOut, savedError, savedDirectory) = (Console.Out, Console.Error, Environment.CurrentDirectory);
        using var abandoned = new CancellationTokenSource();
        using var stopping = client.Gone.Register(() => abandoned.CancelAfter(AbandonedLimit));
        using var leaving = abandoned.Token.Register(() => Environment.Exit(130));
        try
        {
            SetEnvironment(request.Environment);
            Environment.CurrentDirectory = request.Directory;
            Console.SetOut(output);
            Console.SetError(error);
            // Console.SetOut wraps the writer it is given, so the wrapper is shown the client's terminal too.
            foreach (var (writer, screen) in new[] { (output, request.OutScreen), (Console.Out, request.OutScreen), (error, request.ErrorScreen), (Console.Error, request.ErrorScreen) })
            {
                if (screen is not null)
                {
                    Terminal.Show(writer, screen);
                }
            }
            // A `run` gives its program to the client to run, or leaves the whole command to it (see `ProgramHandOff`).
            var handOff = request.Arguments.FirstOrDefault() == "run" ? new ProgramHandOff(frames) : null;
            Shell.Served = new Shell(
                request.Directory,
                Console.Out,
                Console.Error,
                ProgramIo.NewRedirected(input, new FramedStream(output), new FramedStream(error), Variables(request.Environment)))
            {
                HandOff = handOff,
                Stop = client.Gone,
                ChecksOnDisk = true
            };
            int exitCode;
            var threw = false;
            try
            {
                exitCode = nanyx.g.Program.Main(request.Arguments);
            }
            catch (Exception ex)
            {
                // As a process that runs its own command ends on an exception it doesn't catch.
                Console.Error.WriteLine($"Unhandled exception. {ex}");
                exitCode = OperatingSystem.IsWindows() ? unchecked((int)0xE0434352) : 134;
                threw = true;
            }

            Console.Out.Flush();
            Console.Error.Flush();
            leaving.Unregister();
            try
            {
                if (handOff is { Declined: true })
                {
                    ServerFrames.WriteDecline(stream);
                }
                else
                {
                    frames.Release();
                    ServerFrames.WriteExit(stream, exitCode);
                }
            }
            catch (IOException)
            {
                // The client has gone, and with it what the command would have told it.
            }

            return !threw;
        }
        finally
        {
            Shell.Served = null;
            Console.SetOut(savedOut);
            Console.SetError(savedError);
            Environment.CurrentDirectory = savedDirectory;
            File.Delete(input);
        }
    }

    /// <summary>Makes the process's environment variables <paramref name="variables"/>, and only those.</summary>
    private static void SetEnvironment(IReadOnlyDictionary<string, string> variables)
    {
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var name = (string)entry.Key;
            if (!variables.ContainsKey(name))
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }

        foreach (var (name, value) in variables)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    private static Microsoft.FSharp.Collections.FSharpList<Tuple<string, string>> Variables(IReadOnlyDictionary<string, string> variables) =>
        Microsoft.FSharp.Collections.ListModule.OfSeq(variables.Select(pair => Tuple.Create(pair.Key, pair.Value)));
}

/// <summary>
/// A client's connection to the compile server, watched, once its request has been read, for the client closing it, as
/// one that has read all the server sent does, and one stopped with Ctrl+C or killed by an editor does mid-command (see
/// <see cref="Gone"/>). Disposed, the server is done with it: a watched connection is sent the end of the stream, and
/// closed once the client has closed it, rather than at once. A connection closed while what it sent is unread can lose
/// it on Windows, so a client reads all the server sent before the connection goes, even one still running the program a
/// <c>run</c> gave it, after which it reads the command's end.
/// </summary>
internal sealed class ClientWatch : IDisposable
{
    private readonly Socket _connection;
    private readonly CancellationTokenSource _gone = new();

    internal ClientWatch(Socket connection) => _connection = connection;

    /// <summary>Cancelled when the client closes the connection.</summary>
    internal CancellationToken Gone => _gone.Token;

    /// <summary>Done when the client has closed the connection and the server has closed its end.</summary>
    internal Task Closed { get; private set; } = Task.CompletedTask;

    /// <summary>Starts watching, once the request has been read: what the watch reads, the request can't.</summary>
    internal void Watch() => Closed = Task.Run(Watching);

    private void Watching()
    {
        try
        {
            while (_connection.Receive(new byte[1]) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }

        try
        {
            _gone.Cancel();
        }
        finally
        {
            _connection.Dispose();
        }
    }

    /// <summary>Sends the end of the stream, which the client reads after the server's last frame; or closes a connection
    /// that isn't watched.</summary>
    public void Dispose()
    {
        if (Closed.IsCompleted)
        {
            _connection.Dispose();
            return;
        }

        try
        {
            _connection.Shutdown(SocketShutdown.Send);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }
    }
}

/// <summary>What a client asks the compile server to do.</summary>
internal enum ServerRequestKind : byte
{
    /// <summary>Run a command.</summary>
    Run = 1,
    /// <summary>Stop the server.</summary>
    Stop = 2,
    /// <summary>Say whether it runs, and how it is.</summary>
    Status = 3
}

/// <summary>
/// A client's request: what to do, and for a command its arguments, the directory and environment variables it runs
/// in, and the terminal its stdout and stderr reach.
/// </summary>
internal sealed record ServerRequest(
    ServerRequestKind Kind,
    string[] Arguments,
    string Directory,
    IReadOnlyDictionary<string, string> Environment,
    Screen? OutScreen,
    Screen? ErrorScreen,
    Encoding Encoding)
{
    /// <summary>The version of what goes over the socket, which a server checks a request's against.</summary>
    internal const int Protocol = 1;

    /// <summary>Writes the request to <paramref name="stream"/>.</summary>
    internal void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Protocol);
        writer.Write((byte)Kind);
        writer.Write(Arguments.Length);
        foreach (var argument in Arguments)
        {
            writer.Write(argument);
        }

        writer.Write(Directory);
        writer.Write(Environment.Count);
        foreach (var (name, value) in Environment)
        {
            writer.Write(name);
            writer.Write(value);
        }

        WriteScreen(writer, OutScreen);
        WriteScreen(writer, ErrorScreen);
        writer.Write(Encoding.WebName);
        writer.Flush();
    }

    /// <summary>A request read from <paramref name="stream"/>, or none when the connection closed before it was whole.</summary>
    internal static ServerRequest? TryRead(Stream stream)
    {
        try
        {
            return Read(stream);
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException)
        {
            return null;
        }
    }

    /// <summary>Reads a request from <paramref name="stream"/>; one of another protocol is read as a request to stop.</summary>
    internal static ServerRequest Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadInt32() != Protocol)
        {
            return new ServerRequest(ServerRequestKind.Stop, [], "", new Dictionary<string, string>(), null, null, Encoding.UTF8);
        }

        var kind = (ServerRequestKind)reader.ReadByte();
        var arguments = new string[reader.ReadInt32()];
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = reader.ReadString();
        }

        var directory = reader.ReadString();
        var count = reader.ReadInt32();
        var environment = new Dictionary<string, string>(count);
        for (var i = 0; i < count; i++)
        {
            environment[reader.ReadString()] = reader.ReadString();
        }

        var outScreen = ReadScreen(reader);
        var errorScreen = ReadScreen(reader);
        var encoding = EncodingNamed(reader.ReadString());
        return new ServerRequest(kind, arguments, directory, environment, outScreen, errorScreen, encoding);
    }

    private static void WriteScreen(BinaryWriter writer, Screen? screen)
    {
        writer.Write(screen is not null);
        if (screen is not null)
        {
            var (width, height) = screen.Size();
            writer.Write(screen.Escapes);
            writer.Write(screen.Colour);
            writer.Write(width);
            writer.Write(height);
        }
    }

    private static Screen? ReadScreen(BinaryReader reader)
    {
        if (!reader.ReadBoolean())
        {
            return null;
        }

        var escapes = reader.ReadBoolean();
        var colour = reader.ReadBoolean();
        var size = (reader.ReadInt32(), reader.ReadInt32());
        return new Screen(escapes, colour, () => size);
    }

    /// <summary>The encoding named <paramref name="name"/>, as the client's console writes; UTF-8 when the server can't
    /// make it.</summary>
    private static Encoding EncodingNamed(string name)
    {
        try
        {
            return Encoding.GetEncoding(name);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}

/// <summary>
/// What the compile server sends back for a command: frames of text its stdout or stderr was given, in the order
/// written, then one with its exit code. A <c>run</c> may send, among them, the program it built, for the client to run
/// (see <see cref="ProgramHandOff"/>); or, in place of them all, a frame that leaves the command to the client.
/// </summary>
internal static class ServerFrames
{
    internal const byte Out = 1;
    internal const byte Error = 2;
    internal const byte Exit = 3;
    internal const byte Program = 4;
    internal const byte Decline = 5;

    internal static void WriteText(Stream stream, byte kind, string text)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(kind);
        writer.Write(text);
        writer.Flush();
    }

    /// <summary>Writes the program <paramref name="wasm"/>, with the arguments it is run with and the directories it may
    /// read and write.</summary>
    internal static void WriteProgram(Stream stream, IReadOnlyCollection<string> arguments, IReadOnlyCollection<string> directories, byte[] wasm)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Program);
        foreach (var texts in new[] { arguments, directories })
        {
            writer.Write(texts.Count);
            foreach (var text in texts)
            {
                writer.Write(text);
            }
        }

        writer.Write(wasm.Length);
        writer.Write(wasm);
        writer.Flush();
    }

    /// <summary>What <see cref="WriteProgram"/> wrote, read after its kind.</summary>
    internal static (string[] Arguments, string[] Directories, byte[] Wasm) ReadProgram(BinaryReader reader)
    {
        string[] Texts() => Enumerable.Range(0, reader.ReadInt32()).Select(_ => reader.ReadString()).ToArray();
        var arguments = Texts();
        var directories = Texts();
        return (arguments, directories, reader.ReadBytes(reader.ReadInt32()));
    }

    internal static void WriteDecline(Stream stream)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Decline);
        writer.Flush();
    }

    internal static void WriteExit(Stream stream, int exitCode)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Exit);
        writer.Write(exitCode);
        writer.Flush();
    }
}

/// <summary>
/// A writer whose text goes to the client as frames of <c>kind</c> (see <see cref="ServerFrames"/>), each write as it is
/// made, under a lock its stdout and stderr share so that their frames keep the order written.
/// </summary>
internal sealed class FramedWriter(Stream stream, byte kind, HeldFrames frames, Encoding encoding) : TextWriter
{
    public override Encoding Encoding => encoding;

    public override void Write(char value) => Write(value.ToString());

    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        frames.Write(kind, value);
    }
}

/// <summary>
/// The lock a command's stdout and stderr write their frames under, which can hold them: a <c>run</c> may find, once it
/// has built its program, that the client must run the whole command itself (see <see cref="ProgramHandOff"/>), and
/// what it wrote until then would be written twice. Held frames are sent in the order written when they are released,
/// or dropped.
/// </summary>
internal sealed class HeldFrames(Stream stream)
{
    private List<(byte Kind, string Text)>? _held;

    /// <summary>Holds the frames written from now on.</summary>
    internal void Hold()
    {
        lock (this)
        {
            _held ??= [];
        }
    }

    /// <summary>Sends the frames held, and holds no more.</summary>
    internal void Release()
    {
        lock (this)
        {
            var held = _held;
            _held = null;
            foreach (var (kind, text) in held ?? [])
            {
                Send(kind, text);
            }
        }
    }

    /// <summary>Drops the frames held, and those written from now on.</summary>
    internal void Drop()
    {
        lock (this)
        {
            _held = [];
        }
    }

    internal void Write(byte kind, string text)
    {
        lock (this)
        {
            if (_held is { } held)
            {
                held.Add((kind, text));
            }
            else
            {
                Send(kind, text);
            }
        }
    }

    /// <summary>Sends the program a <c>run</c> built, after the frames held.</summary>
    internal void SendProgram(IReadOnlyCollection<string> arguments, IReadOnlyCollection<string> directories, byte[] wasm)
    {
        lock (this)
        {
            Release();
            try
            {
                ServerFrames.WriteProgram(stream, arguments, directories, wasm);
            }
            catch (IOException)
            {
            }
        }
    }

    private void Send(byte kind, string text)
    {
        try
        {
            ServerFrames.WriteText(stream, kind, text);
        }
        catch (IOException)
        {
            // The client has gone, which stops the command (see CompileServer.Run).
        }
    }
}

/// <summary>
/// How a <c>nanyx run</c> the compile server runs for a client ends: the server builds the program, warm, and the client
/// runs it, since the program's input, its terminal and its files are the client's. What the command writes is held
/// until the server knows which: it gives the client the program (<see cref="Give"/>), runs something that needs no
/// program of the client's, as a file's tests (<see cref="Settle"/>), or finds the program is one it can't hand over, as
/// one that is served or runs in a page, and leaves the whole command to the client, with nothing written
/// (<see cref="Decline"/>).
/// </summary>
internal sealed class ProgramHandOff
{
    private readonly HeldFrames _frames;

    internal ProgramHandOff(HeldFrames frames)
    {
        _frames = frames;
        frames.Hold();
    }

    /// <summary>Whether the command was left to the client.</summary>
    internal bool Declined { get; private set; }

    /// <summary>Sends what the command wrote so far: it won't be left to the client.</summary>
    internal void Settle() => _frames.Release();

    /// <summary>Gives the client the program to run, after what the command wrote so far.</summary>
    internal void Give(IReadOnlyCollection<string> arguments, IReadOnlyCollection<string> directories, byte[] wasm) =>
        _frames.SendProgram(arguments, directories, wasm);

    /// <summary>Leaves the command to the client, which runs it as if there were no server.</summary>
    internal void Decline()
    {
        Declined = true;
        _frames.Drop();
    }
}

/// <summary>A stream of bytes a program writes, sent on as text through <paramref name="writer"/>, decoded as UTF-8.</summary>
internal sealed class FramedStream(TextWriter writer) : Stream
{
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Write(byte[] buffer, int offset, int count)
    {
        var chars = new char[_decoder.GetCharCount(buffer, offset, count)];
        var written = _decoder.GetChars(buffer, offset, count, chars, 0);
        writer.Write(chars, 0, written);
    }

    public override void Flush() => writer.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
