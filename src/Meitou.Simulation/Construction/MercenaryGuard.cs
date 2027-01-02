using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Construction;

/// <summary>
/// An outpost can retain its hired base defenders after the term bought in dialogue. Keep the original deadline so opting out
/// never forfeits paid time and opting back in cannot recover an expired band still stored off screen.
/// </summary>
internal static class MercenaryGuard
{
    /// <summary>
    /// Daily cost per squad on the server's upkeep clock. Zero disables retention.
    /// </summary>
    internal static int Rate(World world) => world.Settings.Server?.MercenaryUpkeepFor(world.Players.Mode) ?? 0;

    /// <summary>
    /// Whether a loaded base defence can continue beyond its paid term.
    /// </summary>
    internal static bool Retained(World world, Blackboard board) =>
        board is { Contract.Signal: AiSystem.DefendBaseSignal, PhaseContract: false, EmployerTurned: false }
        && Retained(world, board.ContractTown.PlayerTown, board.ContractEnd);

    /// <summary>
    /// The same decision for a stored band, including a save's unresolved outpost reference.
    /// </summary>
    internal static bool Retained(World world, AiSave contract) =>
        Defence(world, contract) && Retained(world, PlatoonContracts.MissionTownOf(world, contract).PlayerTown, contract.ContractEnd);

    /// <summary>
    /// Compare at the saved contract deadline's precision (PLATOON jobhr), so a reload cannot reverse a last-minute renewal.
    /// </summary>
    static bool Retained(World world, int number, double end) =>
        number > 0 && Rate(world) > 0 && world.Buildings.FindTown(number) is { KeepMercenaries: true } town
        && (float)town.KeepMercenariesSince <= (float)end && TownLookup.IsActiveOutpost(world, town);

    /// <summary>
    /// Bodyguards, campaign allies and other temporary contracts never become paid outpost guards.
    /// </summary>
    internal static bool Defence(World world, AiSave ai) =>
        ai is { Phase: false, Contract: { } id } && world.SystemOf<PopulationSystem>()?.Data.Ai.Package(id)?.Signal == AiSystem.DefendBaseSignal;

    /// <summary>
    /// Bands protecting each outpost and the subset whose initial contract has ended. Resident squads need not have a platoon
    /// until their first unload. Loaded platoons leave their saved copy behind, so only read it off screen.
    /// </summary>
    internal static IReadOnlyDictionary<int, (int Bands, int Due)> Counts(World world)
    {
        var counts = new Dictionary<int, (int Bands, int Due)>();
        if (Rate(world) <= 0 || world.SystemOf<PopulationSystem>() is not { } population) return counts;

        foreach (var squad in world.Squads.All)
        {
            if (squad.Dead || squad.Ai is { EmployerTurned: true }) continue;
            if (squad.Ai is { } board && board.Contract?.Signal != AiSystem.DefendBaseSignal) continue;
            if (AiSave.OfSquad(squad) is not { } ai || !Defence(world, ai)) continue;
            if (!PopulationSystem.AllDead(world, squad)) Add(world, counts, ai);
        }

        foreach (var platoon in world.Platoons.All)
        {
            if (platoon.Dead || platoon.State == PlatoonState.Loaded || platoon.Stored is { Members.Count: 0 }) continue;
            if (PlatoonContracts.AiOf(world, platoon) is not { } ai || !Defence(world, ai)) continue;
            if (population.HasLivingToKeep(world, platoon)) Add(world, counts, ai);
        }

        foreach (var band in population.StoredWildBands)
        {
            if (band.Stored.Ai is not { } ai || !Defence(world, ai)) continue;
            if (band.Stored.Members.Any(m => m.Cold.Medical is not { Dead: true })) Add(world, counts, ai);
        }

        return counts;
    }

    /// <summary>
    /// Daily wages in town order. Share the same amounts between a founding quote and the upkeep ledger.
    /// </summary>
    internal static IEnumerable<(PlayerTown Town, long Wages)> Charges(World world, int faction,
        IReadOnlyDictionary<int, (int Bands, int Due)> counts)
    {
        if (counts.Count == 0) yield break;

        long rate = Rate(world);
        foreach (var town in world.Buildings.Towns)
        {
            if (!town.KeepMercenaries || town.Owner != faction) continue;

            int due = counts.GetValueOrDefault(town.Number).Due;
            if (due > 0) yield return (town, rate * due);
        }
    }

    /// <summary>
    /// Count a living band once under its actual mission town, including while it marches there.
    /// </summary>
    static void Add(World world, Dictionary<int, (int Bands, int Due)> counts, AiSave ai)
    {
        int number = PlatoonContracts.MissionTownOf(world, ai).PlayerTown;
        if (world.Buildings.FindTown(number) is not { } town || !TownLookup.IsActiveOutpost(world, town)) return;

        bool due = world.GameHours >= ai.ContractEnd;
        if (due && !Retained(world, number, ai.ContractEnd)) return;

        var (bands, owing) = counts.GetValueOrDefault(number);
        counts[number] = (bands + 1, owing + (due ? 1 : 0));
    }
}
