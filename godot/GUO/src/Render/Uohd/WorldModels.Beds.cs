// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Runtime.CompilerServices;
using GUO.Game.GameObjects;
using GUO.Game.WorldModels;
using Uohd.BedPose;
using Uohd.Enclosures;
using Uohd.WorldModels;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldModels
{
    private const int Tile = 22;
    private sealed class Placement
    {
        internal (int X, int Y, int Z, ushort Graphic, ulong Area) Key;
        internal Vector3 Shift;
    }

    private readonly ConditionalWeakTable<GameObject, Placement> _placements = new();

    // Keep the fitted frame and both pose anchors together in a tight room.
    // Return X/Y in tiles and Z in map heights. Collision uses the original tiles.
    internal Vector3 BedShift(GameObject bed)
    {
        ushort graphic = bed.Graphic;
        if (!WorldModel.IsFittedBed(graphic) || bed.World?.Map is not { } map) return Vector3.Zero;
        BedDefinition.TryGetAxis(graphic, out bool alongX);
        BedDefinition.CenterOffset(graphic, out int dx, out int dy);
        int cx = bed.X * Tile + Tile / 2 + bed.GroundSubX + dx;
        int cy = bed.Y * Tile + Tile / 2 + bed.GroundSubY + dy;
        int x = cx / Tile, y = cy / Tile;
        var key = (cx, cy, (int)bed.Z, graphic, map.StructureArea(x - 3, y - 3, x + 3, y + 3));
        var placement = _placements.GetOrCreateValue(bed);
        if (placement.Key == key) return placement.Shift;

        GUO.Game.Movement.ClientFootprintSource.EnsureShapes();
        var bounds = new Clearance();
        int lowerMates = 0;
        // Some four-poster meshes extend across both halves. Measure the
        // assembled frame from its common seam, including the tops of the posts.
        foreach (var piece in Mobile.BedPieces(map, bed))
        {
            // Mistas uses the pillowless head one Z above its other three
            // slices. Only level it when the complete lower frame is present.
            lowerMates |= FurniturePlacement.LowerMateBit(graphic, bed.Z, piece.Graphic, piece.Z);
            if (!WorldModel.IsFittedBed(piece.Graphic) ||
                !TryGeometry(piece.Graphic, out var model)) continue;
            int origin = alongX ? piece.X * Tile + piece.GroundSubX - cx : piece.Y * Tile + piece.GroundSubY - cy;
            bounds.Include(model, alongX, origin);
        }

        int dz = FurniturePlacement.LowerMateDrop(lowerMates);
        int center = alongX ? cx : cy, cross = alongX ? cy : cx;
        int halfWidth = WorldModel.IsFourPoster(graphic) ? Tile : Tile / 2;
        // Wall courses normally sit on the positive edge of their tile.
        // Check both lanes of a double even when only one meets a wall.
        for (int lane = Math.Max(0, (cross - halfWidth) / Tile); lane <= (cross + halfWidth - 1) / Tile; lane++)
        for (int row = Math.Max(0, center / Tile - 2); row <= center / Tile + 1; row++)
        for (var obj = map.GetTile(alongX ? row : lane, alongX ? lane : row, false); obj != null; obj = obj.TNext)
        {
            if (obj.IsDestroyed || obj is not (Static or Multi or Item { IsMulti: false, OnGround: true })) continue;
            var shape = ShapeAdapter.Get(obj.Graphic);
            if (!bounds.BlocksEnd(shape, alongX, obj.Z - bed.Z - dz) ||
                !TryGeometry(obj.Graphic, out var wall)) continue;
            int origin = row * Tile + (alongX ? obj.GroundSubX : obj.GroundSubY) - center;
            bounds.Wall(wall, alongX, origin);
        }

        placement.Key = key;
        float shift = bounds.Shift / Tile;
        return placement.Shift = alongX ? new(shift, 0, dz) : new(0, shift, dz);
    }

    private struct Clearance
    {
        // The assembled frame's extent from its seam and the end walls (shared FurniturePlacement).
        private ClearanceInterval _interval;
        private bool _initialized;
        private float _top;

        private readonly ClearanceInterval Interval => _initialized ? _interval : ClearanceInterval.Open;

        internal void Include(WorldModel model, bool alongX, int origin)
        {
            var interval = Interval;
            foreach (var vertex in model.Vertices)
            {
                var p = vertex.Position;
                interval = interval.IncludeExtent(origin + (alongX ? p.X : p.Y));
                _top = Math.Max(_top, p.Z);
            }
            _interval = interval;
            _initialized = true;
        }

        internal readonly bool BlocksEnd(StructuralShape shape, bool alongX, int baseZ)
        {
            if (shape?.Class is not (PieceClass.Wall or PieceClass.LowWall or PieceClass.Opening or PieceClass.SeeThrough)
                || !FurniturePlacement.BlocksVertically(baseZ, shape.Top, 0, _top)) return false;
            foreach (var gap in shape.Apertures)
                if (gap.Passable) return false;
            return alongX ? shape.Facing is Facing.East or Facing.West : shape.Facing is Facing.South or Facing.North;
        }

        internal void Wall(WorldModel wall, bool alongX, int origin)
        {
            var interval = Interval;
            foreach (var vertex in wall.Vertices)
                interval = interval.WithBedWall(origin + (alongX ? vertex.Position.X : vertex.Position.Y));
            _interval = interval;
            _initialized = true;
        }

        // Leave half a fine unit for the trim where possible. In a short room
        // balance the two ends, independent of draw order.
        internal readonly float Shift => FurniturePlacement.BedShift(Interval);
    }
}
