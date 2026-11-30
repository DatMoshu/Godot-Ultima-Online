using System.Reflection;
using CentrED.MapGen.Passes.Biome;
using CentrED.MapGen.Passes.Network;
using CentrED.MapGen.Passes.Rooms;
using CentrED.MapGen.Pipeline;
using Xunit;

namespace CentrED.MapGen.Tests;

// The `ref` hint the schema carries (docs/data_formats.md section 26): which pass settings
// name a land tile, a static or a file, so the editor can offer an asset field or a path box.
public class TunableRefTests
{
    private static string? Ref<T>(string property) =>
        typeof(T).GetProperty(property)?.GetCustomAttribute<TunableRefAttribute>()?.Kind;

    [Fact]
    public void Road_tiles_are_land()
    {
        Assert.Equal("land", Ref<RoadCenterlineParams>(nameof(RoadCenterlineParams.CobbleTileId)));
        Assert.Equal("land", Ref<RoadCenterlineParams>(nameof(RoadCenterlineParams.DirtTileId)));
        Assert.Equal("land", Ref<RoadCenterlineParams>(nameof(RoadCenterlineParams.StoneTileId)));
    }

    [Fact]
    public void Room_walls_and_floors_are_statics()
    {
        // RoomsStampPass adds walls and floors as StaticOps.
        foreach (string p in new[] { "WallId", "WallIdNS", "WallIdEW", "FloorId" })
            Assert.Equal("static", Ref<RoomsStampParams>(p));
    }

    [Fact]
    public void Atlas_paths_are_files_and_plain_numbers_have_no_ref()
    {
        Assert.Equal("file", Ref<ReferenceCoastParams>(nameof(ReferenceCoastParams.AtlasPath)));
        Assert.Null(Ref<RoadCenterlineParams>(nameof(RoadCenterlineParams.Width)));
    }
}
