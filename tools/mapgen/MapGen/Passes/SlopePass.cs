using GUO.MapGen.IR;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes;

// Largest height step to a straight neighbour, per cell; the plant passes keep off steep ground.
public sealed class SlopePass : IGenerationPass
{
    public string Name => "Slope";
    public IrFields Reads => IrFields.Height;
    public IrFields Writes => IrFields.Slope;
    public object CreateDefaultParams() => new();

    public void Run(GenContext ctx, object parameters)
    {
        var ir = ctx.IR;
        var z = ir.Height_Z!;
        int w = ir.Width, h = ir.Height;
        Strips.Each(h, (y1, y2) =>
        {
            for (int y = y1; y < y2; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, d = 0;
                if (x > 0) d = Math.Max(d, Math.Abs(z[i] - z[i - 1]));
                if (x < w - 1) d = Math.Max(d, Math.Abs(z[i] - z[i + 1]));
                if (y > 0) d = Math.Max(d, Math.Abs(z[i] - z[i - w]));
                if (y < h - 1) d = Math.Max(d, Math.Abs(z[i] - z[i + w]));
                ir.Slope![i] = (byte)d;
            }
        });
    }
}
