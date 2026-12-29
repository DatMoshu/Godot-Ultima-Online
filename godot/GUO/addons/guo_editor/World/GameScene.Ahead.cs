// Loading ahead in the editor's World view (addons/guo_editor/World/WorldHost.Ahead.cs). Added here as partial members so
// that the one seam in a ported file is the block load in FillGameObjectList, which outside the editor is the plain load.
namespace GUO.Game.Scenes;

internal partial class GameScene
{
#if TOOLS
    /// <summary>
    /// Set by the editor while it loads blocks itself: the gather walks the blocks that are loaded and loads none. The game
    /// never sets it.
    /// </summary>
    internal bool DrawLoadedBlocksOnly;

    /// <summary>
    /// Set by the editor's World view: the gather reaches all 44 pixels past the view's edges. Upstream rounds 44 / zoom
    /// down to whole screen pixels, so at some zooms land on the top edge is never submitted. The game never sets it and
    /// keeps upstream's number.
    /// </summary>
    internal bool FullCullMargin;

    // The extra pixel is for the second rounding, of the world position to whole pixels.
    private int CullMargin(float zoom) => FullCullMargin ? (int)System.MathF.Ceiling(45f / zoom) : (int)(44 / zoom);

    /// <summary>A world frame has been drawn.</summary>
    internal bool HasDrawnWorld => _worldDrawn;

    /// <summary>The blocks the next gather walks, inclusive, from the camera and the player as they stand.</summary>
    internal (int X0, int Y0, int X1, int Y1) GatherBlockRange()
    {
        GetViewPort();
        return (_minTile.X >> 3, _minTile.Y >> 3, _maxTile.X >> 3, _maxTile.Y >> 3);
    }

    /// <summary>Where the camera puts the world's origin, for the camera and the player as they stand (the checks).</summary>
    internal GUO.Compat.Point ViewOffset
    {
        get
        {
            GetViewPort();
            return _offset;
        }
    }

    /// <summary>Whether something in block (x, y) can be on screen, as the gather judges it. After GatherBlockRange.</summary>
    internal bool BlockMayShow(int x, int y) => !ChunkOffScreen(x, y);

    /// <summary>
    /// Where the centre of block (x, y), at height <paramref name="z"/>, lands: whether its ground is on screen, and its
    /// squared distance from the screen's centre in half screens. After GatherBlockRange.
    /// </summary>
    internal (bool OnScreen, float Distance) BlockOnScreen(int x, int y, int z)
    {
        // A block's diamond reaches 176 pixels (8 cells of 22) from its centre.
        const int reach = 176;
        int tx = (x << 3) + 4, ty = (y << 3) + 4;
        int sx = (tx - ty) * 22 - _offset.X, sy = (tx + ty) * 22 - (z << 2) - _offset.Y;
        float halfW = (_maxPixel.X - _minPixel.X) / 2f + reach, halfH = (_maxPixel.Y - _minPixel.Y) / 2f + reach;
        float dx = (sx - (_minPixel.X + _maxPixel.X) / 2f) / halfW, dy = (sy - (_minPixel.Y + _maxPixel.Y) / 2f) / halfH;
        return (dx >= -1 && dx <= 1 && dy >= -1 && dy <= 1, dx * dx + dy * dy);
    }
#else
    private const bool DrawLoadedBlocksOnly = false;

    private static int CullMargin(float zoom) => (int)(44 / zoom);
#endif
}
