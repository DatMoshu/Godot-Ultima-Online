#if TOOLS
namespace GUO.Editor;

using System;
using Godot;
using GUO.Assets;
using GUO.Game;
using GUO.Game.GameObjects;

/// <summary>
/// Blocks load faster than upstream loads them (Land.CalculateNormal, Map.Heights.cs) and must come out the same: the slope of
/// every land tile of blocks all over the map, its corners included, against ClassicUO's own calculation, kept here.
/// </summary>
public partial class EditorSmoke
{
    private readonly record struct LandSlope(bool Stretched, sbyte Average, sbyte Min, int Top, int Right, int Left, int Bottom,
        Vector3 NormalTop, Vector3 NormalRight, Vector3 NormalBottom, Vector3 NormalLeft);

    private void CheckLandLoad()
    {
        var map = _world.Host.World.Map;
        var maps = Client.Game.UO.FileManager.Maps;
        int width = maps.MapBlocksSize[map.Index, 0], height = maps.MapBlocksSize[map.Index, 1];
        int tiles = 0, sloped = 0, wrong = 0;
        string first = "";
        for (int i = 0; i < 400; i++)
        {
            // Along the edges too, where the neighbours are missing.
            int bx = i % 8 == 0 ? i % 16 == 0 ? 0 : width - 1 : i * 97 % width;
            int by = i % 8 == 4 ? i % 16 == 4 ? 0 : height - 1 : i * 61 % height;
            var chunk = map.GetChunk2(bx, by, load: true);
            for (int cell = 0; cell < 64; cell++)
            {
                for (GameObject o = chunk?.GetHeadObject(cell & 7, cell >> 3); o != null; o = o.TNext)
                {
                    if (o is not Land land) continue;
                    LandSlope wanted = UpstreamSlope(map, land);
                    bool has = land.IsStretched;
                    var got = new LandSlope(has, land.AverageZ, land.MinZ,
                        has ? land.YOffsets.Top : 0, has ? land.YOffsets.Right : 0, has ? land.YOffsets.Left : 0, has ? land.YOffsets.Bottom : 0,
                        has ? land.NormalTop : default, has ? land.NormalRight : default, has ? land.NormalBottom : default, has ? land.NormalLeft : default);
                    tiles++;
                    if (has) sloped++;
                    if (got == wanted) continue;
                    if (wrong++ == 0) first = $"{land.X},{land.Y}: {got}, upstream {wanted}";
                }
            }
        }

        _speedReport["land_tiles"] = tiles;
        _speedReport["land_tiles_sloped"] = sloped;
        if (wrong > 0) GD.Print($"[GUO smoke] {wrong} land tiles differ from upstream's, first {first}");
        SpeedExpect(tiles > 20_000 && sloped > 1_000 && wrong == 0, "land_loads_as_upstream_loads_it");
    }

    // ClassicUO's Land.ApplyStretch. A tile that is not stretched keeps no corners and no normals.
    private static LandSlope UpstreamSlope(GUO.Game.Map.Map map, Land land)
    {
        int x = land.X, y = land.Y;
        sbyte z = land.Z;
        if (land.TileData.TexID == 0 && land.TileData.IsWet
            || Client.Game.UO.FileManager.Texmaps.File.GetValidRefEntry(land.TileData.TexID).Length <= 0) return new LandSlope(false, z, z, 0, 0, 0, 0, default, default, default, default);

        sbyte zTop = z, zRight = map.GetTileZ(x + 1, y), zLeft = map.GetTileZ(x, y + 1), zBottom = map.GetTileZ(x + 1, y + 1);
        sbyte average = Math.Abs(zTop - zBottom) <= Math.Abs(zLeft - zRight) ? (sbyte)((zTop + zBottom) >> 1) : (sbyte)((zLeft + zRight) >> 1);
        sbyte min = Math.Min(zTop, Math.Min(zRight, Math.Min(zLeft, zBottom)));
        sbyte t10 = map.GetTileZ(x, y - 1), t20 = map.GetTileZ(x + 1, y - 1), t01 = map.GetTileZ(x - 1, y), t31 = map.GetTileZ(x + 2, y);
        sbyte t02 = map.GetTileZ(x - 1, y + 1), t32 = map.GetTileZ(x + 2, y + 1), t13 = map.GetTileZ(x, y + 2), t23 = map.GetTileZ(x + 1, y + 2);
        bool stretched = UpstreamNormal(z, t10, zRight, zLeft, t01, out Vector3 top);
        stretched |= UpstreamNormal(zRight, t20, t31, zBottom, z, out Vector3 right);
        stretched |= UpstreamNormal(zBottom, zRight, t32, t23, zLeft, out Vector3 bottom);
        stretched |= UpstreamNormal(zLeft, z, zBottom, t13, t02, out Vector3 left);
        return stretched
            ? new LandSlope(true, average, min, zTop * 4, zRight * 4, zLeft * 4, zBottom * 4, top, right, bottom, left)
            : new LandSlope(false, average, min, 0, 0, 0, 0, default, default, default, default);
    }

    // ClassicUO's Land.CalculateNormal.
    private static bool UpstreamNormal(sbyte tile, sbyte top, sbyte right, sbyte bottom, sbyte left, out Vector3 normal)
    {
        if (tile == top && tile == right && tile == bottom && tile == left)
        {
            normal = new Vector3(0, 0, 1f);
            return false;
        }

        Vector3 Corner(int x, int y, int height) => new(x, y, (height - tile) * 4);
        Vector3 sum = Corner(-22, 22, bottom).Cross(Corner(-22, -22, left));
        sum += Corner(22, 22, right).Cross(Corner(-22, 22, bottom));
        sum += Corner(22, -22, top).Cross(Corner(22, 22, right));
        sum += Corner(-22, -22, left).Cross(Corner(22, -22, top));
        normal = sum.Normalized();
        return true;
    }
}
#endif
