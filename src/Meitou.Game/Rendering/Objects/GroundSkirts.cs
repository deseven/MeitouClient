using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// The terrain of one zone for many readings of it: a heightmap reading costs 4 us (<b>Observed</b>), and a building takes hundreds. Read at the first
/// one, for the zone and a margin round it; past that from the heightmap. For one worker thread.
/// </summary>
sealed class ZoneGround(TerrainHeightmap map, ZoneCoordinate zone)
{
    /// <summary>
    /// The heightmap samples read past the zone's border, for what stands on it.
    /// </summary>
    const int Margin = 48;

    /// <summary>
    /// The samples, from the first reading on.
    /// </summary>
    HeightWindow? _window;

    /// <summary>
    /// The height of the ground at world X and Z, as <see cref="TerrainHeightmap.HeightAt(double, double)"/>.
    /// </summary>
    public float HeightAt(double x, double z)
    {
        const int side = WorldLayout.SamplesPerZone + 2 * Margin + 1;
        _window ??= map.ReadWindow(zone.X * WorldLayout.SamplesPerZone - Margin, zone.Y * WorldLayout.SamplesPerZone - Margin, side, side);
        return _window.TryHeightAt(x, z, out float height) ? height : map.HeightAt(x, z);
    }
}

/// <summary>
/// The box round a placed building (<see cref="GroundSkirts"/>): what stands on it needs no ground.
/// </summary>
readonly record struct BuildingBox(Vector3 Min, Vector3 Max, Vector3 Position, Quaternion Unturn)
{
    /// <summary>
    /// How much lower than an edge the building must start to carry it (its neighbour on the same ground does not), and how far over its top an
    /// edge may be.
    /// </summary>
    const float Under = 20, OverTop = 5;

    /// <summary>
    /// How far beside the box an edge may be: walls set on walls stand a little off them.
    /// </summary>
    const float Beside = 15;

    /// <summary>
    /// Whether the building carries an edge at <paramref name="at"/>: it is over the building's box, which starts well under the edge, or in it.
    /// </summary>
    public bool Carries(Vector3 at)
    {
        var local = Vector3.Transform(at - Position, Unturn);
        return local.X >= Min.X - Beside && local.X <= Max.X + Beside && local.Z >= Min.Z - Beside && local.Z <= Max.Z + Beside
            && local.Y >= Min.Y + Under && local.Y <= Max.Y + OverTop;
    }
}

/// <summary>
/// Gives the buildings that end over the ground their skirts (docs/render-objects.md "Ground skirts"): which parts take one and how deep it goes. Only
/// drawn: the simulation, the placement rules and the collision know nothing of it. Safe from the zones' worker threads.
/// </summary>
sealed class GroundSkirts(AssetLocator assets)
{
    /// <summary>
    /// The <c>groundskirt</c> switch: zones laid out from now on have skirts.
    /// </summary>
    public static volatile bool Enabled = true;

    /// <summary>
    /// How far over the building's origin an edge still counts as one that should meet the ground.
    /// </summary>
    const float TopOverOrigin = 1;

    /// <summary>
    /// A gap smaller than this is left; what a skirt goes on under the lowest ground beneath it, as the ground drawn far away is a coarser one.
    /// </summary>
    const float SmallestGap = 0.25f, Buried = 6;

    /// <summary>
    /// A part this far over the ground stands on something else (a rock, a bridge) and takes no skirt.
    /// </summary>
    const float LargestGap = 300;

    /// <summary>
    /// A building whose parts reach this far under its origin is made to stand in the ground.
    /// </summary>
    const float FoundationDepth = 20;

    /// <summary>
    /// The depths skirts are made in, so that equal buildings share their meshes.
    /// </summary>
    static readonly float[] Depths = [16, 32, 64, 96, 128, 192, 256, LargestGap + Buried];

    /// <summary>
    /// The lower edges' ends of each mesh up to a height, in its own space, found once.
    /// </summary>
    readonly ConcurrentDictionary<(string Mesh, float Top), (Vector3 A, Vector3 B)[]> _rims = new();

    /// <summary>
    /// A part that may take a skirt: its edges where they stand.
    /// </summary>
    readonly record struct Candidate(PlacedMesh Part, float Top, (Vector3 A, Vector3 B)[] Edges);

    /// <summary>
    /// Adds the skirts of a building's <paramref name="parts"/> to them, for <paramref name="building"/> standing at <paramref name="position"/>.
    /// <paramref name="around"/> gives the buildings near it, asked only when something of it is over the ground.
    /// </summary>
    public void Add(List<PlacedMesh> parts, GameRecord building, Vector3 position, Func<double, double, float> ground,
        Func<IEnumerable<BuildingBox>> around)
    {
        if (!Enabled || building.GetBool("is foliage") || IsIndoorOnly(building)) return;

        var candidates = Candidates(parts, position, ground);
        if (candidates.Count == 0) return;

        var cells = new RimCells();
        foreach (var candidate in candidates)
            foreach (var (a, b) in candidate.Edges) cells.Add(a, b);

        var gaps = candidates.ConvertAll(c => Gap(c, cells, ground));
        bool touches = gaps.Exists(g => g.Least <= 0);
        if (!touches && !HasFoundation(building, candidates, position)) return;
        if (!gaps.Exists(g => g.Most is >= SmallestGap and <= LargestGap)) return;

        var boxes = around().ToList();
        for (int i = 0; i < candidates.Count; i++)
        {
            float gap = gaps[i].Most;
            if (gap is < SmallestGap or > LargestGap || IsCarried(candidates[i], boxes)) continue;

            var (part, top, _) = candidates[i];
            float scale = MathF.Max(UpScale(part.Transform), 1e-3f);
            parts.Add(part with { Skirt = new GroundSkirt(DepthFor(gap + Buried) / scale, top) });
        }
    }

    /// <summary>
    /// Furniture that stands in rooms alone.
    /// </summary>
    static bool IsIndoorOnly(GameRecord building) => building.GetBool("is interior furniture") && !building.GetBool("is exterior furniture");

    /// <summary>
    /// The building's own fixed outer parts that have lower edges; none when each one's foot is in the ground all round, by the boxes the files
    /// store: most buildings, and their meshes need not be read then.
    /// </summary>
    List<Candidate> Candidates(List<PlacedMesh> parts, Vector3 position, Func<double, double, float> ground)
    {
        if (!parts.Exists(p => IsFixedOuter(p) && MayEndOverGround(p, TopOf(p, position), ground))) return [];

        var result = new List<Candidate>();
        foreach (var part in parts)
        {
            if (!IsFixedOuter(part)) continue;

            float top = TopOf(part, position);
            var rim = _rims.GetOrAdd((part.MeshPath, top), key => ReadRim(key.Mesh, key.Top));
            if (rim.Length == 0) continue;

            result.Add(new Candidate(part, top, Array.ConvertAll(rim,
                e => (Vector3.Transform(e.A, part.Transform), Vector3.Transform(e.B, part.Transform)))));
        }

        // A hut's walls end at its floor, over the stilts of the platform it stands on: only what goes down with the building's lowest part is foot.
        float origin = position.Y + TopOverOrigin;
        float deepest = result.Count > 0 ? result.Max(c => origin - LowestOf(c)) : 0;
        result.RemoveAll(c => origin - LowestOf(c) < deepest * FootPartShare);
        return result;
    }

    /// <summary>
    /// The share of the depth of the building's lowest part a part must go down to be of its foot.
    /// </summary>
    const float FootPartShare = 0.25f;

    /// <summary>
    /// The height of the part's lowest edge.
    /// </summary>
    static float LowestOf(Candidate candidate) => candidate.Edges.Min(e => MathF.Min(e.A.Y, e.B.Y));

    /// <summary>
    /// Whether <paramref name="part"/> is one of the building's outer parts that never move.
    /// </summary>
    static bool IsFixedOuter(PlacedMesh part) =>
        !part.Interior && part.DoorIndex < 0 && part.Joints is not { Count: > 0 } && !part.Contained && UpScale(part.Transform) > 0;

    /// <summary>
    /// The height in the part's mesh up to which an edge counts.
    /// </summary>
    static float TopOf(PlacedMesh part, Vector3 position) =>
        MathF.Round((position.Y + TopOverOrigin - part.Transform.M42) / UpScale(part.Transform), 1);

    /// <summary>
    /// The stored box of each mesh, read once; null when it has none.
    /// </summary>
    readonly ConcurrentDictionary<string, OgreBounds?> _stored = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The stored box of a mesh; null when it cannot be read.
    /// </summary>
    OgreBounds? StoredBox(string mesh) =>
        _stored.GetOrAdd(mesh, name => ObjectMeshCache.PathOf(assets, name) is { } path ? OgreMeshReader.StoredBounds(path) : null);

    /// <summary>
    /// Whether the ground somewhere under the part's box is lower than the part's foot reaches, over a grid as fine as the heightmap.
    /// </summary>
    bool MayEndOverGround(PlacedMesh part, float top, Func<double, double, float> ground)
    {
        if (StoredBox(part.MeshPath) is not { } box || box.Min.Y > top) return false;

        float foot = MeshRim.FootOf(box.Min.Y, top);
        var (a, b) = (new Vector3(box.Min.X, foot, box.Min.Z), new Vector3(box.Max.X, foot, box.Max.Z));
        float scale = UpScale(part.Transform);
        int columns = Steps(b.X - a.X), rows = Steps(b.Z - a.Z);
        for (int j = 0; j <= rows; j++)
        {
            for (int i = 0; i <= columns; i++)
            {
                var at = new Vector3(float.Lerp(a.X, b.X, i / (float)columns), foot, float.Lerp(a.Z, b.Z, j / (float)rows));
                at = Vector3.Transform(at, part.Transform);
                if (ground(at.X, at.Z) < at.Y) return true;
            }
        }

        return false;

        int Steps(float length) => Math.Clamp((int)MathF.Ceiling(length * scale / GroundStep), 1, 32);
    }

    /// <summary>
    /// The heightmap's samples are this far apart.
    /// </summary>
    const float GroundStep = 18;

    /// <summary>
    /// How far a unit up in the mesh reaches up in the world.
    /// </summary>
    static float UpScale(Matrix4x4 transform) => transform.M22;

    /// <summary>
    /// The largest and the smallest height over the ground of the part's edges that no other part's run under; (none, none) when all are covered.
    /// </summary>
    static (float Most, float Least) Gap(Candidate candidate, RimCells cells, Func<double, double, float> ground)
    {
        float most = float.NegativeInfinity, least = float.PositiveInfinity;
        void Measure(Vector3 at)
        {
            float gap = at.Y - ground(at.X, at.Z);
            most = MathF.Max(most, gap);
            least = MathF.Min(least, gap);
        }

        foreach (var (a, b) in candidate.Edges)
        {
            if (cells.Covers((a + b) / 2)) continue;

            Measure(a);
            Measure((a + b) / 2);
            Measure(b);
        }

        return (most, least);
    }

    /// <summary>
    /// Whether other buildings carry most of the part's edges: drawn on, they would show through the walls of those.
    /// </summary>
    static bool IsCarried(Candidate candidate, List<BuildingBox> boxes)
    {
        int carried = candidate.Edges.Count(e => boxes.Exists(b => b.Carries((e.A + e.B) / 2)));
        return 2 * carried > candidate.Edges.Length;
    }

    /// <summary>
    /// Whether the building is one that stands on the ground wherever it is, even with no edge in it: a house, a wall, or anything with a deep
    /// foundation. What else touches no ground stands on a wall, a roof or a platform (a turret, a market stall).
    /// </summary>
    static bool HasFoundation(GameRecord building, List<Candidate> candidates, Vector3 position) =>
        building.GetBool("links together") || building.GetReferences("interior").Count > 0
            || candidates.Exists(c => Array.Exists(c.Edges, e => e.A.Y < position.Y - FoundationDepth));

    /// <summary>
    /// The box round the outer parts of each building record in its own space, scale included; null for one without meshes.
    /// </summary>
    readonly ConcurrentDictionary<GameRecord, (Vector3 Min, Vector3 Max)?> _boxes = new();

    /// <summary>
    /// The box of <paramref name="building"/> standing at <paramref name="position"/> turned by <paramref name="rotation"/>; null without meshes.
    /// </summary>
    public BuildingBox? BoxOf(GameDatabase db, GameRecord building, Vector3 position, Quaternion rotation) =>
        _boxes.GetOrAdd(building, b => ReadBox(db, b)) is { } box
            ? new BuildingBox(box.Min, box.Max, position, Quaternion.Inverse(rotation))
            : null;

    /// <summary>
    /// The box of a building record, from its parts' mesh bounds.
    /// </summary>
    (Vector3 Min, Vector3 Max)? ReadBox(GameDatabase db, GameRecord building)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var part in WorldObjectLayout.Building(db, building, "", Vector3.Zero, Quaternion.Identity))
        {
            if (StoredBox(part.MeshPath) is not { } bounds) continue;

            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? bounds.Min.X : bounds.Max.X, (i & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                    (i & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
                corner = Vector3.Transform(corner, part.Transform);
                (min, max) = (Vector3.Min(min, corner), Vector3.Max(max, corner));
            }
        }

        return min.X <= max.X ? (min, max) : null;
    }

    /// <summary>
    /// The first of <see cref="Depths"/> that reaches <paramref name="depth"/>.
    /// </summary>
    static float DepthFor(float depth) => Array.Find(Depths, d => d >= depth) is > 0 and var found ? found : Depths[^1];

    /// <summary>
    /// The lower edges of a mesh file; none when it cannot be read (its own decode reports that).
    /// </summary>
    (Vector3 A, Vector3 B)[] ReadRim(string name, float top)
    {
        if (ObjectMeshCache.PathOf(assets, name) is not { } path) return [];

        try
        {
            using var mesh = OgreMeshReader.ReadFile(path, pool: true);
            var model = Model.Build(mesh, null);
            return [.. GroundSkirtMesh.Rim(model, top).Select(e => (At(e.Piece, e.A), At(e.Piece, e.B)))];

            Vector3 At(int part, int vertex) => model.Parts[part].Vertices[vertex].Position;
        }
        catch (Exception e) when (e is OgreFormatException or EndOfStreamException or IOException or InvalidDataException)
        {
            return [];
        }
    }
}
