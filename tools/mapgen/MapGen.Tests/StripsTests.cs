using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Noise;
using GUO.MapGen.Passes.Scatter;
using GUO.MapGen.Pipeline;
using GUO.MapGen.Validation;
using GUO.MapGen.Validation.Rules;

namespace GUO.MapGen.Tests;

/// <summary>The fast ways over the whole map against the plain slow ones.</summary>
public class StripsTests
{
    private const int W = 72, H = 200;

    private static bool[] Spots(int seed, double share)
    {
        var rng = new Random(seed);
        return Enumerable.Range(0, W * H).Select(_ => rng.NextDouble() < share).ToArray();
    }

    [Fact]
    public void WhatStripsCollectIsInOrder() =>
        Assert.Equal(Enumerable.Range(0, W * H), Strips.Collect<int>(H, (y1, y2, found) => { for (int i = y1 * W; i < y2 * W; i++) found.Add(i); }));

    [Theory]
    [InlineData(0.002, true), InlineData(0.002, false), InlineData(0.3, true), InlineData(0.3, false), InlineData(0, true), InlineData(1, false)]
    public void DistancesAreExact(double share, bool diagonal)
    {
        var mark = Spots(5, share);
        var got = FieldOps.Distance(mark, true, W, H, diagonal);
        var marked = Enumerable.Range(0, W * H).Where(i => mark[i]).ToList();
        for (int i = 0; i < W * H; i += 7)
            Assert.Equal(marked.Count == 0 ? FieldOps.Far : marked.Min(j => diagonal ? Math.Max(Dx(i, j), Dy(i, j)) : Dx(i, j) + Dy(i, j)), got[i]);

        static int Dx(int i, int j) => Math.Abs(i % W - j % W);
        static int Dy(int i, int j) => Math.Abs(i / W - j / W);
    }

    [Theory]
    [InlineData(1, 0.55), InlineData(2, 0.62), InlineData(3, 0.95), InlineData(4, 0)]
    public void BodiesAreWhatAFloodFillFinds(int seed, double share)
    {
        var part = Spots(seed, share);
        var number = new int[W * H];
        int bodies = 0;
        for (int s = 0; s < W * H; s++)
        {
            if (!part[s] || number[s] != 0) continue;
            var open = new Stack<int>(new[] { s });
            number[s] = ++bodies;
            while (open.TryPop(out int c))
                foreach (var (j, bit) in new Neighbours(c, W, H))
                    if ((bit & (EdgeShapes.N | EdgeShapes.E | EdgeShapes.S | EdgeShapes.W)) != 0 && part[j] && number[j] == 0) { number[j] = bodies; open.Push(j); }
        }
        var got = new int[W * H];
        var found = Bodies.Find(W, H, i => part[i]);
        for (int k = 0; k < found.Count; k++)
            foreach (var run in found[k])
                for (int i = run.From; i < run.To; i++) got[i] = k + 1;
        Assert.Equal(number, got);
    }

    [Fact]
    public void SteepStepsGoAsInFullSweeps()
    {
        var rng = new Random(9);
        var ir = new GenIR(W, H, 1, TileCatalogue.Default);
        ir.EnsureField(IrFields.Height | IrFields.Biome);
        for (int i = 0; i < ir.TileCount; i++)
        {
            ir.Biome![i] = (byte)(rng.Next(6) == 0 ? BiomeId.River : BiomeId.Grassland);
            ir.Height_Z![i] = (sbyte)(i / W is > 60 and < 140 ? rng.Next(-20, 90) : 3);
        }
        var z = (sbyte[])ir.Height_Z!.Clone();
        for (int sweep = 0; sweep < 16; sweep++)
            for (int i = 0; i < z.Length; i++)
            {
                if (i % W + 1 < W) Fix(i, i + 1);
                if (i + W < z.Length) Fix(i, i + W);
            }
        new StepRule().Check(ir, new MapCheckParams(), new PassReport { PassName = "test" });
        Assert.Equal(z, ir.Height_Z);

        void Fix(int a, int b)
        {
            if (Math.Abs(z[a] - z[b]) <= 16) return;
            var (hi, lo) = z[a] > z[b] ? (a, b) : (b, a);
            if (!ir.IsWater(hi)) z[hi] = (sbyte)(z[lo] + 16);
            else if (!ir.IsWater(lo)) z[lo] = (sbyte)(z[hi] - 16);
        }
    }

    [Fact]
    public void ObjectsListedTwiceAndBrokenGroupsGo()
    {
        var ir = TestWorld.Map();
        ir.EnsureField(IrFields.LandId);
        StaticOp one = new(60, 60, 3, 0x0CCA, 0), two = one with { Id = 0x0CCB }, far = new(70, 71, 3, 0x0CCA, 0);
        Assert.True(ir.Occupancy.TryPlace(one, two));
        Assert.True(ir.Occupancy.TryPlace(far, far with { X = 71 }));
        ir.StaticOps.Add(one);
        Assert.Equal(1, ir.RemoveObjects(op => op.X == 71));
        new StaticResnapPass().Run(new GenContext { IR = ir, Rng = new Random(1), Report = new PassReport { PassName = "test" } }, new object());
        Assert.Equal(new[] { one, two }, ir.StaticOps);
    }
}
