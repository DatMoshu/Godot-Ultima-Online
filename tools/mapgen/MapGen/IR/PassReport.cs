namespace GUO.MapGen.IR;

public sealed class PassReport
{
    public required string PassName { get; init; }
    public TimeSpan Elapsed { get; set; }
    public int TilesTouched { get; set; }
    public int StaticsAdded { get; set; }
    public int StaticsRemoved { get; set; }
    public List<string> Warnings { get; } = new();
    public List<string> Notes { get; } = new();
}
