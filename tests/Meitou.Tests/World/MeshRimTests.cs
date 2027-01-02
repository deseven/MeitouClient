using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Tests.World;

/// <summary>
/// Which edges of a building go on down into the ground (<see cref="MeshRim"/>, docs/render-objects.md "Ground skirts"), on a hut built of boxes: its
/// stilts do, the rail between them and the walls over them do not.
/// </summary>
public class MeshRimTests
{
    /// <summary>
    /// The height up to which an edge counts: just over the building's origin.
    /// </summary>
    const float Top = 1;

    [Fact]
    public void Stilts_go_on_down_but_the_rail_between_them_and_the_hut_over_them_do_not()
    {
        var left = Box(new(0, -45, 0), new(4, 10, 4));
        var right = Box(new(60, -45, 0), new(64, 10, 4));
        var rail = Box(new(10, -40, 0), new(50, -37, 3));
        var hut = Box(new(-20, 0, 20), new(80, 50, 90));

        var edges = Edges(left, right, rail, hut);

        // the four sides of each stilt's foot
        Assert.Equal(8, edges.Count);
        Assert.All(edges, e => Assert.Equal(-45, e.Y, 0.01f));
        Assert.Equal(4, edges.Count(e => e.X <= 4));
        Assert.Equal(4, edges.Count(e => e.X >= 60));
    }

    [Fact]
    public void A_column_on_a_spread_foot_goes_on_from_the_foot_alone()
    {
        // They meet in the mesh's lower half, and the foot's edge lies too far out to be under the joint: only the foot's faces under it tell that the
        // column does not end there. Steep enough that no face's diagonal counts as an edge.
        var foot = Box(new(0, -140, 0), new(10, -80, 10), flare: 30);
        var column = Box(new(0, -80, 0), new(10, 20, 10));

        var edges = Edges(foot, column);

        Assert.Equal(4, edges.Count);
        Assert.All(edges, e => Assert.Equal(-140, e.Y, 0.01f));
    }

    /// <summary>
    /// The middles of the edges found on <paramref name="boxes"/>, each a piece of the mesh.
    /// </summary>
    static List<Vector3> Edges(params (Vector3[] Positions, uint[] Indices)[] boxes) =>
        MeshRim.Find(boxes, Top).ConvertAll(e => (boxes[e.Piece].Positions[e.A] + boxes[e.Piece].Positions[e.B]) / 2);

    /// <summary>
    /// A closed box from <paramref name="low"/> to <paramref name="high"/>, its bottom <paramref name="flare"/> wider on each side: corner i is at the
    /// high side of x by bit 0, y by bit 1 and z by bit 2.
    /// </summary>
    static (Vector3[] Positions, uint[] Indices) Box(Vector3 low, Vector3 high, float flare = 0)
    {
        var corners = new Vector3[8];
        for (int i = 0; i < 8; i++)
        {
            float wider = (i & 2) == 0 ? flare : 0;
            corners[i] = new((i & 1) == 0 ? low.X - wider : high.X + wider, (i & 2) == 0 ? low.Y : high.Y,
                (i & 4) == 0 ? low.Z - wider : high.Z + wider);
        }

        return (corners,
        [
            0, 2, 1, 1, 2, 3,   // -z
            4, 5, 6, 5, 7, 6,   // +z
            0, 4, 2, 4, 6, 2,   // -x
            1, 3, 5, 5, 3, 7,   // +x
            0, 1, 4, 1, 5, 4,   // -y
            2, 6, 3, 3, 6, 7,   // +y
        ]);
    }
}
