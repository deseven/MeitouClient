using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Movement;

/// <summary>
/// Puts a walker far off the navmesh on it as it sets off, as the original does in one frame: a raid that came into view inside a mountain stood
/// there for good (#4858, docs/game/pathfinding.md "Setting off from off the mesh"). Used from the serial part of the movement only.
/// </summary>
sealed class OffMeshPlacement
{
    /// <summary>
    /// How far off (units, 3D) the mesh point may be, and the first step of the search for it. The original looks within 1000, then within 10,000
    /// (<b>Verified</b>, <c>CharMovement::setDestination</c> <c>FUN_140661270</c>), which comes to the closest point within the second.
    /// </summary>
    const float Reach = 10000, FirstStep = 1000;

    /// <summary>
    /// Puts a walker on bare terrain with no mesh within <see cref="NavQuery.StartSnap"/> on the mesh. False while a mesh that may hold a nearer
    /// point is still loading (<see cref="AwaitsMesh"/>): the walker asks again next tick.
    /// </summary>
    public bool Place(World world, ref CharacterHot n, CharacterCold cold)
    {
        var walk = world.Walkability;
        var at = n.Position;
        if (NavmeshWalkability.Of(walk) is not { } nav || nav.AwaitsMesh(at.X, at.Z)) return true;
        if (!MovementSystem.HoldsOwnPlace(cold) || !MovementSystem.OnTerrain(walk, at)) return true;
        if (nav.World.TryFindPolygon(at, NavQuery.StartSnap, out _)) return true;

        float radius = CombatSteering.Radius(cold);
        for (float step = FirstStep; ; step = MathF.Min(2 * step, Reach))
        {
            if (AwaitsMesh(world, nav, at, step)) return false;

            // A point no further off than the step is the closest of all: a nearer one would lie in the searched cube too.
            if (PointWithin(walk, nav.World, at, radius, step) is { } point && (Vector3.Distance(at, point) <= step || step >= Reach))
            {
                n.Position = point with { Y = walk.GroundHeight(point.X, point.Z, point.Y) };
                n.Velocity = Vector3.Zero;
                return true;
            }

            if (step >= Reach) return true;
        }
    }

    #region Waiting for a mesh

    /// <summary>
    /// The longest a zone's mesh is waited for (real seconds, engine choice). One whose build failed is not asked for again and never comes.
    /// </summary>
    const float LongestWait = 30;

    /// <summary>
    /// The first and the last tick a walker waited for each zone's mesh.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, (long First, long Last)> _awaited = [];

    /// <summary>
    /// Whether a zone within <paramref name="reach"/> (X/Z) of <paramref name="at"/> was asked for and has no mesh yet: the point nearest now may not
    /// be the nearest once it has (engine choice). Zones nobody asked for don't count, as the search covers the loaded ones in the original too, nor
    /// does one waited for <see cref="LongestWait"/>.
    /// </summary>
    bool AwaitsMesh(World world, NavmeshWalkability nav, Vector3 at, float reach)
    {
        if (!nav.StreamsZones || world.RequestedZones is not { } requested) return false;

        var low = WorldLayout.ZoneOf(at.X - reach, at.Z - reach);
        var high = WorldLayout.ZoneOf(at.X + reach, at.Z + reach);
        bool waits = false;
        foreach (var zone in requested)
        {
            bool near = zone.X >= low.X && zone.X <= high.X && zone.Y >= low.Y && zone.Y <= high.Y;
            if (near && !nav.World.Contains(zone)) waits |= WorthWaitingFor(world, zone);
        }

        return waits;
    }

    /// <summary>
    /// Notes that <paramref name="zone"/>'s mesh is waited for now, and whether that is no longer than <see cref="LongestWait"/> since it began. One
    /// nobody waited for that long begins anew.
    /// </summary>
    bool WorthWaitingFor(World world, ZoneCoordinate zone)
    {
        long longest = (long)MathF.Ceiling(LongestWait * MathF.Max(1, world.PhysicsSpeed) / world.TickSeconds);
        bool known = _awaited.TryGetValue(zone, out var wait) && world.Tick >= wait.Last && world.Tick - wait.Last <= longest;
        long first = known ? wait.First : world.Tick;
        _awaited[zone] = (first, world.Tick);

        return world.Tick - first <= longest;
    }

    #endregion

    #region The search

    /// <summary>
    /// The most answers kept (engine choice).
    /// </summary>
    const int MaxAnswers = 256;

    /// <summary>
    /// The answers for the loaded meshes of <see cref="_stamp"/>, those without a point too: a squad that comes in on one spot searches once, and
    /// one with no mesh in reach does not search again until the loaded zones change.
    /// </summary>
    readonly Dictionary<(Vector3 At, float Radius, float Reach), Vector3?> _answers = [];

    /// <summary>
    /// The loaded meshes the answers are for (<see cref="NavWorld.Stamp"/>).
    /// </summary>
    long _stamp;

    /// <summary>
    /// The mesh point closest to <paramref name="at"/> in 3D among the faces that meet the cube of half size <paramref name="reach"/> round it, its
    /// <paramref name="radius"/> clear of the mesh's edge; null without one.
    /// </summary>
    Vector3? PointWithin(IWalkability walk, NavWorld meshes, Vector3 at, float radius, float reach)
    {
        if (_stamp != meshes.Stamp || _answers.Count >= MaxAnswers) _answers.Clear();
        _stamp = meshes.Stamp;

        var key = (at, radius, reach);
        if (_answers.TryGetValue(key, out var known)) return known;

        RefitSnap.TrySnap(walk, at, reach, radius, out var point);
        _answers[key] = point;
        return point;
    }

    #endregion
}
