namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// A grass sprite as the traced sun reads it (<see cref="Gi.TracedGrass"/>). The traced patches are kept over many frames and hold this, not the
/// bindless indices: a texture gets a new one with every image it takes (mip streaming), and the old one then samples the stand-in, with which
/// the cards cast whole. <see cref="FoliageRenderer.RefreshRayGrassSprites"/> brings it up to date each frame. Render thread, but for the
/// reference itself.
/// </summary>
sealed class RayGrassSprite(string name)
{
    /// <summary>
    /// The sprite's name in the grass layer.
    /// </summary>
    public readonly string Name = name;

    /// <summary>
    /// This frame's bindless index of the sprite the cards are cut out with (0: not resident, the cards cast nothing).
    /// </summary>
    public uint Index;

    /// <summary>
    /// This frame's bindless index of the sprite the sun reads its coverage from (0: none, the cards cut as before).
    /// </summary>
    public uint Coverage;
}
