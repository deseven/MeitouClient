using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Writes the message of one frame (docs/replication.md "Transport and fan-out"): <see cref="ServerMessage.Frame"/>'s byte, then the frame
/// (<see cref="ReplicationFrame"/>: header and segments). One per fan-out thread, reused for each frame.
/// </summary>
sealed class FrameBuilder : IDisposable
{
    /// <summary>
    /// The buffer the message is written in.
    /// </summary>
    readonly WireWriter _writer = new(16 * 1024);

    /// <summary>
    /// Wire payload bytes by kind, with all keyframes counted separately.
    /// </summary>
    internal int[] Payloads { get; } = new int[(int)SegmentKind.BuildingView + 1];

    /// <summary>
    /// Starts a message.
    /// </summary>
    public void Begin(FrameFlags flags, int epoch, long tick)
    {
        Array.Clear(Payloads);
        _writer.Reset();
        _writer.WriteByte((byte)ServerMessage.Frame);
        ReplicationFrame.WriteHeader(_writer, epoch, tick, (byte)flags);
    }

    /// <summary>
    /// Appends a segment.
    /// </summary>
    public void Segment(SegmentKind kind, int key, bool isKeyframe, ReadOnlyMemory<byte> payload) =>
        Append(new FrameSegment(kind, key, isKeyframe, payload), false);

    /// <summary>
    /// Appends a segment of <paramref name="payload"/>, packed or not.
    /// </summary>
    public void Segment(SegmentKind kind, int key, bool isKeyframe, PackedSegment payload) =>
        Append(new FrameSegment(kind, key, isKeyframe, payload.Bytes), payload.IsPacked);

    /// <summary>
    /// Counts compressed bytes without segment headers, once per appended segment.
    /// </summary>
    void Append(FrameSegment segment, bool packed)
    {
        Payloads[segment.Keyframe ? 0 : (int)segment.Kind] += segment.Payload.Length;
        ReplicationFrame.WriteSegment(_writer, segment, packed);
    }

    /// <summary>
    /// Appends a segment that drops a zone.
    /// </summary>
    public void ZoneLeave(int zone) => Segment(SegmentKind.ZoneLeave, zone, false, ReadOnlyMemory<byte>.Empty);

    /// <summary>
    /// The message so far; valid until the next <see cref="Begin"/>.
    /// </summary>
    public ReadOnlySpan<byte> Message => _writer.Written;

    /// <summary>
    /// Gives the buffer back.
    /// </summary>
    public void Dispose() => _writer.Dispose();
}
