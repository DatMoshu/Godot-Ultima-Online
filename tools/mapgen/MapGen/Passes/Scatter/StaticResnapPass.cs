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

        var orphans = new HashSet<StaticOp>();
        int broken = 0;
        foreach (var group in ir.Removed.Count == 0 ? Array.Empty<StaticOp[]>() : ir.Occupancy.Groups)
        {
            int left = group.Count(op => !ir.Removed.Contains(op));
            if (left == 0 || left == group.Length) continue;
            broken++;
            orphans.UnionWith(group);
        }
        if (orphans.Count > 0) ops.RemoveAll(orphans.Contains);
        // An object equal to an earlier one on its cell goes. `newest` holds per cell the place of its last object, `older`
        // per object that of the one before it on the same cell; both count from 1.
        var newest = new int[ir.TileCount];
        var older = new int[ops.Count];
        int kept = 0;
        for (int k = 0; k < ops.Count; k++)
        {
            var op = ops[k];
            int cell = ir.Index(op.X, op.Y), same = newest[cell];
            while (same != 0 && ops[same - 1] != op) same = older[same - 1];
            if (same != 0) continue;
            older[kept] = newest[cell];
            ops[kept++] = op;
            newest[cell] = kept;
        }
        ops.RemoveRange(kept, ops.Count - kept);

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
