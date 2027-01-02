using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// A Clans city raid can bring one fresh siege platoon into its assault. Its fighters train once, and bash harder only at the target.
/// </summary>
internal static class CityAssault
{
    /// <summary>
    /// A wave reserved at launch but not yet deployed. A deployed platoon has a nonnegative id.
    /// </summary>
    internal const int Pending = -1;

    /// <summary>
    /// Game hours from the start of the actual assault, excluding the approach and any negotiations.
    /// </summary>
    internal const double DelayHours = 0.5;

    /// <summary>
    /// Extra trained levels for the siege platoon's fresh fighters.
    /// </summary>
    const int Training = 15;

    /// <summary>
    /// Only hostile assault campaigns with an assault package can use the Clans rule.
    /// </summary>
    internal static bool Enabled(World world, CampaignData campaign) =>
        world.Players.Mode == PlayerMode.FreeClans && world.Settings.Server?.CityRaids == true
        && campaign is { IsHostile: true, Key: CampaignKey.AssaultTown, HasPt2: true };

    /// <summary>
    /// Prefer a band already fighting in the raid, then its permitted replacements. Never copy a unique, a trader or a squad with dependants.
    /// </summary>
    internal static IEnumerable<SquadTemplate> Templates(World world, GameDatabase db, CampaignData campaign, CampaignInstance raid)
    {
        var existing = raid.Platoons.Select(id => world.Platoons.Find(id)?.TemplateId);
        var replacements = campaign.SquadsToUse
            .Where(e => e.V0 > 0)
            .Select(e => e.Id);
        var templates = existing.Concat(replacements)
            .Distinct(StringComparer.Ordinal);

        foreach (var id in templates)
        {
            if (id is null || db.Find(id) is not { Type: FcsRecordType.SquadTemplate } record) continue;

            var template = SquadTemplate.From(record);
            if (template.IsTrader || template.Slaves.Count > 0 || template.Prisoners.Count > 0 || template.Housemates.Count > 0)
                continue;
            if (SquadFactory.HasUnique(db, template)) continue;

            yield return template;
        }
    }

    /// <summary>
    /// Called only by the template factory. Stored and saved characters already have their trained stats.
    /// </summary>
    internal static void Train(World world, Squad squad)
    {
        if (squad.PlatoonId < 0 || world.Platoons.Find(squad.PlatoonId)?.Campaign?.SiegePlatoon != squad.PlatoonId) return;

        foreach (var id in squad.Members)
        {
            if (world.Characters.Cold(id.Slot)?.Stats is not { } stats) continue;

            Raise(stats, StatsEnumerated.MeleeAttack);
            Raise(stats, StatsEnumerated.MeleeDefence);
            Raise(stats, StatsEnumerated.Strength);
            Raise(stats, StatsEnumerated.Toughness);
        }
    }

    /// <summary>
    /// Leave unusually high custom levels alone and keep modifiers out of the stored value.
    /// </summary>
    static void Raise(CharacterStats stats, StatsEnumerated stat)
    {
        float level = stats.Stored(stat);
        if (level < CharacterStats.XpCap) stats[stat] = Math.Min(level + Training, CharacterStats.XpCap);
    }

    /// <summary>
    /// Double the final bash damage of the siege platoon against its target's own gates and walls during phase one.
    /// </summary>
    internal static float BashDamage(World world, CharacterCold? attacker, BuildSite? site, float damage)
    {
        if (site is null || attacker is not { IsPlayer: false, SquadId: >= 0 }) return damage;
        if (world.Squads.Find(attacker.SquadId) is not { PlatoonId: >= 0 } squad) return damage;
        if (world.Platoons.Find(squad.PlatoonId)?.Campaign is not { Phase: 1, SiegePlatoon: >= 0 } raid) return damage;
        if (raid.SiegePlatoon != squad.PlatoonId || raid.Enemy != site.Owner) return damage;

        return TownLookup.MemberKey(world.Buildings, site) == raid.Target.PlayerTown ? 2 * damage : damage;
    }
}
