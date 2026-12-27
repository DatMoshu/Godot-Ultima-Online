using GUO.MapGen.Data;
using GUO.MapGen.IR;
using GUO.MapGen.Noise;
using GUO.MapGen.Pipeline;

namespace GUO.MapGen.Passes.Biome;

public sealed class LandEdgesParams
{
    /// <summary>Share of the sea coast that is beach, 0 to 1. The rest runs straight to the water.</summary>
    public double BeachShare { get; set; } = 0.5;
    /// <summary>How often beaches come and go along the coast; lower means longer beaches, farther apart.</summary>
    public double BeachFrequency { get; set; } = 0.02;
}

// Draws every edge between two kinds of ground from the edge table (uo-tiles.json, edges).
//
//  1. Each cell is one class by its ground type. Per pair one side owns the edge; only owner cells are repainted.
//  2. Beaches: stretches of low, sheltered sea coast get the grass-over-sand edge turned toward the water.
//  3. Bridges: where a pair has no edge tiles, the owner cell becomes the ground the table puts between them.
//  4. Slivers: a cell no edge shape can draw (one-tile strips, checkerboards) joins its neighbour.
//  5. Paint: the smallest shape that covers the neighbours of the other class, a variant picked by a cell hash.
// Everything is decided on class snapshots, never on tiles painted in the same step, so order does not matter.
public sealed class LandEdgesPass : IGenerationPass
{
    private const int BridgeRounds = 6, SliverRounds = 10, BeachMaxRise = 8;

    public string Name => "Land Edges";
    public IrFields Reads => IrFields.LandId | IrFields.Height | IrFields.Biome;
    public IrFields Writes => IrFields.LandId | IrFields.Height | IrFields.Biome;
    public object CreateDefaultParams() => new LandEdgesParams();

    internal enum Cls : byte { None = 0, Grass, Forest, Jungle, Sand, Snow, Mountain, Swamp, Water, Dirt }
    private const int Classes = 10;

    private static readonly string[] Material = { "", "grassland", "forest", "jungle", "beach", "snow", "mountain", "swamp", "water", "dirt" };

    // The pairs that get an edge; the first of each owns it.
    private static readonly (Cls Owner, Cls Other)[] Pairs =
    {
        (Cls.Grass, Cls.Sand), (Cls.Grass, Cls.Mountain), (Cls.Grass, Cls.Forest), (Cls.Grass, Cls.Jungle),
        (Cls.Grass, Cls.Snow), (Cls.Grass, Cls.Swamp), (Cls.Grass, Cls.Water),
        (Cls.Forest, Cls.Sand), (Cls.Forest, Cls.Mountain), (Cls.Forest, Cls.Jungle), (Cls.Forest, Cls.Swamp), (Cls.Forest, Cls.Water),
        (Cls.Sand, Cls.Water), (Cls.Sand, Cls.Jungle), (Cls.Sand, Cls.Mountain), (Cls.Sand, Cls.Dirt),
        (Cls.Snow, Cls.Mountain), (Cls.Snow, Cls.Water),
        (Cls.Jungle, Cls.Water),
        (Cls.Grass, Cls.Dirt), (Cls.Forest, Cls.Dirt), (Cls.Snow, Cls.Dirt), (Cls.Dirt, Cls.Mountain),
    };

    // A cell facing several classes is edged toward the one with most neighbours; ties go to the earlier entry.
    private static readonly Cls[] Priority = { Cls.Water, Cls.Sand, Cls.Mountain, Cls.Snow, Cls.Swamp, Cls.Jungle, Cls.Dirt, Cls.Forest, Cls.Grass };

    internal static Cls ClassOf(BiomeId b) => b switch
    {
        BiomeId.Grassland or BiomeId.Savanna => Cls.Grass,
        BiomeId.Forest or BiomeId.DenseForest => Cls.Forest,
        BiomeId.Jungle => Cls.Jungle,
        BiomeId.Beach or BiomeId.Desert => Cls.Sand,
        BiomeId.Snow or BiomeId.Tundra => Cls.Snow,
        BiomeId.Mountain or BiomeId.HighMountain => Cls.Mountain,
        BiomeId.Swamp or BiomeId.Wetland => Cls.Swamp,
        BiomeId.DeepWater or BiomeId.ShallowWater or BiomeId.River => Cls.Water,
        BiomeId.Road => Cls.Dirt,
        _ => Cls.None,
    };

    private static BiomeId BiomeOf(Cls c) => c switch
    {
        Cls.Grass => BiomeId.Grassland,
        Cls.Forest => BiomeId.Forest,
        Cls.Jungle => BiomeId.Jungle,
        Cls.Sand => BiomeId.Beach,
        Cls.Snow => BiomeId.Snow,
        Cls.Mountain => BiomeId.Mountain,
        Cls.Swamp => BiomeId.Swamp,
        Cls.Water => BiomeId.ShallowWater,
        Cls.Dirt => BiomeId.Road,
        _ => BiomeId.Unassigned,
    };

    public void Run(GenContext ctx, object parameters)
    {
        var p = (LandEdgesParams)parameters;
        var ir = ctx.IR;
        var l = ir.LandId!; var b = ir.Biome!; var z = ir.Height_Z!;
        int w = ir.Width, h = ir.Height, n = ir.TileCount;
        var edges = ir.Tiles.Edges;

        var owner = new bool[Classes, Classes];
        var via = new Cls[Classes, Classes];
        var lut = new ushort[]?[]?[Classes, Classes];
        foreach (var (o, t) in Pairs)
        {
            owner[(int)o, (int)t] = true;
            lut[(int)o, (int)t] = edges.Lookup(Material[(int)o], Material[(int)t]);
            var pair = edges.Find(Material[(int)o], Material[(int)t]);
            if (lut[(int)o, (int)t] is null && pair?.Via is { } v) via[(int)o, (int)t] = (Cls)Array.IndexOf(Material, v.ToLowerInvariant());
        }

        var cls = new Cls[n];
        for (int i = 0; i < n; i++) cls[i] = ClassOf((BiomeId)b[i]);
        var fresh = new bool[n];   // river and lake water
        var beach = PlaceBeaches(ir, p, cls, fresh);

        int bridged = 0;
        for (int round = 0; round < BridgeRounds; round++)
        {
            // Two grounds without an edge between them get a strip of a third: bare earth around snow, grass elsewhere.
            // Rock has no edge against the sea.
            int changed = Bridge((self, c, nb) =>
                self == Cls.Mountain && c == Cls.Water && !fresh[nb] ? Cls.Sand
                : self is Cls.Water or Cls.Mountain or Cls.Snow or Cls.Grass or Cls.Dirt || c == Cls.Water || owner[(int)self, (int)c] || owner[(int)c, (int)self] ? Cls.None
                : c == Cls.Snow && self == Cls.Forest ? Cls.Dirt
                : Cls.Grass);
            // Land runs straight to water that has the dug bed. Plain water tiles (only along the map border) keep sand between.
            changed += Bridge((self, c, nb) =>
                self == Cls.Water || !owner[(int)self, (int)c]
                || c == Cls.Water && !AtBorder(nb) && (fresh[nb] || Array.IndexOf(ir.Tiles.Ground.Water, l[nb]) < 0) ? Cls.None : via[(int)self, (int)c]);
            bridged += changed;
            if (changed == 0) break;
        }

        int absorbed = 0;
        var other = new Cls[n];
        var mask = new byte[n];
        for (int round = 0; ; round++)
        {
            ComputeMasks(cls, w, h, lut, other, mask);
            if (round == SliverRounds) break;
            var next = (Cls[])cls.Clone();
            int changed = 0;
            for (int i = 0; i < n; i++)
            {
                if (other[i] == Cls.None || lut[(int)cls[i], (int)other[i]] is not { } table || table[mask[i]] is { Length: > 0 }) continue;
                next[i] = other[i];
                changed++;
            }
            if (changed == 0) break;
            for (int i = 0; i < n; i++)
            {
                if (next[i] == cls[i]) continue;
                // Take a neighbour's exact ground where there is one, so desert stays desert.
                var ground = BiomeOf(next[i]);
                foreach (int j in Neighbours(i))
                    if (cls[j] == next[i]) { ground = (BiomeId)b[j]; break; }
                Repaint(i, ground);
            }
            cls = next;
            absorbed += changed;
        }

        int painted = 0, hard = 0;
        var newZ = (sbyte[])z.Clone();
        for (int i = 0; i < n; i++)
        {
            var o = other[i];
            if (o == Cls.None) continue;
            int x = i % w, y = i / w;
            if (lut[(int)cls[i], (int)o]?[mask[i]] is not { Length: > 0 } tiles)
            {
                hard++;
                continue;
            }
            l[i] = tiles[FieldOps.Hash(x, y, ir.Seed ^ 0x7A11_5EEDUL) % (uint)tiles.Length];
            painted++;

            int sum = 0, count = 0;
            foreach (var (dx, dy, bit) in EdgeShapes.Around)
                if ((mask[i] & bit) != 0) { sum += z[ir.Index(x + dx, y + dy)]; count++; }
            double mean = (double)sum / count;
            // The table lets some shapes climb toward the other side (a rock lip); other land edges meet halfway.
            int lift = EdgeShapes.ShapeOf(mask[i]) is { } shape ? edges.Find(Material[(int)cls[i]], Material[(int)o])!.ZFor(shape) : 0;
            int target;
            if (lift != 0) target = z[i] + Math.Clamp((int)Math.Round(mean) - z[i], Math.Min(0, lift), Math.Max(0, lift));
            else
            {
                target = (int)Math.Round((z[i] + mean) / 2.0);
                if (o == Cls.Mountain) target = Math.Min(target, z[i]);   // never lifted toward a peak
            }
            newZ[i] = (sbyte)Math.Clamp(target, sbyte.MinValue, sbyte.MaxValue);
        }
        Array.Copy(newZ, z, n);

        // A beach is one tile wide: the edge between the land's own ground and sand, turned toward the sea.
        int beachCells = 0;
        foreach (var (i, towardSea) in beach)
        {
            if (cls[i] is not (Cls.Grass or Cls.Forest or Cls.Jungle or Cls.Swamp)) continue;
            var edge = lut[(int)cls[i], (int)Cls.Sand]?[towardSea] ?? lut[(int)Cls.Grass, (int)Cls.Sand]?[towardSea];
            if (edge is not { Length: > 0 }) continue;
            l[i] = LatticePick.Pick(edge, i % w, i / w, ir.Seed);
            beachCells++;
        }

        int unpaired = 0;
        for (int i = 0; i < n; i++)
        {
            if (i % w + 1 < w && Unpaired(cls[i], cls[i + 1])) unpaired++;
            if (i + w < n && Unpaired(cls[i], cls[i + w])) unpaired++;
        }
        ctx.Report.TilesTouched = painted;
        ctx.Report.Notes.Add($"edge tiles={painted}, beach tiles={beachCells}, cells bridged={bridged}, slivers absorbed={absorbed}");
        if (hard > 0 || unpaired > 0)
            ctx.Report.Warnings.Add($"{hard} edge cells have no tile that fits; {unpaired} neighbours have no edge between them");

        bool Unpaired(Cls a, Cls c) => a != c && a is not (Cls.None or Cls.Water) && c is not (Cls.None or Cls.Water)
            && !owner[(int)a, (int)c] && !owner[(int)c, (int)a];

        // The checker turns the outer ring of the map into plain water after this pass.
        bool AtBorder(int i) => Math.Min(Math.Min(i % w, i / w), Math.Min(w - 1 - i % w, h - 1 - i / w)) <= Validation.Rules.EdgeBandRule.Width + 1;

        IEnumerable<int> Neighbours(int i)
        {
            foreach (var (dx, dy, _) in EdgeShapes.Around)
            {
                int x = i % w + dx, y = i / w + dy;
                if ((uint)x < (uint)w && (uint)y < (uint)h) yield return y * w + x;
            }
        }

        void Repaint(int i, BiomeId ground)
        {
            bool wasWater = ClassOf((BiomeId)b[i]) == Cls.Water, isWater = ClassOf(ground) == Cls.Water;
            b[i] = (byte)ground;
            if (ground == BiomeId.Road) l[i] = LatticePick.Pick(ir.Tiles.Ground.Dirt, i % w, i / w, ir.Seed);
            else if (ir.Tiles.Ground.Land.TryGetValue(ground, out var set)) l[i] = LatticePick.Pick(set, i % w, i / w, ir.Seed);
            if (isWater) z[i] = (sbyte)ir.OceanZ;
            else if (wasWater) z[i] = (sbyte)Math.Max(z[i], ir.OceanZ + 1);
        }

        // One sweep over a snapshot: the first neighbour for which the rule names a class turns the cell into it.
        int Bridge(Func<Cls, Cls, int, Cls> rule)
        {
            var next = (Cls[])cls.Clone();
            int changed = 0;
            for (int i = 0; i < n; i++)
            {
                if (cls[i] == Cls.None) continue;
                foreach (var (dx, dy, _) in EdgeShapes.Around)
                {
                    int x = i % w + dx, y = i / w + dy;
                    if ((uint)x >= (uint)w || (uint)y >= (uint)h) continue;
                    int j = y * w + x;
                    if (cls[j] == Cls.None || cls[j] == cls[i]) continue;
                    var to = rule(cls[i], cls[j], j);
                    if (to == Cls.None) continue;
                    next[i] = to;
                    break;
                }
                if (next[i] == cls[i]) continue;
                Repaint(i, BiomeOf(next[i]));
                changed++;
            }
            cls = next;
            return changed;
        }
    }

    // Which coast cells are beach, with their mask of sea neighbours. A slow noise plus shelter (little sea in the
    // 11x11 window) ranks the low coast cells and the top BeachShare of them are beach. Also marks fresh water:
    // rivers, and water bodies that neither reach the map border nor hold 0.5% of the map.
    private static Dictionary<int, byte> PlaceBeaches(GenIR ir, LandEdgesParams p, Cls[] cls, bool[] fresh)
    {
        int w = ir.Width, h = ir.Height, n = cls.Length;
        var b = ir.Biome!; var z = ir.Height_Z!;
        var sea = new bool[n];
        var seen = new bool[n];
        var body = new List<int>();
        for (int s = 0; s < n; s++)
        {
            if (cls[s] != Cls.Water || seen[s]) continue;
            body.Clear();
            body.Add(s);
            seen[s] = true;
            bool border = false;
            for (int k = 0; k < body.Count; k++)
            {
                int c = body[k], x = c % w, y = c / w;
                border |= x == 0 || y == 0 || x == w - 1 || y == h - 1;
                if (x > 0) Visit(c - 1);
                if (x < w - 1) Visit(c + 1);
                if (y > 0) Visit(c - w);
                if (y < h - 1) Visit(c + w);
            }
            bool large = border || body.Count > 0.005 * n;
            foreach (int c in body)
            {
                sea[c] = large && (BiomeId)b[c] != BiomeId.River;
                fresh[c] = !sea[c];
            }
        }

        // Summed-area table of sea cells for the shelter term.
        var sat = new int[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        for (int x = 0, row = 0; x < w; x++)
        {
            row += sea[y * w + x] ? 1 : 0;
            sat[(y + 1) * (w + 1) + x + 1] = sat[y * (w + 1) + x + 1] + row;
        }

        var noise = FieldOps.Octaves(ir.Seed, 0xBEAC4_0001UL, 2);
        var coast = new List<(int Cell, byte Mask, double Rank)>();
        for (int i = 0; i < n; i++)
        {
            if (cls[i] is not (Cls.Grass or Cls.Forest or Cls.Jungle or Cls.Swamp) || z[i] - ir.OceanZ > BeachMaxRise) continue;
            int cx = i % w, cy = i / w;
            byte mask = 0;
            foreach (var (dx, dy, bit) in EdgeShapes.Around)
            {
                int x = cx + dx, y = cy + dy;
                if ((uint)x < (uint)w && (uint)y < (uint)h && sea[y * w + x]) mask |= bit;
            }
            if (mask == 0) continue;
            int x0 = Math.Max(0, cx - 5), x1 = Math.Min(w, cx + 6), y0 = Math.Max(0, cy - 5), y1 = Math.Min(h, cy + 6);
            double open = (double)(sat[y1 * (w + 1) + x1] - sat[y0 * (w + 1) + x1] - sat[y1 * (w + 1) + x0] + sat[y0 * (w + 1) + x0]) / ((x1 - x0) * (y1 - y0));
            coast.Add((i, mask, FieldOps.Fbm(noise, cx, cy, p.BeachFrequency) + 1.2 * (0.5 - open)));
        }
        int take = (int)Math.Round(Math.Clamp(p.BeachShare, 0, 1) * coast.Count);
        return coast.OrderByDescending(c => c.Rank).ThenBy(c => c.Cell).Take(take).ToDictionary(c => c.Cell, c => c.Mask);

        void Visit(int c)
        {
            if (seen[c] || cls[c] != Cls.Water) return;
            seen[c] = true;
            body.Add(c);
        }
    }

    // For each cell: the class it blends into (None when it owns no edge here) and the mask of neighbours in it.
    private static void ComputeMasks(Cls[] cls, int w, int h, ushort[]?[]?[,] lut, Cls[] other, byte[] mask)
    {
        Span<int> count = stackalloc int[Classes];
        Span<byte> m = stackalloc byte[Classes];
        for (int i = 0; i < cls.Length; i++)
        {
            other[i] = Cls.None;
            mask[i] = 0;
            var self = cls[i];
            if (self is Cls.None or Cls.Water) continue;
            count.Clear();
            m.Clear();
            foreach (var (dx, dy, bit) in EdgeShapes.Around)
            {
                int x = i % w + dx, y = i / w + dy;
                if ((uint)x >= (uint)w || (uint)y >= (uint)h) continue;
                var c = cls[y * w + x];
                if (c == self || c == Cls.None || c != Cls.Water && lut[(int)self, (int)c] is null) continue;
                count[(int)c]++;
                m[(int)c] |= bit;
            }
            var best = Cls.None;
            foreach (var c in Priority)   // water has no edge tile, so it never wins
                if (c != Cls.Water && count[(int)c] > (best == Cls.None ? 0 : count[(int)best])) best = c;
            if (best == Cls.None) continue;
            other[i] = best;
            // A cell touching sand and water is edged toward the sand and faces the whole shore.
            mask[i] = best == Cls.Sand ? (byte)(m[(int)best] | m[(int)Cls.Water]) : m[(int)best];
        }
    }
}
