namespace CentrED.MapGen.Pipeline;

// Attributes consumed by the (forthcoming) reflection-based ImGui inspector.
// Defined in the core project so pass param POCOs don't need a UI dependency.

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class TunableRangeAttribute : Attribute
{
    public double Min { get; }
    public double Max { get; }
    public TunableRangeAttribute(double min, double max) { Min = min; Max = max; }
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class TunableDisplayAttribute : Attribute
{
    public string Label { get; }
    public string? Tooltip { get; init; }
    public TunableDisplayAttribute(string label) { Label = label; }
}

/// <summary>
/// The value names one thing: a land tile or static id ("land", "static"), or a
/// file or folder ("file", "dir"). The schema carries it as <c>ref</c>
/// (docs/data_formats.md section 26) so the editor can offer an asset field or
/// a path box; the value itself is unchanged.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class TunableRefAttribute : Attribute
{
    public string Kind { get; }
    public TunableRefAttribute(string kind) { Kind = kind; }
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class TunableTileSetAttribute : Attribute
{
    public string Category { get; }   // e.g. "land", "static"
    public TunableTileSetAttribute(string category) { Category = category; }
}
