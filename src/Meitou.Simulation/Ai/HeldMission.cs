using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// The town a squad's running package set out for, with the package's <paramref name="Class"/>: what its platoon keeps while the squad is out of the
/// world (<see cref="TownStay"/>) and a save holds as <c>mission town</c>. The next start of that class takes it in place of a new one, as the
/// original's load puts the saved hand over the start's (<c>FUN_140272c20</c>, <c>FUN_140269790</c>, <b>Verified</b>). Only of the classes that
/// choose their town (<see cref="Blackboard.RunningMission"/>); the others' is the home town.
/// </summary>
internal readonly record struct HeldMission(PackageClass Class, CampaignTown Town)
{
    /// <summary>
    /// Whether <paramref name="started"/> is the class it was held for; the bar classes share one.
    /// </summary>
    internal bool Fits(PackageClass started) => Class == started || PackageClasses.IsBar(Class) && PackageClasses.IsBar(started);

    /// <summary>
    /// Hashes the town, and the class when it is not a bar package's (so worlds with those alone hash as before).
    /// </summary>
    internal void Hash(ref StateHasher h, int salt)
    {
        h.Add(Town.Site + salt);
        if (PackageClasses.IsBar(Class)) return;

        h.Add((int)Class);
        h.Add(Town.PlayerTown);
    }
}
