// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
#if GODOT
using GUO.Assets;
namespace GUO.Game.GameObjects
#else
using ClassicUO.Assets;
namespace ClassicUO.Game.GameObjects
#endif
{
    // The classic view places art by its screen point only: a step of (+1, +1) tiles and +11 Z
    // draws it at the same pixels (44 down, 44 up). Shards use that to keep hanging art in front
    // of what it hangs from: Britain's inn sign (0x0BB4) is at 1501,1627 Z 25, one such step in
    // front of its bracket (0x0B9C, 1500,1626 Z 14), so it is sorted after the wall behind it.
    // Any other view (2:1, 3D) shows the step: the sign rose above its bracket. Its place is where
    // it hangs, one or two steps back along the classic view ray, onto a wall spanning that height
    // or onto another hanging (a bracket) at that height. Draw order is untouched.
    internal static class HangingArt
    {
        internal const int ZPerStep = 11;

        // How many classic view-ray steps (each -1, -1 tile and -11 Z) the art stands in front of
        // what it hangs from; 0 when it hangs where it is, or isn't hanging art.
        internal static int StepsBack(GameObject obj)
        {
            if (!IsHanging(obj, out var data) || data.IsWall || data.IsWindow) return 0;
            var map = obj.World?.Map;
            if (map == null) return 0;
            // A wall on its own tile or along its west or north edge holds it where it is.
            if (WallSpans(map, obj.X, obj.Y, obj.Z) || WallSpans(map, obj.X - 1, obj.Y, obj.Z) || WallSpans(map, obj.X, obj.Y - 1, obj.Z))
                return 0;
            for (int step = 1; step <= 2; step++)
            {
                int x = obj.X - step, y = obj.Y - step, z = obj.Z - ZPerStep * step;
                if (x < 0 || y < 0) break;
                if (WallSpans(map, x, y, z)) return step;
                for (var o = map.GetTile(x, y, false); o != null; o = o.TNext)
                    if (o != obj && IsHanging(o, out var other) && !other.IsWall && !other.IsWindow && Math.Abs(o.Z - z) <= 2)
                        return step;
            }
            return 0;
        }

        internal enum Wall : byte { None, West, North }

        private static readonly Dictionary<ushort, (Wall Side, float Top)> Walls = new();

        // Which tile edge's wall thin hanging art (paintings, tapestries, shields) hangs on, and
        // the highest Z its art reaches on that wall; None for anything else. In the classic art
        // the tile's north corner is at (width / 2, height - 44): on the north edge's plane a pixel
        // u across and e down from it is at Z (u - e) / 4, on the west edge's (-u - e) / 4.
        // A hanging's top edge is level on its own wall: across its columns, the topmost pixels'
        // Z varies far less on that plane than on the other (tapestry pieces straddle the corner,
        // so which side of it the art is on doesn't tell). It must also be raised (its lowest
        // pixel at least 1 Z up the wall): a book lying near the corner isn't a hanging.
        internal static (Wall Side, float Top) WallOf(ushort graphic)
        {
            if (Walls.TryGetValue(graphic, out var known)) return known;
            ref var data = ref Client.Game.UO.FileManager.TileData.StaticData[graphic];
            var result = (Wall.None, 0f);
            if (data.Height <= 1 && !data.IsSurface && !data.IsWet && !data.IsWall && !data.IsWindow && !data.IsDoor && !data.IsFoliage)
            {
                var art = Client.Game.UO.FileManager.Arts.GetArt((uint)(graphic + ArtLoader.MAX_LAND_DATA_INDEX_COUNT));
                int w = art.Width, h = art.Height, columns = 0;
                float northLow = float.MaxValue, northTop = float.MinValue, westLow = float.MaxValue, westTop = float.MinValue;
                float northEdgeLow = float.MaxValue, northEdgeHigh = float.MinValue, westEdgeLow = float.MaxValue, westEdgeHigh = float.MinValue;
                if (w > 0 && h > 0 && art.Pixels.Length == w * h)
                    for (int px = 0; px < w; px++)
                    {
                        bool top = true;
                        for (int py = 0; py < h; py++)
                        {
                            if ((art.Pixels[py * w + px] >> 24) == 0) continue;
                            float u = px + .5f - w / 2f, e = py + .5f - (h - 44);
                            float north = (u - e) / 4, west = (-u - e) / 4;
                            northLow = Math.Min(northLow, north); northTop = Math.Max(northTop, north);
                            westLow = Math.Min(westLow, west); westTop = Math.Max(westTop, west);
                            if (!top) continue;
                            top = false; columns++;
                            northEdgeLow = Math.Min(northEdgeLow, north); northEdgeHigh = Math.Max(northEdgeHigh, north);
                            westEdgeLow = Math.Min(westEdgeLow, west); westEdgeHigh = Math.Max(westEdgeHigh, west);
                        }
                    }
                float northLevel = northEdgeHigh - northEdgeLow, westLevel = westEdgeHigh - westEdgeLow;
                if (columns >= 8)
                {
                    if (northLevel <= 6 && northLevel * 2 < westLevel && northLow >= 1) result = (Wall.North, northTop);
                    else if (westLevel <= 6 && westLevel * 2 < northLevel && westLow >= 1) result = (Wall.West, westTop);
                }
            }
            return Walls[graphic] = result;
        }

        // Art without height that isn't a surface: wall hangings, signs, brackets, banners.
        private static bool IsHanging(GameObject obj, out StaticTiles data)
        {
            switch (obj)
            {
                case Static st: data = st.ItemData; break;
                case Multi mt: data = mt.ItemData; break;
                case Item { IsMulti: false, OnGround: true } it: data = it.ItemData; break;
                default: data = default; return false;
            }
            return data.Height == 0 && !data.IsSurface && !data.IsWet;
        }

        private static bool WallSpans(Map.Map map, int x, int y, int z)
        {
            for (var o = map.GetTile(x, y, false); o != null; o = o.TNext)
            {
                StaticTiles data;
                if (o is Static st) data = st.ItemData;
                else if (o is Multi mt) data = mt.ItemData;
                else continue;
                if ((data.IsWall || data.IsWindow) && o.Z <= z && z <= o.Z + Math.Max((int)data.Height, 1)) return true;
            }
            return false;
        }
    }
}
