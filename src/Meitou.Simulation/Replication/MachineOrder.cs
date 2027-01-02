namespace Meitou.Simulation.Replication;

/// <summary>
/// The global list of site IDs in registry order. Removing a machine shifts the whole suffix. Copy consecutive survivors as one range
/// from the receiver's immutable baseline, including when the receiver skipped sends.
/// </summary>
internal static class MachineOrder
{
    /// <summary>
    /// Zero keeps the baseline. Otherwise the new length plus one precedes forward copies (length, skip) and new sites (zero, ID).
    /// The registry appends new sites and removes in place. Even a reordered list is representable by writing the remaining sites literally.
    /// </summary>
    internal static bool Write(WireWriter writer, IReadOnlyList<object> sites, IReadOnlyList<object>? previous)
    {
        if (ReferenceEquals(sites, previous))
        {
            writer.WriteVarUInt(0);
            return false;
        }

        writer.WriteVarUInt((ulong)sites.Count + 1);
        int start = 0;
        int held = previous?.Count ?? 0;
        int index = 0;

        while (index < sites.Count)
        {
            int from = start;
            while (from < held && !Equals(previous![from], sites[index])) from++;

            if (from == held) break;

            int length = 1;
            while (from + length < held && index + length < sites.Count && Equals(previous![from + length], sites[index + length]))
                length++;

            writer.WriteVarUInt((ulong)length);
            writer.WriteVarUInt((ulong)(from - start));
            index += length;
            start = from + length;
        }

        for (; index < sites.Count; index++)
        {
            writer.WriteVarUInt(0);
            writer.WriteString((string)sites[index]);
        }

        return true;
    }

    /// <summary>
    /// Copies can use each held site at most once. Every other site needs at least a literal marker and a string length.
    /// </summary>
    internal static IReadOnlyList<object> Read(WireReader reader, IReadOnlyList<object>? previous)
    {
        ulong size = reader.ReadVarUInt();
        if (size == 0) return previous ?? throw new WireException("Missing machine order baseline.");

        int held = previous?.Count ?? 0;
        if (size - 1 > (ulong)held + (ulong)reader.Remaining / 2 || size - 1 > int.MaxValue)
            throw new WireException("Machine order exceeds its baseline and payload.");

        var sites = new string[(int)(size - 1)];
        int start = 0;
        int index = 0;
        while (index < sites.Length)
        {
            ulong length = reader.ReadVarUInt();
            if (length == 0)
            {
                sites[index++] = reader.ReadString() ?? throw new WireException("Null machine site.");
                continue;
            }

            ulong skip = reader.ReadVarUInt();
            if (skip > (ulong)(held - start) || length > (ulong)(held - start) - skip || length > (ulong)(sites.Length - index))
                throw new WireException("Invalid machine order range.");

            start += (int)skip;
            for (int i = 0; i < (int)length; i++) sites[index++] = (string)previous![start++];
        }

        return sites;
    }
}
