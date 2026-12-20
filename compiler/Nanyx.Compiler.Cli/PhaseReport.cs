using System.Diagnostics;
using Nanyx;

/// <summary>
/// What <c>--timings</c> writes when a command ends: how long it spent in each phase of its work (see
/// <see cref="Phases"/>), so that where a command's time went can be read without a profiler.
/// </summary>
internal sealed class PhaseReport : IDisposable
{
    private readonly TextWriter _errors;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TimeSpan _starting;

    // Whether a command in this process has said how long the process took to start: the next one, in a compile
    // server or under --watch, didn't wait for it.
    private static bool s_started;

    private PhaseReport(TextWriter errors)
    {
        _errors = errors;
        _starting = s_started || CompileServer.IsServing ? TimeSpan.Zero : DateTime.Now - Process.GetCurrentProcess().StartTime;
        s_started = true;
        Phases.start();
    }

    /// <summary>
    /// Starts timing the phases of the command that writes its errors to <paramref name="errors"/>, if it was given
    /// <c>--timings</c> and no command around it is timed already, as a workspace's is around each member's: the
    /// report is written when what this gives is disposed of. Null otherwise.
    /// </summary>
    public static PhaseReport? Start(TextWriter errors, bool timings) =>
        timings && !Phases.isTiming() ? new PhaseReport(errors) : null;

    /// <summary>
    /// Makes what runs until this is disposed of part of <paramref name="phase"/>, for work that can't be passed to
    /// <see cref="Phases.time"/> as a function.
    /// </summary>
    public static In Within(Phases.Phase phase) => new(Phases.enter(phase));

    /// <summary>A phase entered, which is left when this is disposed of.</summary>
    internal readonly struct In(int outer) : IDisposable
    {
        public void Dispose() => Phases.leave(outer);
    }

    /// <summary>What a phase is called in the report.</summary>
    internal static string NameOf(Phases.Phase phase) =>
        phase.IsPackages ? "reading manifests and packages"
        : phase.IsLibrary ? "loading the standard library"
        : phase.IsParsing ? "parsing"
        : phase.IsChecking ? "checking"
        : phase.IsLinting ? "linting"
        : phase.IsEmitting ? "generating WebAssembly"
        : "running";

    /// <summary>
    /// The report's lines: a heading with the time the command took in all, the process's start included, then each
    /// phase that took 5 ms or more with how long, and what is left over, which no phase covers.
    /// </summary>
    internal static IReadOnlyList<string> Lines(IEnumerable<(string Name, TimeSpan Spent)> phases, TimeSpan starting, TimeSpan running)
    {
        var rows = new List<(string Name, TimeSpan Spent)>();
        if (starting > TimeSpan.Zero)
        {
            rows.Add(("starting the compiler", starting));
        }

        rows.AddRange(phases.Where(phase => phase.Spent >= Shown));
        var total = starting + running;
        var rest = total - rows.Aggregate(TimeSpan.Zero, (sum, row) => sum + row.Spent);
        if (rest >= Shown)
        {
            rows.Add(("everything else", rest));
        }

        var width = rows.Count == 0 ? 0 : rows.Max(row => row.Name.Length);
        return [$"Time by phase, {Seconds(total)} in all:", .. rows.Select(row => $"  {row.Name.PadRight(width)}  {Seconds(row.Spent),6}")];
    }

    // The least time a line is written for: less is written 0.00s.
    private static readonly TimeSpan Shown = TimeSpan.FromMilliseconds(5);

    private static string Seconds(TimeSpan time) => $"{time.TotalSeconds:0.00}s";

    public void Dispose()
    {
        var phases = Phases.stop().Select(phase => (NameOf(phase.Item1), phase.Item2));
        foreach (var line in Lines(phases, _starting, _clock.Elapsed))
        {
            _errors.WriteLine(line);
        }
    }
}
