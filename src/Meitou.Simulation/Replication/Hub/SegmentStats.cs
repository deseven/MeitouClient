namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Peak payloads per queued frame during a hub reporting window. Initial views and zone entries are separate from steady deltas.
/// </summary>
internal sealed class SegmentStats
{
    /// <summary>
    /// Slot zero holds keyframes. The other slots follow the wire segment kinds.
    /// </summary>
    readonly long[] _peak = new long[(int)SegmentKind.BuildingView + 1];

    /// <summary>
    /// Total accepted motion bytes since the last report.
    /// </summary>
    long _motion;

    /// <summary>
    /// Includes motion sent even when the reliable frame is withheld.
    /// </summary>
    internal void NoteMotion(int bytes)
    {
        if (bytes > 0) Interlocked.Add(ref _motion, bytes);
    }

    /// <summary>
    /// Merge the worker's totals after queue admission.
    /// </summary>
    internal void NoteFrame(int[] payloads)
    {
        for (int i = 0; i < payloads.Length; i++)
        {
            if (payloads[i] > 0) Max(ref _peak[i], payloads[i]);
        }
    }

    /// <summary>
    /// Keep a peak shared between the send workers.
    /// </summary>
    internal static void Max(ref long peak, int bytes)
    {
        long seen;
        while (bytes > (seen = Interlocked.Read(ref peak)) && Interlocked.CompareExchange(ref peak, bytes, seen) != seen)
        {
        }
    }

    /// <summary>
    /// Exchange independent counters so concurrent updates belong to this window or the next.
    /// </summary>
    internal string Take()
    {
        long Peak(SegmentKind kind) => Interlocked.Exchange(ref _peak[(int)kind], 0);

        return $"peakB key={Peak(0)} global={Peak(SegmentKind.Global)} zones={Peak(SegmentKind.Zone)} faction={Peak(SegmentKind.Faction)} "
            + $"seat={Peak(SegmentKind.Seat)} events={Peak(SegmentKind.Events)} motionB={Interlocked.Exchange(ref _motion, 0)},";
    }
}
