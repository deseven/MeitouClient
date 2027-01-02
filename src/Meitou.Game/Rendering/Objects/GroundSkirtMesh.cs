using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Makes a part's ground skirt from its mesh (docs/render-objects.md "Ground skirts"): every lower edge of its walls drawn on straight down in the
/// wall's own material. The texture goes on mirrored at the edge and back again over the height of the wall's lowest row of faces, so it only shows
/// what that wall shows, also where the texture is an atlas.
/// </summary>
static class GroundSkirtMesh
{
    /// <summary>
    /// The most rows a skirt has: on a wall with a lower row of faces too low for that, the rows are stretched.
    /// </summary>
    const int MaxRows = 16;

    /// <summary>
    /// The lower edges of <paramref name="model"/>'s walls up to <paramref name="top"/>.
    /// </summary>
    public static List<RimEdge> Rim(Model model, float top) =>
        MeshRim.Find([.. model.Parts.Select(p => (Array.ConvertAll(p.Vertices, v => v.Position), p.Indices))], top);

    /// <summary>
    /// The skirt of <paramref name="model"/>: a part for each of its parts that has lower edges; none for a mesh without.
    /// </summary>
    public static Model Build(Model model, GroundSkirt skirt)
    {
        var result = new Model();
        foreach (var edges in Rim(model, skirt.Top).GroupBy(e => e.Piece).OrderBy(g => g.Key))
        {
            var from = model.Parts[edges.Key];
            var vertices = new List<Vertex>();
            var indices = new List<uint>();
            foreach (var edge in edges) AddStrip(from.Vertices, edge, skirt.Depth, vertices, indices);

            result.Parts.Add(new ModelPart
            {
                SubMeshIndex = from.SubMeshIndex,
                MaterialName = from.MaterialName,
                Vertices = [.. vertices],
                Indices = [.. indices],
                HasUv = from.HasUv,
                HasTangents = from.HasTangents,
                HasColours = from.HasColours,
            });
        }

        return result;
    }

    /// <summary>
    /// The strip under one edge, <paramref name="depth"/> deep, turned the way its wall is.
    /// </summary>
    static void AddStrip(Vertex[] wall, RimEdge edge, float depth, List<Vertex> vertices, List<uint> indices)
    {
        var (a, b, c) = (wall[edge.A], wall[edge.B], wall[edge.C]);
        var normal = Vector3.Normalize(Vector3.Cross(b.Position - a.Position, c.Position - a.Position));
        var (climb, height) = Climb(a, b, c, normal);
        (a, b) = (Upright(a, normal), Upright(b, normal));

        int rows = Math.Clamp((int)MathF.Ceiling(depth / height), 1, MaxRows);
        float row = MathF.Max(height, depth / rows);
        uint first = (uint)vertices.Count;
        for (int i = 0; i <= rows; i++)
        {
            float down = MathF.Min(i * row, depth);
            float turn = down / row % 2;
            var uv = climb * (height * (turn > 1 ? 2 - turn : turn));
            vertices.Add(Lowered(a, down, uv));
            vertices.Add(Lowered(b, down, uv));
        }

        for (uint i = 0; i < rows; i++)
        {
            uint at = first + 2 * i;
            indices.AddRange([at + 1, at, at + 2, at + 1, at + 2, at + 3]);
        }
    }

    /// <summary>
    /// How the texture coordinate changes per unit straight up the wall's face from its lower edge, and how far up the face goes.
    /// </summary>
    static (Vector2 Climb, float Height) Climb(Vertex a, Vertex b, Vertex c, Vector3 normal)
    {
        var (ab, ac) = (b.Position - a.Position, c.Position - a.Position);
        var up = Vector3.Normalize(Vector3.Cross(normal, ab));
        float height = Vector3.Dot(ac, up);
        if (height < 1e-3f) return (Vector2.Zero, 1);

        // c over the foot of its upright on the edge: what is left of c's coordinate without the part along the edge.
        float along = Vector3.Dot(ac, ab) / ab.LengthSquared();
        return ((c.Uv - a.Uv - along * (b.Uv - a.Uv)) / height, height);
    }

    /// <summary>
    /// The corner with its wall's normal where its own leans with a flat face beside it (a slab's underside).
    /// </summary>
    static Vertex Upright(Vertex corner, Vector3 normal)
    {
        if (Vector3.Dot(corner.Normal, normal) < 0.5f) corner.Normal = normal;
        return corner;
    }

    /// <summary>
    /// The corner <paramref name="down"/> lower, its texture coordinate moved by <paramref name="uv"/>.
    /// </summary>
    static Vertex Lowered(Vertex corner, float down, Vector2 uv)
    {
        corner.Position.Y -= down;
        corner.Uv += uv;
        return corner;
    }
}
