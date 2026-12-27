using GUO.MapGen.Data;

namespace GUO.MapGen.IR;

/// <summary>
/// The map while it is being turned into tiles. Every pass reads and writes only this object. Dense fields are
/// flat arrays indexed y * Width + x and are allocated when a pass first writes them.
/// </summary>
public sealed class GenIR(ushort width, ushort height, ulong seed, TileCatalogue tiles)
{
    public ushort Width { get; } = width;
    public ushort Height { get; } = height;
    public ulong Seed { get; } = seed;
    public TileCatalogue Tiles { get; } = tiles;
    public RectU16 Scope { get; } = new(0, 0, (ushort)(width - 1), (ushort)(height - 1));

    public sbyte[]? Height_Z;
    public byte[]? Slope;
    public byte[]? Biome;     // BiomeId
    public ushort[]? LandId;

    public List<StaticOp> StaticOps { get; } = new();
    /// <summary>Objects placed on water on purpose (things lying on the sea bed).</summary>
    internal HashSet<StaticOp> WaterPlacements { get; } = new();
    public List<RoadSegment> Roads { get; } = new();
    public Dictionary<string, PassReport> Reports { get; } = new();

    private Placement.OccupancyGrid? _occupancy;
    /// <summary>Which cells already hold a plant or rock, and the ground height each was placed on.</summary>
    public Placement.OccupancyGrid Occupancy => _occupancy ??= new Placement.OccupancyGrid(this);

    /// <summary>The water surface lies this far below sea level; the bed beside land this far.</summary>
    public const int OceanDepth = 5, ShoreDigDepth = 15;
    public int SeaLevelZ { get; set; }
    public int OceanZ => SeaLevelZ - OceanDepth;
    public int ShoreDigZ => SeaLevelZ - ShoreDigDepth;

    public int TileCount => Width * Height;
    public int Index(int x, int y) => y * Width + x;

    public bool IsWater(int i) =>
        Biome is not null && (BiomeId)Biome[i] is BiomeId.DeepWater or BiomeId.ShallowWater or BiomeId.River
        || LandId is not null && Array.IndexOf(Tiles.Ground.Water, LandId[i]) >= 0;

    public void AddWaterPlacement(StaticOp op)
    {
        StaticOps.Add(op);
        WaterPlacements.Add(op);
    }

    public void EnsureField(IrFields field)
    {
        if ((field & IrFields.Height) != 0) Height_Z ??= new sbyte[TileCount];
        if ((field & IrFields.Slope) != 0) Slope ??= new byte[TileCount];
        if ((field & IrFields.Biome) != 0) Biome ??= new byte[TileCount];
        if ((field & IrFields.LandId) != 0) LandId ??= new ushort[TileCount];
    }
}
