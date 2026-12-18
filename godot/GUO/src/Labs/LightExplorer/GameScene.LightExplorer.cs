// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
// GUO Labs (L4): the scene side of the Light Explorer. Reads the same chunks the speed-mode
// grid reads; writes nothing back to the world, the grid or the reach maps.
using System;
using Godot;
using GUO.Compat;
using GUO.Game.GameObjects;
using GUO.Labs.LightExplorer;
using GUO.Renderer;
using GUO.Renderer.Lights;
using GUO.Renderer.SpeedMode;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    // Replace: the light buffer is the picture.
    private static readonly Func<BlendState> LightExplorerViewBlend = () => new BlendState
    {
        ColorSourceBlend = Blend.One, ColorDestinationBlend = Blend.Zero, ColorBlendFunction = BlendFunction.Add
    };

    private ulong _lightProxyHash;
    private int _lightProxyFloor = int.MinValue;
    private RealtimeLightField _lightProxyOwner;

    private void PrepareLightExplorer(SpeedLightFrame frame)
    {
        frame.LabsView = 0;
        if (!LightExplorer.Enabled) return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        int floor = _world.Player.Z;
        if (LightExplorer.Proxy == null || _lightProxyHash != _speedGridHash || !ReferenceEquals(_lightProxyOwner, _rtField)
            || Math.Abs(floor - _lightProxyFloor) >= 5)
        {
            LightExplorer.Proxy = BuildLightProxy(floor);
            _lightProxyHash = _speedGridHash; _lightProxyFloor = floor; _lightProxyOwner = _rtField;
        }
        LightExplorer.ApplyFrame(frame, _rtField, _world.Player.X, _world.Player.Y, floor);
        LightExplorer.CostTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started; LightExplorer.CostFrames++;
    }

    /// <summary>
    /// One floor of the grid's area as a proxy shape: statics and multi parts as the reach
    /// field reads them, plus live items (doors on a shard are items; the reach field does
    /// not see them).
    /// </summary>
    private LightProxy BuildLightProxy(int floorZ)
    {
        var proxy = new LightProxy(_rtField.OriginX, _rtField.OriginY, _rtField.Width, _rtField.Height, floorZ);
        ref var tiles = ref Client.Game.UO.FileManager.TileData.StaticData;
        const int below = 5, above = 18;
        foreach (var chunk in _speedGridChunks)
        {
            if (chunk == null || chunk.IsDestroyed) continue;
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
            {
                int tx = chunk.X * 8 + x, ty = chunk.Y * 8 + y;
                if (_rtField.IsRoofed(tx, ty)) proxy.SetRoofed(tx, ty);
                for (GameObject obj = chunk.Tiles[x, y]; obj != null; obj = obj.TNext)
                {
                    if (obj is not (Static or Multi or Item) || obj is Item { OnGround: false } || obj.Graphic >= tiles.Length) continue;
                    ref var data = ref tiles[obj.Graphic];
                    int z = obj.Z, top = z + data.Height;
                    if (top <= floorZ - below + 1 || z > floorZ + above) continue;
                    if (HouseHeuristic.IsFixtureName(data.Name) && !data.IsWall)
                        proxy.AddFixture(new ProxyFixture(tx, ty, z, obj.Graphic, data.Name));
                    if (data.IsSurface && !data.IsWall && data.Height >= 2 && z >= floorZ - 2) proxy.AddSurface(tx, ty, top);
                    if (data.IsDoor)
                    {
                        var kind = DoorState(obj.Graphic);
                        WallFaces faces = WallFaces.For(obj.Graphic);
                        if (faces.Count == 0)
                        {
                            // No readable wall line: a closed door still fills its tile.
                            if (kind != ProxyEdge.DoorOpen) proxy.AddSolid(tx, ty, top);
                            continue;
                        }
                        proxy.AddEdge(tx, ty, faces.First.AlongX, faces.First.Offset, z, Math.Max(top, z + 20), kind, obj.Graphic);
                        continue;
                    }
                    if (obj is Item) continue; // loose items are not structure
                    bool window = LightOpenings.TransmitsLight(obj.Graphic, data.IsWindow);
                    if (data.IsWall)
                    {
                        WallFaces faces = WallFaces.For(obj.Graphic);
                        var kind = window ? ProxyEdge.Window : ProxyEdge.Wall;
                        if (faces.Count == 0) { if (!window) proxy.AddSolid(tx, ty, top); continue; }
                        proxy.AddEdge(tx, ty, faces.First.AlongX, faces.First.Offset, z, top, kind, obj.Graphic);
                        if (faces.Count > 1) proxy.AddEdge(tx, ty, faces.Second.AlongX, faces.Second.Offset, z, top, kind, obj.Graphic);
                    }
                    else if (data.IsImpassable && data.Height >= 8 && !data.IsFoliage && !window) proxy.AddSolid(tx, ty, top);
                }
            }
        }
        return proxy.Seal();
    }

    // The classic door families (ModernUO's DoorFacing layout): sixteen graphics a family,
    // closed and open alternating from the family's base. Anything else is unknown.
    private static ProxyEdge DoorState(ushort graphic)
    {
        if (graphic is >= 0x0675 and <= 0x06F4) return ((graphic - 0x0675) & 1) == 0 ? ProxyEdge.DoorClosed : ProxyEdge.DoorOpen;
        return ProxyEdge.DoorUnknown;
    }

    /// <summary>
    /// A world point (tiles, UO Z; a tile's centre is x + 0.5, y + 0.5) in window pixels, through
    /// the live camera. A tile's box is drawn one half tile above its diamond's centre line, hence -22.
    /// </summary>
    internal Vector2 LightExplorerScreen(float x, float y, float z)
    {
        var point = Camera.WorldToScreen(new Point((int)MathF.Round((x - y) * 22 - _offset.X),
            (int)MathF.Round((x + y) * 22 - 22 - z * 4 - _offset.Y)), true);
        return new Vector2(point.X, point.Y);
    }

    internal (int X, int Y, int Z) LightExplorerPlayer => (_world.Player.X, _world.Player.Y, _world.Player.Z);
}
#endif
