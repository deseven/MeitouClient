using System.Numerics;
using Meitou.Game.Host;

namespace Meitou.Game.Ui;

/// <summary>
/// Remembered manual screen positions for item windows (shared between Faithful and Meitou HUDs, with optional cross-session persistence).
/// </summary>
sealed class ScreenWindowPositions
{
    /// <summary>
    /// Manual positions by screen id as normalised fractions of available viewport travel. Temporary pin slots keep their own offsets.
    /// </summary>
    readonly Dictionary<string, float[]> _positions = [];

    /// <summary>
    /// Local preferences shared by the two HUDs.
    /// </summary>
    internal UserConfig? Preferences { get; set; }

    /// <summary>
    /// Switches window-position memory and persistence without losing positions for the current session.
    /// </summary>
    internal void Remember(UserConfig config, bool enabled, bool persist)
    {
        if (config.WindowPositions is { } saved && saved != _positions)
            foreach (var entry in saved) _positions.TryAdd(entry.Key, entry.Value);

        config.RememberWindows = enabled;
        config.PersistWindows = persist;
        config.WindowPositions = persist ? _positions : null;
    }

    /// <summary>
    /// Clears all remembered placements, including persisted ones.
    /// </summary>
    internal void Clear()
    {
        _positions.Clear();
        Preferences?.WindowPositions?.Clear();
    }

    /// <summary>
    /// Remembers a manual drag position for <paramref name="id"/> relative to available viewport travel so right and bottom edges stay anchored.
    /// </summary>
    internal void Save(string id, Vector2 origin, Vector2 offset, Vector2 viewport, Vector2 placedSize)
    {
        if (Preferences is not { RememberWindows: true } config || !InventoryWindows.ItemScreens.Contains(id)) return;

        var travel = Vector2.Max(Vector2.One, viewport - placedSize);
        var at = Vector2.Clamp((origin + offset) / travel, Vector2.Zero, Vector2.One);
        _positions[id] = [at.X, at.Y];
        if (!config.PersistWindows) return;

        (config.WindowPositions ??= [])[id] = _positions[id];
    }

    /// <summary>
    /// Returns the remembered offset for <paramref name="id"/> relative to <paramref name="origin"/> and <paramref name="travel"/>, or null when none
    /// applies.
    /// </summary>
    internal Vector2? Restore(string id, Vector2 origin, Vector2 travel, bool hasPinnedInventory)
    {
        if (Preferences is not { RememberWindows: true } config || !InventoryWindows.ItemScreens.Contains(id)) return null;

        // Pin slots are recycled. While grouped, the inventory layout owns the whole row to avoid stacking copies.
        if (InventoryWindows.IsCharacterWindow(id) && hasPinnedInventory) return null;

        var position = _positions.GetValueOrDefault(id) ?? config.WindowPositions?.GetValueOrDefault(id);
        if (position is not [var x, var y] || !float.IsFinite(x) || !float.IsFinite(y)) return null;

        return Vector2.Clamp(new(x, y), Vector2.Zero, Vector2.One) * travel - origin;
    }
}
