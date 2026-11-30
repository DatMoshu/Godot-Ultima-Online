using CentrED.MapGen.IR;

namespace CentrED.MapGen.World;

/// <summary>Everything a <c>uomap.world/1</c> folder holds that the engine can supply today, as plain arrays and records.</summary>
public sealed class WorldData
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int SeaLevel { get; init; }
    public required int HeightMin { get; init; }
    public required int HeightMax { get; init; }
    public required short[] RasterHeight { get; init; }
    public required byte[] RasterBiome { get; init; }
    public required byte[] RasterWater { get; init; }
    public required byte[] RasterWaterDepth { get; init; }
    public required byte[] RasterMaterial { get; init; }
    public required byte[] RasterSlope { get; init; }
    public required byte[] RasterNetwork { get; init; }
    public required SortedDictionary<string, object?> Networks { get; init; }
    public required SortedDictionary<string, object?> Places { get; init; }
    public int DroppedGates { get; init; }
    public int SkippedEdges { get; init; }
}

/// <summary>Turns a generated <see cref="GenIR"/> into world-model data. Pure: no files, no client data, no tile ids in the result.</summary>
public static class WorldBuilder
{
    public static WorldData Build(GenIR ir, MaterialMap materials)
    {
        if (ir.Height_Z is null || ir.Biome is null || ir.LandId is null)
            throw new InvalidOperationException("world export needs Height, Biome and LandId in the IR");
        int w = ir.Width, h = ir.Height, n = w * h;
        int sea = ir.SeaLevelZ;

        // Which land ids draw water. This is the only place engine tile ids are read; they never leave this method.
        var waterTile = new bool[65536];
        void Mark(IEnumerable<ushort>? ids) { if (ids != null) foreach (var id in ids) waterTile[id] = true; }
        Mark(ir.Tables.Water);
        Mark(ir.Tables.River);
        foreach (var b in new[] { BiomeId.DeepWater, BiomeId.ShallowWater, BiomeId.River })
            if (ir.Tables.Land.TryGetValue(b, out var ids)) Mark(ids);

        var height = new short[n];
        int hMin = int.MaxValue, hMax = int.MinValue;
        for (int i = 0; i < n; i++)
        {
            int z = ir.Height_Z[i];
            height[i] = (short)z;
            if (z < hMin) hMin = z;
            if (z > hMax) hMax = z;
        }

        // Water rule. The biome decides first: DeepWater and ShallowWater are ocean, River is river. A tile whose biome
        // says land but whose final land id is a water tile (an inland pond, a carved basin, a dug shore) is a lake.
        // Dry Beach tiles with an ocean or lake tile as a 4-neighbour are shore. Everything else is none.
        var water = new byte[n];
        for (int i = 0; i < n; i++)
        {
            var biome = (BiomeId)ir.Biome[i];
            water[i] = biome is BiomeId.DeepWater or BiomeId.ShallowWater ? WorldVocab.WaterOcean
                : biome == BiomeId.River ? WorldVocab.WaterRiver
                : waterTile[ir.LandId[i]] ? WorldVocab.WaterLake
                : WorldVocab.WaterNone;
        }
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = y * w + x;
            if (water[i] != WorldVocab.WaterNone || (BiomeId)ir.Biome[i] != BiomeId.Beach) continue;
            if (IsStillWater(water, w, h, x - 1, y) || IsStillWater(water, w, h, x + 1, y) ||
                IsStillWater(water, w, h, x, y - 1) || IsStillWater(water, w, h, x, y + 1))
                water[i] = WorldVocab.WaterShore;
        }

        var depth = new byte[n];
        for (int i = 0; i < n; i++)
            if (water[i] is WorldVocab.WaterOcean or WorldVocab.WaterLake or WorldVocab.WaterRiver)
                depth[i] = (byte)Math.Clamp(sea - ir.Height_Z[i], 0, 255);

        // Networks first: roads and rivers feed the network raster and, for roads, the material of road tiles.
        var network = new byte[n];
        var roadKind = new sbyte[n];
        Array.Fill(roadKind, (sbyte)-1);
        var (networks, skipped, roadEnds) = BuildNetworks(ir, water, network, roadKind);

        int waterBed = Array.IndexOf(WorldVocab.Material, "water_bed");
        var material = new byte[n];
        for (int i = 0; i < n; i++)
        {
            byte m = materials.ForBiome(ir.Biome[i]);
            if ((BiomeId)ir.Biome[i] == BiomeId.Road && roadKind[i] >= 0) m = materials.ForRoad((RoadKind)roadKind[i]);
            if (water[i] is WorldVocab.WaterOcean or WorldVocab.WaterLake or WorldVocab.WaterRiver) m = (byte)waterBed;
            material[i] = m;
        }

        var slope = new byte[n];
        if (ir.Slope is { } s) Array.Copy(s, slope, n);
        else
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, z0 = ir.Height_Z[i], d = 0;
                if (x > 0) d = Math.Max(d, Math.Abs(z0 - ir.Height_Z[i - 1]));
                if (x + 1 < w) d = Math.Max(d, Math.Abs(z0 - ir.Height_Z[i + 1]));
                if (y > 0) d = Math.Max(d, Math.Abs(z0 - ir.Height_Z[i - w]));
                if (y + 1 < h) d = Math.Max(d, Math.Abs(z0 - ir.Height_Z[i + w]));
                slope[i] = (byte)Math.Min(255, d);
            }

        var biomeRaster = new byte[n];
        for (int i = 0; i < n; i++) biomeRaster[i] = WorldVocab.BiomeIndex(ir.Biome[i]);

        var (places, dropped) = BuildPlaces(ir, roadEnds);
        return new WorldData
        {
            Width = w, Height = h, SeaLevel = sea, HeightMin = n == 0 ? 0 : hMin, HeightMax = n == 0 ? 0 : hMax,
            RasterHeight = height, RasterBiome = biomeRaster, RasterWater = water, RasterWaterDepth = depth,
            RasterMaterial = material, RasterSlope = slope, RasterNetwork = network,
            Networks = networks, Places = places, DroppedGates = dropped, SkippedEdges = skipped,
        };
    }

    private static bool IsStillWater(byte[] water, int w, int h, int x, int y) =>
        x >= 0 && y >= 0 && x < w && y < h && water[y * w + x] is WorldVocab.WaterOcean or WorldVocab.WaterLake;

    private sealed class NodeInfo
    {
        public string Id = "";
        public int RiverStarts, RiverEnds, RoadEnds;
    }

    private static (SortedDictionary<string, object?> Doc, int Skipped, Dictionary<(int, int), string> RoadEndEdge) BuildNetworks(
        GenIR ir, byte[] water, byte[] network, sbyte[] roadKind)
    {
        int w = ir.Width, h = ir.Height;
        var nodes = new Dictionary<(int, int), NodeInfo>();
        var order = new List<(int X, int Y)>();
        var edges = new List<SortedDictionary<string, object?>>();
        var roadEndEdge = new Dictionary<(int, int), string>();
        int skipped = 0;

        NodeInfo Node((int X, int Y) p)
        {
            if (!nodes.TryGetValue(p, out var info))
            {
                nodes[p] = info = new NodeInfo { Id = $"node:{nodes.Count}" };
                order.Add(p);
            }
            return info;
        }

        static List<(int X, int Y)> Dedupe(IEnumerable<(ushort X, ushort Y)> path)
        {
            var list = new List<(int X, int Y)>();
            foreach (var (x, y) in path)
                if (list.Count == 0 || list[^1] != (x, y)) list.Add((x, y));
            return list;
        }

        bool InWorld(List<(int X, int Y)> p) => p.All(q => q.X < w && q.Y < h);

        for (int i = 0; i < ir.Rivers.Count; i++)
        {
            var seg = ir.Rivers[i];
            var path = Dedupe(seg.Path);
            if (path.Count < 2 || !InWorld(path)) { skipped++; continue; }
            Node(path[0]).RiverStarts++;
            Node(path[^1]).RiverEnds++;
            float flow = 0;
            foreach (var f in seg.Flow) if (float.IsFinite(f) && f > flow) flow = f;
            edges.Add(Edge($"river:{i}", "river", path, flow, nodes));
            Rasterise(path, network, w, WorldVocab.NetRiver, null, 0);
        }
        for (int i = 0; i < ir.Roads.Count; i++)
        {
            var seg = ir.Roads[i];
            var path = Dedupe(seg.Path);
            if (path.Count < 2 || !InWorld(path)) { skipped++; continue; }
            Node(path[0]).RoadEnds++;
            Node(path[^1]).RoadEnds++;
            string id = $"road:{i}";
            string cls = seg.IsStreet ? "street" : seg.Kind == RoadKind.Dirt ? "trail" : "road";
            var edge = Edge(id, cls, path, null, nodes);
            edge["width"] = seg.Width ?? 1;
            edges.Add(edge);
            roadEndEdge.TryAdd(path[0], id);
            roadEndEdge.TryAdd(path[^1], id);
            Rasterise(path, network, w, seg.IsStreet ? WorldVocab.NetStreet : seg.Kind == RoadKind.Dirt ? WorldVocab.NetTrail : WorldVocab.NetRoad, roadKind, (sbyte)seg.Kind);
        }

        var gates = new HashSet<(int, int)>();
        foreach (var poi in ir.Pois)
            if (poi.Gates != null) foreach (var g in poi.Gates) gates.Add((g.X, g.Y));

        var nodeDocs = new List<SortedDictionary<string, object?>>();
        foreach (var p in order)
        {
            var info = nodes[p];
            bool wet = water[p.Y * w + p.X] is WorldVocab.WaterOcean or WorldVocab.WaterLake;
            int rivers = info.RiverStarts + info.RiverEnds, degree = rivers + info.RoadEnds;
            string kind =
                gates.Contains(p) && info.RoadEnds > 0 ? "gate"
                : info.RiverEnds > 0 && wet ? "mouth"
                : rivers > 0 && info.RoadEnds > 0 ? "junction"
                : info.RoadEnds > 0 ? (degree >= 3 ? "junction" : "end")
                : degree >= 3 ? "confluence"
                : info.RiverStarts > 0 ? "source"
                : "end";
            nodeDocs.Add(new() { ["id"] = info.Id, ["x"] = p.X, ["y"] = p.Y, ["kind"] = kind });
        }

        return (new SortedDictionary<string, object?>
        {
            ["schema"] = "uomap.networks/1", ["nodes"] = nodeDocs, ["edges"] = edges,
        }, skipped, roadEndEdge);
    }

    private static SortedDictionary<string, object?> Edge(string id, string cls, List<(int X, int Y)> path, float? flow,
        Dictionary<(int, int), NodeInfo> nodes)
    {
        var doc = new SortedDictionary<string, object?>
        {
            ["id"] = id, ["class"] = cls, ["from"] = nodes[path[0]].Id, ["to"] = nodes[path[^1]].Id, ["width"] = 1,
            ["path"] = path.Select(p => new[] { p.X, p.Y }).ToList(),
        };
        if (flow.HasValue) doc["flow"] = (double)flow.Value;
        return doc;
    }

    /// <summary>Stamps a polyline into a raster with Bresenham lines between consecutive vertices.</summary>
    private static void Rasterise(List<(int X, int Y)> path, byte[] raster, int width, byte value, sbyte[]? kinds, sbyte kind)
    {
        void Put(int x, int y)
        {
            raster[y * width + x] = value;
            if (kinds != null) kinds[y * width + x] = kind;
        }
        Put(path[0].X, path[0].Y);
        for (int k = 1; k < path.Count; k++)
        {
            int x0 = path[k - 1].X, y0 = path[k - 1].Y, x1 = path[k].X, y1 = path[k].Y;
            int dx = Math.Abs(x1 - x0), dy = -Math.Abs(y1 - y0), sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1, err = dx + dy;
            while (true)
            {
                Put(x0, y0);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }
    }

    private static (SortedDictionary<string, object?> Doc, int DroppedGates) BuildPlaces(GenIR ir, Dictionary<(int, int), string> roadEnds)
    {
        var places = new List<SortedDictionary<string, object?>>();
        int dropped = 0;
        foreach (var p in ir.Pois)
        {
            var doc = new SortedDictionary<string, object?>
            {
                ["id"] = $"place:{p.Id}", ["kind"] = WorldVocab.PlaceKindName(p.Kind), ["x"] = (int)p.X, ["y"] = (int)p.Y,
                ["tags"] = string.IsNullOrWhiteSpace(p.Tag) ? new List<string>() : new List<string> { p.Tag },
            };
            if (p.Footprint is { } f)
            {
                // Corners are the centres of the footprint's corner tiles; the polygon is closed.
                doc["boundary"] = new List<int[]>
                {
                    new[] { (int)f.X1, (int)f.Y1 }, new[] { (int)f.X2, (int)f.Y1 }, new[] { (int)f.X2, (int)f.Y2 },
                    new[] { (int)f.X1, (int)f.Y2 }, new[] { (int)f.X1, (int)f.Y1 },
                };
            }
            if (p.Gates is { Count: > 0 })
            {
                // A gate is kept only when a road edge ends on it; the model requires an edge id.
                var gates = new List<SortedDictionary<string, object?>>();
                foreach (var g in p.Gates)
                {
                    if (roadEnds.TryGetValue((g.X, g.Y), out var edge))
                        gates.Add(new() { ["x"] = (int)g.X, ["y"] = (int)g.Y, ["edge"] = edge });
                    else dropped++;
                }
                if (gates.Count > 0) doc["gates"] = gates;
            }
            places.Add(doc);
        }
        return (new SortedDictionary<string, object?> { ["schema"] = "uomap.places/1", ["places"] = places }, dropped);
    }
}
