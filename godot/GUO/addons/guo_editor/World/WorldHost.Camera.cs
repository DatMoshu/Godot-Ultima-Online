#if TOOLS
namespace GUO.Editor;

using System;
using GUO.Game.GameObjects;
using GUO.Game.Map;

/// <summary>
/// The view's centre between cells. The stand-in player stands on the cell the centre lies in; the rest, in pixels, goes into
/// its <c>Offset</c>, which the game's camera follows while a character walks (GameScene.GetViewPort).
/// </summary>
internal sealed partial class WorldHost
{
    // The point of the unzoomed world the view is centred on: a cell's ground is drawn at ((x - y) * 22, (x + y) * 22 - z * 4).
    private double _lookX, _lookY;

    /// <summary>The view's centre in cells, fractions included. <see cref="X"/> and <see cref="Y"/> name the cell it lies in.</summary>
    public double CameraX { get; private set; }

    /// <inheritdoc cref="CameraX"/>
    public double CameraY { get; private set; }

    /// <summary>The point of the unzoomed world the view is centred on now: what <see cref="PanBy"/> moves.</summary>
    internal (double X, double Y) Look => (_lookX, _lookY);

    /// <summary>
    /// Centres the view on a point of the ground, fractions of a cell included. Between cells the height is interpolated, so a
    /// steady movement stays steady over slopes. A whole cell gives what <see cref="GoTo"/> gives.
    /// </summary>
    public bool MoveCamera(double x, double y)
    {
        if (World?.Map == null || !StandOn(ref x, ref y))
        {
            return false;
        }

        LookAt((x - y) * 22, (x + y) * 22 - HeightAt(x, y) * 4, x, y);
        return true;
    }

    /// <summary>Where the view looks, between cells too: what to come back to.</summary>
    internal readonly record struct ViewPlace(int Facet, int X, int Y, double LookX, double LookY, double CameraX, double CameraY);

    internal ViewPlace Place => new(Facet, X, Y, _lookX, _lookY, CameraX, CameraY);

    /// <summary>
    /// Puts the view back exactly, after a <see cref="GoTo"/> to the place's cell. On a map that does not hold the cell, the
    /// view stays where GoTo put it.
    /// </summary>
    internal void LookBack(ViewPlace place)
    {
        if (World?.Player != null && Facet == place.Facet && X == place.X && Y == place.Y)
        {
            LookAt(place.LookX, place.LookY, place.CameraX, place.CameraY);
        }
    }

    /// <summary>
    /// Moves the view by unzoomed pixels, as a drag does: every point keeps its place under the pointer, whatever the height of
    /// the ground. The cell in the centre is then the one whose ground is drawn there. Stops at the edge of the map.
    /// </summary>
    public bool PanBy(double dx, double dy)
    {
        PlayerMobile player = World?.Player;
        if (player == null || World.Map == null)
        {
            return false;
        }

        double px = _lookX + dx, py = _lookY + dy;
        (double x, double y) = GroundAt(px, py, HeightAt(CameraX, CameraY));
        double wantedX = x, wantedY = y;
        if (!StandOn(ref x, ref y))
        {
            return false;
        }

        if (x != wantedX || y != wantedY)
        {
            (px, py) = ((x - y) * 22, (x + y) * 22 - HeightAt(x, y) * 4);
        }

        LookAt(px, py, x, y);
        return true;
    }

    // The ground drawn at a point of the unzoomed world. Its height shifts ground up the screen, so walk up or down from a
    // height nearby until the ground there is passed, and close in on it. The heights between cells have no steps, so there
    // always is such a point, on a cliff too.
    private (double X, double Y) GroundAt(double px, double py, double from)
    {
        (double X, double Y) At(double height)
        {
            double down = (py + height * 4) / 22, across = px / 22;
            return ((down + across) / 2, (down - across) / 2);
        }

        double Above(double height)
        {
            (double x, double y) = At(height);
            return HeightAt(x, y) - height;
        }

        double step = Above(from) > 0 ? 4 : -4, near = from, far = from + step;
        while (Math.Abs(far) < 256 && Above(far) * step > 0)
        {
            near = far;
            far += step;
        }

        for (int i = 0; i < 6; i++)
        {
            double middle = (near + far) / 2;
            if (Above(middle) * step > 0) near = middle;
            else far = middle;
        }

        return At(far);
    }

    // Keeps the point on the map and puts the player on its cell.
    private bool StandOn(ref double x, ref double y)
    {
        var size = _game.UO.FileManager.Maps.MapsDefaultSize;
        x = Math.Clamp(x, 0, size[Facet, 0] - 1);
        y = Math.Clamp(y, 0, size[Facet, 1] - 1);
        int cx = (int)Math.Round(x), cy = (int)Math.Round(y);
        return (cx == X && cy == Y) || GoTo(Facet, cx, cy);
    }

    private void LookAt(double px, double py, double x, double y)
    {
        PlayerMobile player = World.Player;
        (_lookX, _lookY, CameraX, CameraY) = (px, py, x, y);
        // Whole pixels, rounded the same way on both sides of zero: the game cuts the fraction off.
        player.Offset.X = (float)Math.Floor(px - (player.X - player.Y) * 22 + 0.5);
        player.Offset.Y = (float)Math.Floor(py - ((player.X + player.Y) * 22 - player.Z * 4) + 0.5);
    }

    // GoTo: the middle of the player's cell.
    private void LookAtCell()
    {
        PlayerMobile player = World.Player;
        LookAt((player.X - player.Y) * 22, (player.X + player.Y) * 22 - player.Z * 4, player.X, player.Y);
    }

    /// <summary>The ground's height at a point, between the cells around it.</summary>
    internal double HeightAt(double x, double y)
    {
        var size = _game.UO.FileManager.Maps.MapsDefaultSize;
        int right = size[Facet, 0] - 1, bottom = size[Facet, 1] - 1;
        int x0 = Math.Clamp((int)Math.Floor(x), 0, right), y0 = Math.Clamp((int)Math.Floor(y), 0, bottom);
        int x1 = Math.Min(x0 + 1, right), y1 = Math.Min(y0 + 1, bottom);
        double fx = Math.Clamp(x - x0, 0, 1), fy = Math.Clamp(y - y0, 0, 1);
        Map map = World.Map;
        double top = map.GetTileZ(x0, y0) * (1 - fx) + map.GetTileZ(x1, y0) * fx;
        double low = map.GetTileZ(x0, y1) * (1 - fx) + map.GetTileZ(x1, y1) * fx;
        return top * (1 - fy) + low * fy;
    }
}
#endif
