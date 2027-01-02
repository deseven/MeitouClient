using System.Globalization;
using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// A part's ground skirt (docs/render-objects.md "Ground skirts"): its mesh's lower edges drawn on downwards, for a building that ends over the
/// ground. <paramref name="Depth"/> is how far down and <paramref name="Top"/> the height up to which an edge counts, both in the mesh's own space.
/// </summary>
public readonly record struct GroundSkirt(float Depth, float Top)
{
    /// <summary>
    /// What separates the mesh's name from the skirt's numbers in <see cref="Key"/>; no file name has it.
    /// </summary>
    const string Mark = "|skirt:";

    /// <summary>
    /// The name the skirt of <paramref name="mesh"/> is kept under: equal skirts of one mesh share it.
    /// </summary>
    public string Key(string mesh) => string.Create(CultureInfo.InvariantCulture, $"{mesh}{Mark}{Depth:0.##}:{Top:0.##}");

    /// <summary>
    /// The mesh and the skirt <paramref name="key"/> names; null for a plain mesh's name.
    /// </summary>
    public static (string Mesh, GroundSkirt Skirt)? Parse(string key)
    {
        int mark = key.LastIndexOf(Mark, StringComparison.Ordinal);
        if (mark < 0) return null;

        var numbers = key[(mark + Mark.Length)..].Split(':');
        if (numbers.Length != 2
            || !float.TryParse(numbers[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float depth)
            || !float.TryParse(numbers[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float top)) return null;

        return (key[..mark], new GroundSkirt(depth, top));
    }
}

/// <summary>
/// An edge a mesh's wall ends at below: the corners <paramref name="A"/> and <paramref name="B"/> of the edge and <paramref name="C"/> over it, in
/// the order of their triangle, numbered in the positions of piece <paramref name="Piece"/>.
/// </summary>
public readonly record struct RimEdge(int Piece, int A, int B, int C);

/// <summary>
/// Finds where a mesh's walls end below (docs/render-objects.md "Ground skirts"): under every pillar and leg as under a closed wall, whatever the
/// mesh, so mods' buildings need no list.
/// </summary>
public static class MeshRim
{
    /// <summary>
    /// A face is a wall when its normal's Y is under this (steeper than about 53 degrees).
    /// </summary>
    const float SteepNormalY = 0.6f;

    /// <summary>
    /// Corners nearer than this are one: a wall's faces are split by their texture coordinates and normals.
    /// </summary>
    const float Joined = 0.02f;

    /// <summary>
    /// The share of the mesh's depth under the top that what an edge belongs to must be high: a rail between two stilts is not, a stilt is.
    /// </summary>
    const float BodyShare = 0.25f;

    /// <summary>
    /// The side of the cells in which a lower edge covers a higher one, and how much lower it is then.
    /// </summary>
    public const float Cell = 6, Lower = 2;

    /// <summary>
    /// The edges of a mesh's foot: those within this share of the depth under the top of its lowest edge, and at least within
    /// <see cref="FootSlack"/> of it.
    /// </summary>
    const float FootShare = 0.5f;

    /// <summary>
    /// See <see cref="FootShare"/>.
    /// </summary>
    const float FootSlack = 6;

    /// <summary>
    /// The lower edges of the walls of <paramref name="pieces"/> (positions and triangle list each) at or under <paramref name="top"/>: with a wall
    /// over the edge and none going on under it, no lower such edge beneath, and none over the mesh's foot (a floor's rim inside the base, the
    /// sheets between a platform's stilts) or of something low (a rail between them).
    /// </summary>
    public static List<RimEdge> Find(IReadOnlyList<(Vector3[] Positions, uint[] Indices)> pieces, float top)
    {
        var bodies = new RimBodies();
        var sides = Sides(pieces, top, bodies);
        var edges = new List<(RimEdge Edge, float Height)>();
        foreach (var (key, (over, under)) in sides)
        {
            if (under || over is not { } edge) continue;

            var at = pieces[edge.Piece].Positions;
            if (MathF.Max(at[edge.A].Y, at[edge.B].Y) <= top) edges.Add((edge, bodies.HeightOf(key.Item1)));
        }

        return Lowest(pieces, edges, top);
    }

    /// <summary>
    /// How high the foot of a mesh reaches whose walls end at <paramref name="lowest"/>, for edges counted up to <paramref name="top"/>.
    /// </summary>
    public static float FootOf(float lowest, float top) => lowest + MathF.Max(FootSlack, (top - lowest) * FootShare);

    /// <summary>
    /// Every edge of a wall's faces that reach under <paramref name="top"/> by its two joined corners: the face over it, and whether one goes on under
    /// it. Notes which corners hang together in <paramref name="bodies"/>.
    /// </summary>
    static Dictionary<(int, int), (RimEdge? Over, bool Under)> Sides(IReadOnlyList<(Vector3[] Positions, uint[] Indices)> pieces, float top,
        RimBodies bodies)
    {
        var joined = new Dictionary<(int, int, int), int>();
        var sides = new Dictionary<(int, int), (RimEdge? Over, bool Under)>();
        for (int p = 0; p < pieces.Count; p++)
        {
            var (at, indices) = pieces[p];
            var ids = new int[at.Length];
            Array.Fill(ids, -1);
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                int a = (int)indices[t], b = (int)indices[t + 1], c = (int)indices[t + 2];
                if (MathF.Min(at[a].Y, MathF.Min(at[b].Y, at[c].Y)) > top) continue;

                foreach (int corner in (ReadOnlySpan<int>)[a, b, c])
                {
                    if (ids[corner] < 0) ids[corner] = Join(joined, at[corner]);
                    bodies.Add(ids[corner], at[corner].Y);
                }

                bodies.Connect(ids[a], ids[b]);
                bodies.Connect(ids[b], ids[c]);
                if (!IsWall(at[a], at[b], at[c])) continue;

                AddSide(sides, ids, at, new RimEdge(p, a, b, c));
                AddSide(sides, ids, at, new RimEdge(p, b, c, a));
                AddSide(sides, ids, at, new RimEdge(p, c, a, b));
            }
        }

        return sides;
    }

    /// <summary>
    /// The number of the joined corner at <paramref name="at"/>, a new one for the first there.
    /// </summary>
    static int Join(Dictionary<(int, int, int), int> joined, Vector3 at)
    {
        var place = ((int)MathF.Round(at.X / Joined), (int)MathF.Round(at.Y / Joined), (int)MathF.Round(at.Z / Joined));
        if (!joined.TryGetValue(place, out int id)) joined[place] = id = joined.Count;
        return id;
    }

    /// <summary>
    /// Whether the triangle is a wall's: it has an area and is steep.
    /// </summary>
    static bool IsWall(Vector3 a, Vector3 b, Vector3 c)
    {
        var normal = Vector3.Cross(b - a, c - a);
        float length = normal.Length();
        return length > 1e-6f && MathF.Abs(normal.Y) < SteepNormalY * length;
    }

    /// <summary>
    /// Notes the face <paramref name="edge"/> is taken from as over or under that edge; an edge steeper than 45 degrees is a wall's side.
    /// </summary>
    static void AddSide(Dictionary<(int, int), (RimEdge? Over, bool Under)> sides, int[] ids, Vector3[] at, RimEdge edge)
    {
        var (a, b, c) = (at[edge.A], at[edge.B], at[edge.C]);
        var run = new Vector2(b.X - a.X, b.Z - a.Z);
        float flat = run.LengthSquared();
        if (flat < 1e-6f || (b.Y - a.Y) * (b.Y - a.Y) > flat) return;

        var key = ids[edge.A] < ids[edge.B] ? (ids[edge.A], ids[edge.B]) : (ids[edge.B], ids[edge.A]);
        sides.TryGetValue(key, out var side);
        float along = Vector2.Dot(new Vector2(c.X - a.X, c.Z - a.Z), run) / flat;
        bool over = c.Y > a.Y + along * (b.Y - a.Y);
        sides[key] = over ? (side.Over ?? edge, side.Under) : (side.Over, true);
    }

    /// <summary>
    /// <paramref name="edges"/>, each with the height of what it belongs to, without those of something low (<see cref="BodyShare"/>), those over
    /// the foot and those a lower one runs under (<see cref="RimCells"/>).
    /// </summary>
    static List<RimEdge> Lowest(IReadOnlyList<(Vector3[] Positions, uint[] Indices)> pieces, List<(RimEdge Edge, float Height)> edges, float top)
    {
        if (edges.Count == 0) return [];

        float lowest = edges.Min(e => MathF.Min(pieces[e.Edge.Piece].Positions[e.Edge.A].Y, pieces[e.Edge.Piece].Positions[e.Edge.B].Y));
        float foot = FootOf(lowest, top), least = (top - lowest) * BodyShare;
        var cells = new RimCells();
        foreach (var (edge, _) in edges) cells.Add(CornerA(edge), CornerB(edge));

        var result = new List<RimEdge>();
        foreach (var (edge, height) in edges)
        {
            var middle = (CornerA(edge) + CornerB(edge)) / 2;
            if (height >= least && middle.Y <= foot && !cells.Covers(middle)) result.Add(edge);
        }

        return result;

        Vector3 CornerA(RimEdge edge) => pieces[edge.Piece].Positions[edge.A];
        Vector3 CornerB(RimEdge edge) => pieces[edge.Piece].Positions[edge.B];
    }
}

/// <summary>
/// Which joined corners of a mesh hang together, and how high each such body is.
/// </summary>
sealed class RimBodies
{
    /// <summary>
    /// Each corner's next one towards its body's root, and the lowest and the highest corner of the body at its root.
    /// </summary>
    readonly List<(int Next, float Low, float High)> _corners = [];

    /// <summary>
    /// Adds corner <paramref name="id"/> at height <paramref name="y"/>; corners are numbered in the order they are first added.
    /// </summary>
    public void Add(int id, float y)
    {
        if (id == _corners.Count) _corners.Add((id, y, y));
    }

    /// <summary>
    /// Two corners are one body's.
    /// </summary>
    public void Connect(int a, int b)
    {
        (a, b) = (Root(a), Root(b));
        if (a == b) return;

        var (of, with) = (_corners[a], _corners[b]);
        _corners[a] = (a, MathF.Min(of.Low, with.Low), MathF.Max(of.High, with.High));
        _corners[b] = with with { Next = a };
    }

    /// <summary>
    /// The height of the body corner <paramref name="id"/> belongs to.
    /// </summary>
    public float HeightOf(int id)
    {
        var body = _corners[Root(id)];
        return body.High - body.Low;
    }

    /// <summary>
    /// The root of a corner's body; the way there is halved for the next time.
    /// </summary>
    int Root(int id)
    {
        while (_corners[id].Next != id)
        {
            int next = _corners[_corners[id].Next].Next;
            _corners[id] = _corners[id] with { Next = next };
            id = next;
        }

        return id;
    }
}

/// <summary>
/// The lowest height of the edges over each cell of the ground plane, to tell an edge that has another under it.
/// </summary>
public sealed class RimCells
{
    /// <summary>
    /// The lowest height added in each cell.
    /// </summary>
    readonly Dictionary<(int, int), float> _lowest = [];

    /// <summary>
    /// Adds the edge from <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    public void Add(Vector3 a, Vector3 b)
    {
        int steps = 1 + (int)(Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z)) / (MeshRim.Cell / 2));
        for (int i = 0; i <= steps; i++)
        {
            var at = Vector3.Lerp(a, b, i / (float)steps);
            var cell = CellOf(at);
            _lowest[cell] = _lowest.TryGetValue(cell, out float y) ? MathF.Min(y, at.Y) : at.Y;
        }
    }

    /// <summary>
    /// Whether an edge at least <see cref="MeshRim.Lower"/> lower than <paramref name="at"/> runs in its cell or one beside it.
    /// </summary>
    public bool Covers(Vector3 at)
    {
        var (x, z) = CellOf(at);
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                if (_lowest.TryGetValue((x + dx, z + dz), out float y) && y < at.Y - MeshRim.Lower) return true;

        return false;
    }

    /// <summary>
    /// The cell <paramref name="at"/> lies in.
    /// </summary>
    static (int, int) CellOf(Vector3 at) => ((int)MathF.Floor(at.X / MeshRim.Cell), (int)MathF.Floor(at.Z / MeshRim.Cell));
}
