using System.Runtime;

/// <summary>
/// Garbage collected between the runs of a watching command, and not during them. A build after an edit to a program
/// of 10,000 lines allocates some 420 MB, and the collector, left to itself, stops it for about a tenth of a second
/// to collect, at whatever step the build has reached. A watching command is idle between runs, waiting for a
/// change: so when a run ends it collects then, and asks for the next run's allocations, half as much again as this
/// run's, to be made without a collection (<see cref="GC.TryStartNoGCRegion(long)"/>). A run that allocates more than
/// that is collected during as before.
/// </summary>
internal sealed class CollectedBetweenRuns
{
    /// <summary>The most a run is given to allocate without a collection.</summary>
    private const long Limit = 1024L * 1024 * 1024;

    private long allocatedAtStart = GC.GetTotalAllocatedBytes();

    /// <summary>A run starts.</summary>
    internal void Starting() => allocatedAtStart = GC.GetTotalAllocatedBytes();

    /// <summary>
    /// A run has ended, and the command waits for a change: collects, and has the next run, if it allocates no more
    /// than half as much again as this one did, run without a collection.
    /// </summary>
    internal void Ended()
    {
        var allocated = GC.GetTotalAllocatedBytes() - allocatedAtStart;
        End();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        try
        {
            GC.TryStartNoGCRegion(Math.Min(allocated + allocated / 2, Limit));
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
        {
            // More than the collector can set aside, or a region is in progress: the next run is collected as it goes.
        }
    }

    /// <summary>Lets the collector collect as it will again, as when the command stops.</summary>
    internal void End()
    {
        if (GCSettings.LatencyMode != GCLatencyMode.NoGCRegion)
        {
            return;
        }

        try
        {
            GC.EndNoGCRegion();
        }
        catch (InvalidOperationException)
        {
            // The run allocated more than it was given, and the collector has ended the region itself.
        }
    }
}