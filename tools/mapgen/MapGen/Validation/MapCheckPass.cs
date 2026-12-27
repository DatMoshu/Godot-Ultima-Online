using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;
using GUO.MapGen.Validation.Rules;

namespace GUO.MapGen.Validation;

public sealed class MapCheckParams
{
    /// <summary>Largest height step between two land cells; a higher one cannot be walked.</summary>
    public int MaxStep { get; set; } = 16;
    /// <summary>Largest rise per tile beside a river or lake.</summary>
    public int BankStep { get; set; } = 4;
}

public interface IMapRule
{
    string Name { get; }
    /// <summary>Looks at the map, repairs what it can, and writes what it did to the notes and what it could not to the warnings.</summary>
    void Check(GenIR ir, MapCheckParams p, PassReport report);
}

// The checker. Order matters: the border may make water, the bank and step rules move land, and only then is
// each water body levelled and its surface put back on it.
public sealed class MapCheckPass : IGenerationPass
{
    public static readonly IMapRule[] Rules =
    {
        new EdgeBandRule(), new RiverBankRule(), new StepRule(), new FlatWaterRule(), new WaterSurfaceRule(), new DryObjectsRule(), new GroundMixRule(),
    };

    public string Name => "Map Check";
    public IrFields Reads => IrFields.Height | IrFields.LandId | IrFields.Biome;
    public IrFields Writes => IrFields.Height | IrFields.LandId | IrFields.Biome | IrFields.StaticOps;
    public object CreateDefaultParams() => new MapCheckParams();

    public void Run(GenContext ctx, object parameters)
    {
        foreach (var rule in Rules) rule.Check(ctx.IR, (MapCheckParams)parameters, ctx.Report);
    }
}
