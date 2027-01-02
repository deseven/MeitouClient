using System.Numerics;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// A copied position, independent of the snapshot ring. Faction only prioritises the recipient's squad on the sender.
/// </summary>
internal readonly record struct MotionPoint(CharacterId Id, Vector3 Position, int Faction, byte Remaining = 0)
{
    /// <summary>
    /// Scratch for one pass over the snapshot. Only the resulting array travels with the send.
    /// </summary>
    [ThreadStatic]
    static List<MotionPoint>? s_points;

    /// <summary>
    /// Copies only player positions after the public zone or faction's visibility filter has run.
    /// </summary>
    internal static MotionPoint[] Capture(IReadOnlyList<CharacterSnapshot> characters, MotionPoint[]? previous = null)
    {
        var points = s_points ??= [];
        points.Clear();

        int prior = 0;
        for (int i = 0; i < characters.Count; i++)
        {
            var c = characters[i];
            if (!c.IsPlayer) continue;

            // Public zones are in slot order. Send two more samples after stopping in case the first was lost.
            byte remaining = 3;
            if (previous is not null)
            {
                while (prior < previous.Length && previous[prior].Id.Slot < c.Id.Slot) prior++;

                if (prior < previous.Length && previous[prior].Id == c.Id && previous[prior].Position == c.Position)
                    remaining = (byte)Math.Max(0, previous[prior].Remaining - 1);
            }

            points.Add(new MotionPoint(c.Id, c.Position, c.Faction, remaining));
        }

        return points.ToArray();
    }
}

/// <summary>
/// One absolute, independently usable sample. Missing, stale or truncated packets cannot invalidate a reliable frame.
/// </summary>
internal sealed record MotionPacket(int Epoch, long Tick, int Faction, MotionPoint[] Points)
{
    /// <summary>
    /// Leave space below the initial path MTU for transport headers before discovery.
    /// </summary>
    const int MaxBytes = 960;

    /// <summary>
    /// Writes at most one datagram per client and send. The client's existing zones must still be in the current view.
    /// </summary>
    internal static bool Write(WireWriter writer, ReplicationSend send, int faction, HashSet<int> held, HashSet<int> wanted)
    {
        writer.Reset();
        writer.WriteByte((byte)ServerMessage.Motion);
        writer.WriteVarUInt((ulong)send.Epoch);
        writer.WriteVarUInt((ulong)send.Tick);
        writer.WriteVarInt(faction);
        int header = writer.Length;

        Append(writer, send.RevealedMotion(faction), faction, own: true);
        AppendZones(writer, send, faction, held, wanted, own: true);
        AppendZones(writer, send, faction, held, wanted, own: false);

        return writer.Length > header;
    }

    /// <summary>
    /// Public zone samples exclude masked characters. Private samples above cover only the recipient's own visible sneakers.
    /// </summary>
    static void AppendZones(WireWriter writer, ReplicationSend send, int faction, HashSet<int> held, HashSet<int> wanted, bool own)
    {
        foreach (int zone in wanted)
        {
            if (held.Contains(zone) && !Append(writer, send.ZoneMotion(zone), faction, own)) break;
        }
    }

    /// <summary>
    /// Reserve two ID varints and nine position bytes before starting a record.
    /// </summary>
    static bool Append(WireWriter writer, MotionPoint[] points, int faction, bool own)
    {
        foreach (var point in points)
        {
            if (point.Remaining == 0 || (point.Faction == faction) != own) continue;
            if (writer.Length > MaxBytes - 29) return false;

            writer.WriteCharacterId(point.Id);
            writer.WritePosition(point.Position);
        }

        return true;
    }

    /// <summary>
    /// Parse the bounded message completely before publishing any sample.
    /// </summary>
    internal static MotionPacket Read(WireReader reader)
    {
        ulong epoch = reader.ReadVarUInt();
        ulong tick = reader.ReadVarUInt();
        long faction = reader.ReadVarInt();
        if (epoch > int.MaxValue || tick > long.MaxValue || faction is < 0 or > int.MaxValue)
            throw new WireException("Invalid motion packet header.");

        Span<MotionPoint> points = stackalloc MotionPoint[IConnection.MaxUnreliableBytes / 11];
        int count = 0;
        while (reader.Remaining > 0)
        {
            if (count == points.Length) throw new WireException("Excess motion records.");

            points[count++] = new MotionPoint(reader.ReadCharacterId(), reader.ReadPosition(), -1);
            reader.AlignToByte();
        }

        return new MotionPacket((int)epoch, (long)tick, (int)faction, points[..count].ToArray());
    }
}
