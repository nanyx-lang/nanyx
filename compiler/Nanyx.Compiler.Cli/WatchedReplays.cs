/// <summary>
/// What <c>nanyx run --watch</c> keeps between the runs it makes of a program that runs once (#3786): the recording of
/// the last run, which the next run, of the changed program, is answered from, so that it reads what the last one read.
/// </summary>
internal sealed class WatchedReplays
{
    /// <summary>The recording of the last run, if there was one that could be recorded.</summary>
    public byte[]? Last { get; set; }
}
