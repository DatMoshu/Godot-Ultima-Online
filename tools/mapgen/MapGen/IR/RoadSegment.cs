namespace GUO.MapGen.IR;

public enum RoadKind : byte { Dirt = 0, Paved = 1 }

public sealed class RoadSegment
{
    public List<(ushort X, ushort Y)> Path { get; } = new();
    public RoadKind Kind { get; init; } = RoadKind.Dirt;
    public int Width { get; init; } = 3;
}
