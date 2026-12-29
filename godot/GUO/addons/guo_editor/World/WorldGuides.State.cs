#if TOOLS
namespace GUO.Editor;

using System;

public partial class WorldGuides
{
    /// <summary>
    /// Everything <see cref="_Draw"/> shows besides the camera and the map, in one number: the World tab redraws the guides
    /// when it changes. A new thing drawn belongs here too.
    /// </summary>
    internal int StateStamp()
    {
        var h = new HashCode();
        h.Add(Grid);
        h.Add(Altitude);
        h.Add(Blocks);
        h.Add(PlaneZ);
        h.Add(Hover);
        h.Add(Area);
        h.Add(MoveSource);
        h.Add(BoundaryDraft);
        h.Add(BoundaryHandles);
        foreach (BoundaryEntry boundary in Boundaries) h.Add(boundary.Bounds);

        // Sets: their order must not count.
        int cells = 0, repairs = 0;
        foreach ((int X, int Y) c in BrushCells) cells += c.GetHashCode();
        foreach ((int X, int Y) c in BrushRepairs) repairs += c.GetHashCode();
        h.Add(cells);
        h.Add(BrushCells.Count);
        h.Add(repairs);
        h.Add(BrushRepairs.Count);

        foreach (var ghost in Ghosts) h.Add(ghost);
        h.Add(Ghosts.Count);
        foreach (var ghost in RoofGhosts) h.Add(ghost);
        h.Add(RoofGhosts.Count);
        return h.ToHashCode();
    }
}
#endif
