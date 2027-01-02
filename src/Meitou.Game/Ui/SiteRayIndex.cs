using System.Numerics;
using Meitou.Game.Building;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Ui;

/// <summary>
/// Broad phase for the many name tag rays through the same published sites. Only positions and collision reach are shared. Doors, floors and
/// the camera can change without a new list of sites.
/// </summary>
sealed class SiteRayIndex
{
    /// <summary>
    /// Cell width in world units. Larger shapes are checked separately so a single unusual mod building cannot widen every query.
    /// </summary>
    const float CellSize = 512;

    /// <summary>
    /// The immutable list indexed. A moving carrier can change positions without a structural revision.
    /// </summary>
    IReadOnlyList<BuildingSnapshot>? _source;

    /// <summary>
    /// Positions in <see cref="_bounded"/>, indexed by list slot.
    /// </summary>
    readonly SpatialGrid _grid = new(CellSize);

    /// <summary>
    /// Sites with known reach at most <see cref="CellSize"/>.
    /// </summary>
    readonly List<(BuildingSnapshot Site, float Reach)> _bounded = [];

    /// <summary>
    /// Oversized sites and those without a footprint yet. Retrying them lets a newly loaded footprint block immediately.
    /// </summary>
    readonly List<BuildingSnapshot> _other = [];

    /// <summary>
    /// Largest reach in <see cref="_bounded"/>.
    /// </summary>
    float _reach;

    /// <summary>
    /// One ray's candidates, consumed before the next query.
    /// </summary>
    readonly List<BuildingSnapshot> _near = [];

    /// <summary>
    /// A newly available footprint can move sites out of the always-checked list even if the snapshot has not changed.
    /// </summary>
    internal void Invalidate() => _source = null;

    /// <summary>
    /// A disc enclosing the ground track, widened by the largest site reach, the unit of <see cref="WorldPicking.RayPassesXz"/> and another
    /// unit for rounding the midpoint at world coordinates.
    /// </summary>
    internal IReadOnlyList<BuildingSnapshot> Along(WorldPicking picking, BuildServices host, IReadOnlyList<BuildingSnapshot> sites,
        Vector3 origin, Vector3 direction, float distance)
    {
        _near.Clear();
        if (!ReferenceEquals(_source, sites)) Index(picking, host, sites);
        if (_bounded.Count == 0) return sites;

        var half = new Vector2(direction.X, direction.Z) * (distance * 0.5f);
        var centre = new Vector2(origin.X, origin.Z) + half;
        _near.AddRange(_other);

        var state = (Index: this, Ray: (origin, direction));
        _grid.QueryWithin(centre.X, centre.Y, half.Length() + _reach + 2 * WorldPicking.RayPadding, ref state, Add);

        return _near;
    }

    /// <summary>
    /// Reject sites below the line of sight before looking up shapes or placing hulls. The reach encloses every collision vertex however the
    /// site is turned, even with all its doors closed.
    /// </summary>
    static void Add(int slot, ref (SiteRayIndex Index, (Vector3 Origin, Vector3 Direction) Ray) state)
    {
        var (site, reach) = state.Index._bounded[slot];
        if (GroundItemPicks.RayNears(state.Ray, site.Position, reach + WorldPicking.RayPadding))
            state.Index._near.Add(site);
    }

    /// <summary>
    /// Rebuild on a different snapshot list, including a replica gaining or losing zones.
    /// </summary>
    void Index(WorldPicking picking, BuildServices host, IReadOnlyList<BuildingSnapshot> sites)
    {
        _bounded.Clear();
        _other.Clear();
        _reach = 0;

        foreach (var site in sites)
        {
            if (picking.SiteBounds(host, site, site.Destroyed) is { Reach: <= CellSize } bounds)
            {
                _reach = MathF.Max(_reach, bounds.Reach);
                _bounded.Add((site, bounds.Reach));
            }
            else _other.Add(site);
        }

        _grid.BuildPositions(_bounded, static entry => entry.Site.Position);
        _source = sites;
    }
}
