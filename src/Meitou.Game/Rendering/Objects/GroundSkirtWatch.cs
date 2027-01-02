using Meitou.Data;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Tells which laid-out zones have ground skirts (<see cref="GroundSkirts"/>) made for another ground or another state of the switch: they are laid out
/// again. A ground that keeps changing (the level editor's brush) is waited for, so its zones do not flicker under the cursor.
/// </summary>
sealed class GroundSkirtWatch
{
    /// <summary>
    /// How long the ground must stay as it is before the zones follow it.
    /// </summary>
    const long SettleMs = 500;

    /// <summary>
    /// The switch and the ground the laid-out zones' skirts were made with.
    /// </summary>
    bool _enabled = GroundSkirts.Enabled;

    /// <summary>
    /// See <see cref="_enabled"/>.
    /// </summary>
    TerrainPatches _ground = TerrainEditLayer.Shared.Current;

    /// <summary>
    /// The newest ground seen, and since when it is in force (<see cref="Environment.TickCount64"/>).
    /// </summary>
    TerrainPatches _newest = TerrainEditLayer.Shared.Current;

    /// <summary>
    /// See <see cref="_newest"/>.
    /// </summary>
    long _since;

    /// <summary>
    /// Those of <paramref name="zones"/> (asked only when something changed) to lay out again now.
    /// </summary>
    public IReadOnlyList<ZoneCoordinate> Stale(Func<IReadOnlyCollection<ZoneCoordinate>> zones)
    {
        var ground = TerrainEditLayer.Shared.Current;
        if (_enabled != GroundSkirts.Enabled)
        {
            _enabled = GroundSkirts.Enabled;
            _ground = _newest = ground;
            return [.. zones()];
        }

        if (!ReferenceEquals(ground, _newest)) (_newest, _since) = (ground, Environment.TickCount64);
        if (ReferenceEquals(_newest, _ground) || Environment.TickCount64 - _since < SettleMs) return [];

        var changed = _newest.ChangedSince(_ground);
        _ground = _newest;
        return _enabled ? [.. zones().Where(z => Touches(z, changed))] : [];
    }

    /// <summary>
    /// Whether a changed heightmap rectangle reaches <paramref name="zone"/>, its buildings' overhang over the border included.
    /// </summary>
    static bool Touches(ZoneCoordinate zone, IReadOnlyList<(int Column0, int Row0, int Column1, int Row1)> changed)
    {
        const int overhang = 16;
        int side = WorldLayout.SamplesPerZone;
        int column = zone.X * side, row = zone.Y * side;
        foreach (var r in changed)
            if (r.Column0 <= column + side + overhang && r.Column1 > column - overhang && r.Row0 <= row + side + overhang && r.Row1 > row - overhang)
                return true;

        return false;
    }
}
