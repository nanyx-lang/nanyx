/// <summary>
/// Garbage collected between the runs of a watching command, and not during them. A build after an edit to a program
/// of 10,000 lines allocates some 420 MB, and the collector, left to itself, stops it for about a tenth of a second
/// to collect, at whatever step the build has reached. A watching command is idle between runs, waiting for a
/// change: so when a run ends it collects then, and the next run starts with all the room the collector gives a
/// process before it collects again, which is more than such a build allocates. A run that allocates more than that
/// is collected during, as before.
/// </summary>
internal static class CollectedBetweenRuns
{
    /// <summary>A run has ended, and the command waits for a change: collects.</summary>
    internal static void Ended() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
}