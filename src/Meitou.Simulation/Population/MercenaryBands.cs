using System.Collections.Concurrent;
using Meitou.Data.Gameplay;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// Server bar multipliers captured before a town goes to the build thread. Zero and one both keep the original roll.
/// </summary>
internal readonly record struct MercenaryRates(int Spawns, int Size)
{
    /// <summary>
    /// The running world's settings, including a save's choice of multiplayer mode.
    /// </summary>
    internal static MercenaryRates Of(World world)
    {
        if (world.Settings.Server is not { } server) return default;

        var mode = world.Players.Mode;
        return new MercenaryRates(server.MercenarySpawnsFor(mode), server.MercenarySizeFor(mode));
    }

    /// <summary>
    /// First population and later refills share these rolls. Each extra draw gives towns that rolled no mercenaries another chance to host them.
    /// </summary>
    internal int Count(RecordLink entry, int site, int index, ulong seed)
    {
        ulong key = Rng.Mix(SeedSalts.BarSquad ^ (ulong)site << 40 ^ (ulong)index << 20 ^ 0xFFFFF);
        int count = PopulationSystem.BarCount(entry.V0, entry.V1, seed, key);
        for (int i = 1; i < Spawns; i++)
            count += PopulationSystem.BarCount(entry.V0, entry.V1, seed, Rng.Mix(key ^ (uint)i));

        return count;
    }

    /// <summary>
    /// Reinforce the rolled escorts, leaving the captain, animals and any attached squads alone. New positions also give each fighter a fresh look.
    /// </summary>
    internal SquadPlan Reinforce(SquadPlan plan)
    {
        if (Size <= 1) return plan;

        var members = plan.Members.ToList();
        foreach (var member in plan.Members)
        {
            if (member.Role == SquadRole.Leader || member.IsAnimal) continue;

            for (int i = 1; i < Size; i++)
                members.Add(member with { Index = members.Count, Offset = SquadFactory.Offset(members.Count) });
        }

        return plan with { Members = members };
    }
}

/// <summary>
/// Hireable bar bands are identified by their captain's dialogue. Both the town builder and the server's refill check read this catalogue.
/// </summary>
internal sealed class MercenaryBands(PopulationData data)
{
    /// <summary>
    /// Whether a template offers a contract and can safely be multiplied.
    /// </summary>
    readonly record struct Band(bool OffersContract, bool Scalable);

    /// <summary>
    /// Immutable template data shared across the simulation and population build threads.
    /// </summary>
    readonly ConcurrentDictionary<string, Band> _bands = new(StringComparer.Ordinal);

    /// <summary>
    /// Hireable captains and their squads stay in the bar when ordinary recruits expire.
    /// </summary>
    internal bool IsMercenary(SquadTemplate template) => BandOf(template).OffersContract;

    /// <summary>
    /// Apply the server's mercenary rules only to eligible bar entries.
    /// </summary>
    internal MercenaryRates Rates(SquadTemplate template, MercenaryRates rates) =>
        (rates.Spawns > 1 || rates.Size > 1) && BandOf(template).Scalable ? rates : default;

    /// <summary>
    /// Cache classification by template id, including the negative case for ordinary patrons.
    /// </summary>
    Band BandOf(SquadTemplate template)
    {
        if (_bands.TryGetValue(template.Id, out var band)) return band;

        if (template.Leader is not { } leader) return _bands[template.Id] = default;

        var talk = data.Dialogue.SetFor(leader.Id, template.Id, true, false, false);
        bool hireable = talk.OffersContract();
        bool scalable = hireable && !template.IsUnique && template.Slaves.Count == 0 && BarRecruitRespawn.HasEscorts(template)
            && !SquadFactory.HasUnique(data.Db, template) && talk.OffersContract(GuardPackage);

        return _bands[template.Id] = new Band(hireable, scalable);
    }

    /// <summary>
    /// Leave other dialogue contracts alone, including freed slaves travelling with the player.
    /// </summary>
    bool GuardPackage(string id) => data.Ai.Package(id)?.Signal is AiSystem.HiredAllySignal or AiSystem.DefendBaseSignal;
}
