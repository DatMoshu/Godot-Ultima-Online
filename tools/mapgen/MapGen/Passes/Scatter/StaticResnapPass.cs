using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes.Scatter;

// Runs after the map checker, which may still move land or drop an object that stood on water: groups that lost
// a piece are removed whole, plants and rocks follow the land under them, and exact duplicates go.
public sealed class StaticResnapPass : IGenerationPass
{
    private const int Sunk = 2;

    public string Name => "Static Resnap";
    public IrFields Reads => IrFields.Height;
    public IrFields Writes => IrFields.StaticOps;
    public object CreateDefaultParams() => new();

    public void Run(GenContext ctx, object parameters)
    {
        var ir = ctx.IR;
        var z = ir.Height_Z!;
        var ops = ir.StaticOps;
        int before = ops.Count;

        var present = new HashSet<StaticOp>(ops);
        var orphans = new HashSet<StaticOp>();
        int broken = 0;
        foreach (var group in ir.Occupancy.Groups)
        {
            int left = group.Count(present.Contains);
            if (left == 0 || left == group.Length) continue;
            broken++;
            orphans.UnionWith(group);
        }
        if (orphans.Count > 0) ops.RemoveAll(orphans.Contains);
        var seen = new HashSet<StaticOp>();
        ops.RemoveAll(op => !seen.Add(op));

        int moved = 0, sunk = 0;
        for (int k = 0; k < ops.Count; k++)
        {
            var op = ops[k];
            int i = ir.Index(op.X, op.Y);
            if (!ir.Occupancy.TryGround(i, out sbyte ground) || ir.IsWater(i)) continue;
            if (z[i] != ground)
            {
                op = ops[k] = op with { Z = (sbyte)Math.Clamp(op.Z + z[i] - ground, sbyte.MinValue, sbyte.MaxValue) };
                moved++;
            }
            if (op.Z < z[i] - Sunk) sunk++;
        }

        ctx.Report.StaticsRemoved = before - ops.Count;
        ctx.Report.Notes.Add($"objects moved with the land={moved}, broken groups removed={broken}, removed in all={before - ops.Count}");
        if (sunk > 0) ctx.Report.Warnings.Add($"{sunk} plants or rocks are sunk into the ground");
    }
}
