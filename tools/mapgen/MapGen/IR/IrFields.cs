namespace GUO.MapGen.IR;

/// <summary>Which fields a pass reads and writes; the runner refuses an order in which a pass reads what nothing wrote.</summary>
[Flags]
public enum IrFields : uint
{
    None = 0,
    Height = 1 << 0,
    Slope = 1 << 1,
    Biome = 1 << 2,
    LandId = 1 << 3,
    StaticOps = 1 << 4,
    Roads = 1 << 5,
}
