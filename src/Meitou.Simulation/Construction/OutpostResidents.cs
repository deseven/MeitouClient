using Meitou.Data.Gameplay;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Construction;

/// <summary>
/// A bought, gifted or rented house gives its current holder resident access in that outpost. An inn bed grants only its own rental rights.
/// </summary>
internal sealed class OutpostResidents
{
    #region Membership

    /// <summary>
    /// Machine lists also depend on sharing permissions, treaties and the server's frozen factions.
    /// </summary>
    internal readonly record struct AccessStamp(long Layout, long Access, long Towns, int Players, int Sides, long Frozen);

    /// <summary>
    /// Plot ownership changes with the layout. Published together so parallel readers never see a partially updated index.
    /// </summary>
    sealed record Plots(long Layout, long Towns, int Players, Dictionary<int, HashSet<int>> ByTown, Dictionary<int, HashSet<int>> ByFaction);

    /// <summary>
    /// Last complete index, rebuilt on demand. The sliced town panel scan can lag a lease or property transfer.
    /// </summary>
    volatile Plots? _plots;

    /// <summary>
    /// Only one worker walks the buildings after a change.
    /// </summary>
    readonly Lock _refresh = new();

    /// <summary>
    /// Revisions that can change shared access without changing the machine itself.
    /// </summary>
    internal static AccessStamp Stamp(World world) =>
        new(world.Buildings.LayoutRevision, world.Buildings.RegisteredAccessRevision, world.Buildings.TownsRevision,
            world.Players.Version, world.Players.Relations?.SidesRevision ?? -1, world.Offline.FrozenRevision);

    /// <summary>
    /// Holders of complete houses belonging to the town by membership. No nearest-town fallback.
    /// </summary>
    Plots Membership(World world)
    {
        var reg = world.Buildings;
        var plots = _plots;
        if (Current(plots, world)) return plots!;

        lock (_refresh)
        {
            plots = _plots;
            if (Current(plots, world)) return plots!;

            var byFaction = new Dictionary<int, HashSet<int>>();
            TownLookup.CollectPlotOutposts(world, byFaction, 0, reg.All.Count);
            var byTown = new Dictionary<int, HashSet<int>>();
            foreach (var (faction, towns) in byFaction)
            {
                foreach (int town in towns)
                {
                    if (!byTown.TryGetValue(town, out var holders)) byTown[town] = holders = [];
                    holders.Add(faction);
                }
            }

            return _plots = new Plots(reg.MembershipRevision, reg.TownsRevision, world.Players.Version, byTown, byFaction);
        }
    }

    /// <summary>
    /// Ownership, completion, hibernation and building membership all change the layout revision.
    /// </summary>
    static bool Current(Plots? plots, World world) =>
        plots is not null && plots.Layout == world.Buildings.MembershipRevision && plots.Towns == world.Buildings.TownsRevision
        && plots.Players == world.Players.Version;

    /// <summary>
    /// Only buildings owned by the outpost's active founding faction can provide communal services.
    /// </summary>
    static HashSet<int>? Residents(World world, BuildSite site)
    {
        if (!world.Landlords || !site.Complete || site.Destroyed || site.Hibernated || site.Carried is not null) return null;
        if (TownLookup.MemberTown(world, site) is not { Twin: false } town || town.Owner != site.Owner) return null;
        if (world.Players.Of(town.Owner) is not { Exists: true, Dissolved: false }) return null;

        return world.Buildings.Residents.Membership(world).ByTown.GetValueOrDefault(town.Number);
    }

    /// <summary>
    /// Towns where the faction currently holds an active plot, excluding inn stays.
    /// </summary>
    internal static IReadOnlySet<int>? PlotTowns(World world, int faction) =>
        world.Landlords ? world.Buildings.Residents.Membership(world).ByFaction.GetValueOrDefault(faction) : null;

    /// <summary>
    /// Skip resident gate searches for factions without any current plot.
    /// </summary>
    internal static bool HasPlot(World world, int faction) => Active(world, faction) && PlotTowns(world, faction) is not null;

    /// <summary>
    /// Frozen residents cannot keep a town running on their own.
    /// </summary>
    static bool Active(World world, int faction) =>
        !world.Offline.Frozen(faction) && world.Players.Of(faction) is { Exists: true, Dissolved: false };

    #endregion

    #region Passage

    /// <summary>
    /// A resident can cross the town gates. A workshop still needs entry permission. Public doors respect their lock.
    /// </summary>
    internal static bool Passes(World world, string building, int faction, bool locked = true)
    {
        if (world.Buildings.Find(building) is not { } site || faction == site.Owner || !Active(world, faction)) return false;
        if (Residents(world, site)?.Contains(faction) != true) return false;
        if (TownLookup.IsGate(world, site)) return true;

        var tier = site.EntryAccess;
        if (tier == AccessTier.Public) return !locked && HasWorkshop(world, site, faction);

        return tier != AccessTier.Private && world.Players.Relations?.AllowsAccess(tier, faction, site.Owner) == true;
    }

    /// <summary>
    /// Public entry is the default. Keep other frozen houses shut unless their owner explicitly shared a workstation inside.
    /// </summary>
    static bool HasWorkshop(World world, BuildSite house, int faction)
    {
        foreach (var site in world.Buildings.OwnedBy(house.Owner))
        {
            if (site.UseAccess == AccessTier.Private || world.Buildings.TownRoot(site) != house) continue;
            if (SharedWorkshop(world, site, faction)) return true;
        }

        return false;
    }

    #endregion

    #region Facilities

    /// <summary>
    /// A resident needs the owner's normal use permission at this particular site, including any inn rental exclusion.
    /// </summary>
    internal static bool MayShare(World world, BuildSite site, int faction) =>
        site.UseAccess != AccessTier.Private && faction != site.Owner && Active(world, faction)
        && world.Players.MayUseSite(faction, site) && Residents(world, site)?.Contains(faction) == true;

    /// <summary>
    /// The online resident exception is limited to workstations and their own inputs and outputs. No separate storage, farms or fuel.
    /// </summary>
    static bool Workshop(Machine machine)
    {
        var data = machine.Data;
        return data.IsCrafting || data.IsResearch || data.IsProducer || data.IsFurnace;
    }

    /// <summary>
    /// Whether this resident can continue to use a host's workstation during an offline freeze.
    /// </summary>
    internal static bool SharedWorkshop(World world, BuildSite site, int faction) =>
        MayShare(world, site, faction) && world.Machines.Find(site.Id) is { } machine && Workshop(machine);

    /// <summary>
    /// The actor-specific freeze check for inventory and craft commands. Shared power alone never grants machine access.
    /// </summary>
    internal static bool Blocked(World world, string site, int faction) =>
        world.Offline.FrozenSite(world, site) && (world.Buildings.Find(site) is not { } found || !SharedWorkshop(world, found, faction));

    /// <summary>
    /// A character taking items or selecting a haul destination must still be a member of the permitted faction.
    /// </summary>
    internal static bool MayMoveGoods(World world, string site, CharacterId actor) =>
        world.Characters.TryResolveNext(actor, out int slot) && world.Characters.Cold(slot) is { } worker
        && world.Buildings.Find(site) is { } found && SharedWorkshop(world, found, worker.Faction);

    /// <summary>
    /// Keep wind power and eligible workstations on the same grid while a resident can use them. A frozen owner's fuel and batteries stay put.
    /// </summary>
    internal static bool SuppliesGrid(World world, BuildSite site, Machine machine)
    {
        bool wind = machine.Data is { IsWind: true, IsGenerator: true, Inputs.Count: 0 };
        if (!wind && (site.UseAccess == AccessTier.Private || !Workshop(machine))) return false;
        if (Residents(world, site) is not { } holders) return false;

        foreach (int faction in holders)
        {
            if (Active(world, faction) && (wind || world.Players.MayUseSite(faction, site))) return true;
        }

        return false;
    }

    #endregion
}
