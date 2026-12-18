/// <summary>
/// How <c>nanyx run --debug</c> is reached: on stdin and stdout, with no <paramref name="Port"/>, or on that port of
/// 127.0.0.1, 0 for one the system chooses, written to <paramref name="PortFile"/> if it is given, the program then having
/// this process's standard streams.
/// </summary>
internal sealed record DebugMode(int? Port, string? PortFile)
{
    /// <summary>Whether the debugger has started listening, having written its port to <see cref="PortFile"/>.</summary>
    public bool Listening { get; set; }
}
