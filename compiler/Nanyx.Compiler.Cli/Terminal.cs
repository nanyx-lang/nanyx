using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>
/// What a terminal that a writer reaches can show: whether it takes ANSI escapes, whether to colour what is written to
/// it, and its width and height in characters.
/// </summary>
internal sealed record Screen(bool Escapes, bool Colour, Func<(int Width, int Height)> Size);

/// <summary>
/// Whether what the CLI writes reaches a terminal, and what that terminal can show (see <see cref="Screen"/>): the
/// process's stdout and stderr when they are terminals, and any writer given a screen with <see cref="Show"/>.
/// </summary>
internal static class Terminal
{
    private static readonly ConditionalWeakTable<TextWriter, Screen> Screens = new();
    private static readonly Lazy<Screen> ConsoleOut = new(() => ConsoleScreen(StandardOutput));
    private static readonly Lazy<Screen> ConsoleError = new(() => ConsoleScreen(StandardError));
    private const int StandardOutput = -11;
    private const int StandardError = -12;

    /// <summary>
    /// Says that what is written to <paramref name="writer"/> reaches a terminal that can show what
    /// <paramref name="screen"/> says, as a writer that forwards to another process's terminal does.
    /// </summary>
    public static void Show(TextWriter writer, Screen screen) => Screens.AddOrUpdate(writer, screen);

    /// <summary>
    /// The terminal <paramref name="writer"/> reaches: the screen it was given (see <see cref="Show"/>), or the console's
    /// when it is the process's stdout or stderr and that stream is a terminal rather than a file or a pipe; otherwise
    /// none.
    /// </summary>
    public static Screen? ScreenOf(TextWriter writer) =>
        Screens.TryGetValue(writer, out var screen) ? screen
        : writer == Console.Out && !Console.IsOutputRedirected ? ConsoleOut.Value
        : writer == Console.Error && !Console.IsErrorRedirected ? ConsoleError.Value
        : null;

    /// <summary>Whether <paramref name="writer"/> reaches a terminal (see <see cref="ScreenOf"/>).</summary>
    public static bool IsTerminal(TextWriter writer) => ScreenOf(writer) is not null;

    /// <summary>Whether <paramref name="writer"/> reaches a terminal (see <see cref="ScreenOf"/>) that takes ANSI escapes.</summary>
    public static bool TakesEscapes(TextWriter writer) => ScreenOf(writer)?.Escapes ?? false;

    /// <summary>
    /// Whether to colour what is written to <paramref name="writer"/>: it reaches a terminal that takes ANSI escapes, and,
    /// for the console's, the <c>NO_COLOR</c> environment variable is not set (no-color.org).
    /// </summary>
    public static bool InColour(TextWriter writer) => ScreenOf(writer)?.Colour ?? false;

    /// <summary>The width and height in characters of the terminal <paramref name="writer"/> reaches, or a common size
    /// when it reaches none or the console can't say.</summary>
    public static (int Width, int Height) Size(TextWriter writer) => ScreenOf(writer)?.Size() ?? (80, 24);

    /// <summary>The console's screen for <paramref name="stream"/>, the process's stdout or stderr, which is a terminal:
    /// on Windows, virtual terminal processing is turned on first.</summary>
    private static Screen ConsoleScreen(int stream)
    {
        var escapes = ConsoleTakesEscapes(stream);
        return new Screen(escapes, escapes && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")), ConsoleSize);
    }

    private static bool ConsoleTakesEscapes(int stream)
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        const uint VirtualTerminalProcessing = 0x0004;
        var handle = GetStdHandle(stream);
        return GetConsoleMode(handle, out var mode)
            && ((mode & VirtualTerminalProcessing) != 0 || SetConsoleMode(handle, mode | VirtualTerminalProcessing));
    }

    private static (int Width, int Height) ConsoleSize()
    {
        try
        {
            return (Math.Max(Console.WindowWidth, 20), Math.Max(Console.WindowHeight, 3));
        }
        catch (IOException)
        {
            return (80, 24);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr handle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr handle, uint mode);
}
