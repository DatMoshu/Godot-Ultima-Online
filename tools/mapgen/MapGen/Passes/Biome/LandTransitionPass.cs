using CentrED.MapGen.Data;
using CentrED.MapGen.IR;
using CentrED.MapGen.Noise;
using CentrED.MapGen.Pipeline;

namespace CentrED.MapGen.Passes.Biome;

public sealed class LandTransitionParams
{
    [TunableDisplay("Grass mud banks", Tooltip = "With a Dragon table (--brushes dragon): use its grass2water-dark brush for grass coasts.")]
    public bool GrassMudBanks { get; set; } = false;
    [TunableRef("file")] [TunableDisplay("Measured transition atlas", Tooltip = "Optional local exact-mask frequencies (guo-mapgen prepare --measure writes Data/map-mining/guo-transition-atlas.json). Missing masks keep the transition table's tiles.")]
    public string ReferenceAtlasPath { get; set; } = "";
    [TunableDisplay("Minimum transition samples")]
    [TunableRange(1, 1000)]
    public int ReferenceMinimumSupport { get; set; } = 30;

    // Legacy distance-band knobs from the old Pass B fallback. The brush engine paints
    // exactly one edge tile per boundary cell, the way Felucca does, so these are ignored.
    [TunableDisplay("Beach band width (legacy, ignored)")]
    [TunableRange(0, 8)]
    public int SandBand { get; set; } = 2;

    [TunableDisplay("Dirt band width (legacy, ignored)")]
    [TunableRange(0, 8)]
    public int DirtBand { get; set; } = 0;

    [TunableDisplay("Reserved")] [TunableRange(0, 1)]
    public int Reserved { get; set; } = 0;

    // Legacy: replaced by Sliver passes below (slivers are absorbed, not skipped).
    [TunableDisplay("Min source band (legacy, ignored)")]
    [TunableRange(0, 8)]
    public int MinSourceBand { get; set; } = 0;

    // Was a hard assert that threw out of the pipeline. Now: when true, interior tiles left
    // on a boundary are reported as a warning (never an exception).
    [TunableDisplay("Warn on hard edges", Tooltip = "Report boundary cells that kept a plain interior tile (no transition tile fits). Never throws.")]
    [TunableRange(0, 1)]
    public bool StrictNoGrassSurvivors { get; set; } = true;

    // When the owner cell sits this many Z above the water it faces, the grass->water
    // brush (sand bank with grass top) is used even for sand/forest owners: it reads as a
    // low bluff instead of a flat beach. 0 disables.
    [TunableDisplay("Cliff dz threshold", Tooltip = "Owner cells this far above the water they face use the Grassland->Water bank tiles. 0 = disabled.")]
    [TunableRange(0, 16)]
    public int CliffDzThreshold { get; set; } = 6;

    // Relative flatten: an edge cell between two land biomes is pulled halfway toward the
    // mean Z of the neighbours it blends into (no more absolute Z=0 clamp, which flattened
    // every grass/sand fringe on a hillside into a ditch).
    [TunableDisplay("Flatten gentle transition", Tooltip = "Pull land-land edge cells halfway toward the Z of the biome they blend into.")]
    public bool FlattenGentleTransition { get; set; } = true;

    // GUO tables give each edge shape a height offset (a rock lip, a bank dropping to water).
    // Off by default: heights stay the terrain passes' own.
    [TunableDisplay("Edge z offsets", Tooltip = "Move edge cells toward the other side's height by the transition table's per-shape offset (rock lips on north/west edges). Off keeps the terrain heights.")]
    public bool EdgeZOffsets { get; set; } = false;

    [TunableDisplay("Bridge passes", Tooltip = "Owner cells facing a material their pair has no tile for become the pair's 'via' material (grass between forest and sand, sand between grass and water); repeated with the swamp/rock bridges until nothing changes, at most N rounds.")]
    [TunableRange(1, 12)]
    public int BridgePasses { get; set; } = 6;

    // Felucca has almost no rivers drawn in land tiles, and no sand along the few it has. The
    // grass->water bridge puts a sand cell on every river bank, which at 1024 is more sand than
    // all the deserts. On: a bank cell the bridges made sand, beside a river and away from the
    // sea, becomes dirt instead, blended into the grass as roads are (Grassland>Dirt edges).
    [TunableDisplay("Dirt river banks", Tooltip = "Grass and forest cells bridged to sand beside a river (not the sea) become dirt, edged into the grass like a road. Off keeps sand banks.")]
    public bool RiverBankDirt { get; set; } = false;

    [TunableDisplay("Direct shores", Tooltip = "Shores as in Britannia: grass, forest and jungle run straight to the water. Fresh water (rivers, lakes) gets a one-tile dirt bank and no sand; sand comes only as beach features on the sea coast (a sheltered, low, concave stretch picked by a noise field, tapering to nothing at headlands, never under rock). Off bridges every grass/forest/jungle cell at water to sand, a continuous sand strip on every shore (Greywake pinned recipe sets this off).")]
    public bool DirectShores { get; set; }

    [TunableDisplay("Beach share of sea coast", Tooltip = "Share of sea-facing land cells that start a beach feature (0..1). Stock Felucca has sand on about a third of the land cells that touch the sea.")]
    [TunableRange(0, 1)]
    public double BeachShare { get; set; } = 0.3;

    [TunableDisplay("Beach max width (tiles)", Tooltip = "A beach feature is at most this many tiles wide inland where its noise peaks, and tapers to one tile and then to none at its ends.")]
    [TunableRange(1, 12)]
    public int BeachMaxWidth { get; set; } = 1;

    [TunableDisplay("Beach feature frequency", Tooltip = "Noise frequency that places beach features along the coast (lower = longer beaches, farther apart).")]
    [TunableRange(0.002, 0.2)]
    public double BeachFrequency { get; set; } = 0.02;

    [TunableDisplay("Sliver passes", Tooltip = "Boundary cells no transition tile can render (1-wide strips, checkerboards) adopt the neighbouring biome; repeated up to N times.")]
    [TunableRange(0, 6)]
    public int SliverPasses { get; set; } = 3;
}

// One generic transition engine driven by the land transition table (GUO's own, transitions.guo.json;
// optionally a Dragon import).
//
//  1. Every land cell is classified by BIOME into a class (Grass, Forest, Jungle, Sand,
//     Snow, Mountain, Swamp, Water). LandIds are never used to decide what a cell is, so
//     jungle (0xAC-0xAF) is no longer mistaken for grass and shredded.
//  2. Each unordered class pair has ONE owner side (the brush that holds the
//     transition). Only owner cells are repainted; the other side keeps its interior
//     tile. Pairs not on the allow-list stay hard edges (counted and reported).
//  3. Masks come from the class grid (a snapshot), never from tiles painted in the same
//     pass, so the result is order independent.
//  4. The tile is the brush's minimal superset entry for the 8-neighbour mask, chosen
//     among equals by a per-cell hash (deterministic).
//  5. Owner cells whose mask has no tile (slivers) adopt the other class and the masks
//     are rebuilt, a few times, before painting.
public sealed class LandTransitionPass : IGenerationPass
{
    public string Name => "Land Transitions";
    public string Category => "Biome";

    public IrFields Reads => IrFields.LandId | IrFields.Height | IrFields.Biome;
    public IrFields Writes => IrFields.LandId | IrFields.Height;

    public object CreateDefaultParams() => new LandTransitionParams();

    internal enum Cls : byte { None = 0, Grass, Forest, Jungle, Sand, Snow, Mountain, Swamp, Water }

    private static readonly string?[] BrushName =
    {
        null, "Grassland", "Forest", "Jungle", "Beach", "Snow", "Mountain", "Swamp", "Water",
    };

    // (owner, other): the owner side paints. The allow-list of pairs that get transitions.
    private static readonly (Cls Owner, Cls Other)[] Pairs =
    {
        (Cls.Grass, Cls.Sand), (Cls.Grass, Cls.Mountain), (Cls.Grass, Cls.Forest), (Cls.Grass, Cls.Jungle),
        (Cls.Grass, Cls.Snow), (Cls.Grass, Cls.Swamp), (Cls.Grass, Cls.Water),
        (Cls.Forest, Cls.Sand), (Cls.Forest, Cls.Mountain), (Cls.Forest, Cls.Jungle), (Cls.Forest, Cls.Swamp), (Cls.Forest, Cls.Water),
        (Cls.Sand, Cls.Water), (Cls.Sand, Cls.Jungle), (Cls.Sand, Cls.Mountain),
        (Cls.Snow, Cls.Mountain), (Cls.Snow, Cls.Water),
        (Cls.Jungle, Cls.Water),
    };

    // When a cell faces several other classes, the one with most neighbours wins; ties go
    // to the earlier entry here.
    private static readonly Cls[] Priority = { Cls.Water, Cls.Sand, Cls.Mountain, Cls.Snow, Cls.Swamp, Cls.Jungle, Cls.Forest, Cls.Grass };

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
        _ => Cls.None,
    };

    private static BiomeId RepresentativeBiome(Cls c) => c switch
    {
        Cls.Grass => BiomeId.Grassland,
        Cls.Forest => BiomeId.Forest,
        Cls.Jungle => BiomeId.Jungle,
        Cls.Sand => BiomeId.Beach,
        Cls.Snow => BiomeId.Snow,
        Cls.Mountain => BiomeId.Mountain,
        Cls.Swamp => BiomeId.Swamp,
        Cls.Water => BiomeId.ShallowWater,
        _ => BiomeId.Unassigned,
    };

    // A land cell must never be painted with a pure water tile: the DragonMod tables map
    // near-full water masks to 0xAA (CentrED turns such a cell into water).
    private static bool Renders(ushort[]? cands, Cls other) =>
        cands is { Length: > 0 } && (other != Cls.Water || cands.Any(id => !TileFlags.IsWaterLandId(id)));

    // 8-direction offsets: N, NE, E, SE, S, SW, W, NW = bits 0..7 (brush Direction order).
    private static readonly (int dx, int dy, byte bit)[] DirOffsets =
    {
        (0, -1, 1 << 0), (1, -1, 1 << 1), (1, 0, 1 << 2), (1, 1, 1 << 3),
        (0,  1, 1 << 4), (-1, 1, 1 << 5), (-1, 0, 1 << 6), (-1, -1, 1 << 7),
    };

    public void Run(GenContext ctx, object parameters)
        => Core(ctx.IR, (LandTransitionParams)parameters, null, ctx.Report);

    /// <summary>
    /// Re-blends the land transitions on <paramref name="mask"/> (TileCount long, true where a
    /// stamp repainted land after this pass ran) and a one-tile ring around it. Masked tiles
    /// whose id is an interior tile of a biome take that biome; dirt and cobble become Road
    /// (their neighbours get the brush road edges); any other stamp tile is kept as drawn.
    /// Nothing outside the ring changes. Returns the number of tiles repainted.
    /// Called by MapGen.Stamps.StampSeams after every stamp pass.
    /// </summary>
    public static int RunOnMask(GenIR ir, bool[] mask, LandTransitionParams? parameters = null)
    {
        if (ir.LandId is null || ir.Biome is null || mask.Length != ir.TileCount) return 0;
        var report = new PassReport { PassName = "Land Transitions (stamp seams)" };
        Core(ir, parameters ?? new LandTransitionParams(), mask, report);
        return report.TilesTouched;
    }

    private static void Core(GenIR ir, LandTransitionParams p, bool[]? dirty, PassReport report)
    {
        if (ir.LandId is null || ir.Biome is null) return;
        var l = ir.LandId;
        var b = ir.Biome;
        var z = ir.Height_Z;
        var scope = ir.Scope;
        int sw = scope.Width, sh = scope.Height;
        int n = sw * sh;
        var brushes = ir.Brushes;

        // Owner lookup per ordered pair; lut per pair (null = no tiles for that pair).
        var owner = new bool[9, 9];
        var lut = new ushort[]?[]?[9, 9];
        var baseLut = new ushort[]?[]?[9, 9];
        int pairsLoaded = 0;
        MeasuredTransitionTable? measured = null;
        if (!string.IsNullOrWhiteSpace(p.ReferenceAtlasPath))
        {
            string atlasPath = RepoRootResolver.Resolve(p.ReferenceAtlasPath);
            if (File.Exists(atlasPath))
            {
                measured = MeasuredTransitionTable.Load(atlasPath, p.ReferenceMinimumSupport);
                report.Notes.Add($"measured transition masks={measured.MaskCount}");
            }
            else report.Warnings.Add($"Measured transition atlas missing: {p.ReferenceAtlasPath}; using Dragon rules");
        }
        foreach (var (o, t) in Pairs)
        {
            owner[(int)o, (int)t] = true;
            var table = brushes.IsLoaded ? brushes.Lookup(BrushName[(int)o]!, BrushName[(int)t]!) : null;
            if (p.GrassMudBanks && o == Cls.Grass && t == Cls.Water && brushes.IsLoaded)
                table = brushes.Lookup("Grassland", "WaterDeep") ?? table;
            if (o == Cls.Grass && t == Cls.Swamp && table is null) table = SwampFallback;
            baseLut[(int)o, (int)t] = table;
            if (measured is not null) table = measured.Overlay(BrushName[(int)o]!, BrushName[(int)t]!, table);
            lut[(int)o, (int)t] = table;
            if (table is not null) pairsLoaded++;
        }
        if (pairsLoaded == 0)
        {
            report.Warnings.Add("Land Transitions: no transition table loaded (tools/mapgen/MapGen/presets/transitions.guo.json) — boundaries stay hard edges.");
            return;
        }
        // Table-driven bridges and plain pairs (GUO tables; a Dragon table has neither).
        var via = new Cls[9, 9];
        var plain = new bool[9, 9];
        foreach (var (o, t) in Pairs)
        {
            string key = BrushName[(int)o] + ">" + BrushName[(int)t];
            if (lut[(int)o, (int)t] is null && brushes.Via.TryGetValue(key, out var vName))
                via[(int)o, (int)t] = (Cls)Math.Max(0, Array.FindIndex(BrushName, nm => string.Equals(nm, vName, StringComparison.OrdinalIgnoreCase)));
            plain[(int)o, (int)t] = brushes.Plain.Contains(key);
            if (p.DirectShores && t == Cls.Water && o is Cls.Grass or Cls.Forest or Cls.Jungle) plain[(int)o, (int)t] = true;
        }

        int G(int li) => ir.Index(scope.X1 + li % sw, scope.Y1 + li / sw);

        bool FlatQuad(int li)
        {
            if (z is null) return false;
            int x = scope.X1 + li % sw, y = scope.Y1 + li / sw;
            if (x + 1 >= ir.Width || y + 1 >= ir.Height) return false;
            int height = z[ir.Index(x, y)];
            return height == z[ir.Index(x + 1, y)] && height == z[ir.Index(x, y + 1)] && height == z[ir.Index(x + 1, y + 1)];
        }

        // Stamp seams: the region is the dirty mask plus a one-tile ring. Dirty tiles are
        // re-classified from their land id; tiles the tables do not know stay as drawn.
        bool[]? region = null;
        var fixedCell = new bool[n];
        var dirtRoad = new HashSet<int>();
        var cobbleRoad = new HashSet<int>();
        if (dirty is not null)
        {
            region = new bool[ir.TileCount];
            var byId = new Dictionary<ushort, BiomeId>();
            foreach (var (bio, set) in ir.Tables.Land)
                if (ClassOf(bio) != Cls.None)
                    foreach (var id in set) byId.TryAdd(id, bio);
            for (int i = 0; i < n; i++)
            {
                int g = G(i);
                if (!dirty[g]) continue;
                int lx = i % sw, ly = i / sw;
                foreach (var (dx, dy, _) in DirOffsets)
                {
                    int nx = lx + dx, ny = ly + dy;
                    if ((uint)nx < (uint)sw && (uint)ny < (uint)sh) region[G(ny * sw + nx)] = true;
                }
                region[g] = true;
                ushort id = l[g];
                if (Array.IndexOf(Network.RoadPaint.DirtTiles, id) >= 0) { b[g] = (byte)BiomeId.Road; dirtRoad.Add(g); }
                else if (Array.IndexOf(Network.RoadPaint.CobbleTiles, id) >= 0) { b[g] = (byte)BiomeId.Road; cobbleRoad.Add(g); }
                else if (byId.TryGetValue(id, out var bio)) { if (ClassOf(bio) != ClassOf((BiomeId)b[g])) b[g] = (byte)bio; }
                else if (!TileFlags.IsWaterLandId(id)) fixedCell[i] = true;
            }
        }
        bool InRegion(int li) => region is null || region[G(li)];

        // Class snapshot (scope-local).
        var cls = new Cls[n];
        for (int i = 0; i < n; i++) cls[i] = fixedCell[i] ? Cls.None : ClassOf((BiomeId)b[G(i)]);

        // Map Validator forces the outer ring (EdgeBandWidth, 8) to plain water after this pass, so land
        // beside it never meets the dug bed; its shore keeps the sand cell.
        bool NearMapEdge(int li)
        {
            int gx = scope.X1 + li % sw, gy = scope.Y1 + li / sw;
            return Math.Min(Math.Min(gx, gy), Math.Min(ir.Width - 1 - gx, ir.Height - 1 - gy)) <= 9;
        }

        // --- direct shores: beach features on the sea coast, dirt banks on fresh water ---
        int beachCells = 0;
        var freshWater = new bool[n];   // water cell of a river or a lake
        bool direct = p.DirectShores && dirty is null && brushes.Via.Count > 0;
        var thinBeaches = new Dictionary<int, byte>();
        if (direct) beachCells = PlaceBeaches(ir, p, cls, freshWater, thinBeaches, sw, sh, G);

        // --- bridging -----------------------------------------------------------------
        // Fixed bridges: swamp only has brushes against grass and forest, so a swamp cell
        // touching sand, water, rock, snow or jungle becomes grass, whose ring blends into both
        // sides (Felucca's swamps sit in grass too). Rock has no brush against water: a
        // mountain cell on a river or the coast becomes sand (sand blends into rock and water).
        // Table bridges (GUO tables): an owner cell facing a class its pair has no tile for
        // becomes the pair's via class (forest -> grass at sand, grass -> sand at water).
        // Each can create work for the other (grass turned sand beside a swamp), so with a
        // table that has bridges both repeat until nothing changes, up to BridgePasses rounds.
        // A table without bridges (Dragon) runs the fixed bridges once.
        int bridged = 0, viaBridged = 0, dirtBanks = 0;
        var cls0 = p.RiverBankDirt ? (Cls[])cls.Clone() : null;
        int rounds = brushes.Via.Count > 0 ? Math.Max(1, p.BridgePasses) : 1;
        for (int round = 0; round < rounds; round++)
        {
            int fixedChanged = Bridge((self, c, nb) =>
                self is Cls.Swamp && !(owner[(int)self, (int)c] || owner[(int)c, (int)self]) ? Cls.Grass
                : self is Cls.Mountain && c == Cls.Water && !(direct && freshWater[nb]) ? Cls.Sand
                : Cls.None);
            int viaChanged = brushes.Via.Count > 0
                ? Bridge((self, c, nb) => self is Cls.Water || !owner[(int)self, (int)c]
                    // Direct shores: only sea water drawn as a plain water tile (not the dug bed a
                    // Felucca shore has, and not a river or lake) still gets the sand cell between.
                    || (direct && c == Cls.Water && !NearMapEdge(nb) && (freshWater[nb] || !TileFlags.IsWaterLandId(l[G(nb)])))
                    ? Cls.None : via[(int)self, (int)c])
                : 0;
            bridged += fixedChanged;
            viaBridged += viaChanged;
            if (fixedChanged + viaChanged == 0) break;
        }

        // Scope edge: water just outside the scope is not in the class grid, so the bridges never saw it.
        // A land cell on the scope edge that touches such a water tile keeps the sand cell between.
        if (direct)
            for (int i = 0; i < n; i++)
            {
                if (cls[i] is not (Cls.Grass or Cls.Forest or Cls.Jungle)) continue;
                int lx = i % sw, ly = i / sw;
                if (lx != 0 && ly != 0 && lx != sw - 1 && ly != sh - 1) continue;
                bool wet = false;
                for (int dy = -1; dy <= 1 && !wet; dy++)
                for (int dx = -1; dx <= 1 && !wet; dx++)
                {
                    int ox = scope.X1 + lx + dx, oy = scope.Y1 + ly + dy;
                    if ((uint)(lx + dx) < (uint)sw && (uint)(ly + dy) < (uint)sh) continue;
                    if ((uint)ox >= ir.Width || (uint)oy >= ir.Height) continue;
                    wet = TileFlags.IsWaterLandId(l[ir.Index(ox, oy)]);
                }
                if (!wet) continue;
                int g = G(i);
                cls[i] = Cls.Sand;
                b[g] = (byte)BiomeId.Beach;
                if (ir.Tables.Land.TryGetValue(BiomeId.Beach, out var beachSet) && beachSet.Length > 0)
                    l[g] = LatticePick.Pick(beachSet, scope.X1 + lx, scope.Y1 + ly, ir.Seed);
            }

        // Fresh-water banks: grass, forest and jungle cells beside a river or lake that is not also
        // beside the sea become one tile of dirt, edged into the grass as roads are.
        if (direct && p.RiverBankDirt)
        {
            for (int i = 0; i < n; i++)
            {
                if (cls[i] is not (Cls.Grass or Cls.Forest or Cls.Jungle) || !InRegion(i)) continue;
                int lx = i % sw, ly = i / sw;
                bool fresh = false, sea = false, swamp = false;
                foreach (var (dx, dy, _) in DirOffsets)
                {
                    int nx = lx + dx, ny = ly + dy;
                    if ((uint)nx >= (uint)sw || (uint)ny >= (uint)sh) continue;
                    int j = ny * sw + nx;
                    swamp |= cls[j] == Cls.Swamp;
                    if (cls[j] != Cls.Water) continue;
                    if (freshWater[j]) fresh = true; else sea = true;
                }
                if (!fresh || sea) continue;
                int g = G(i);
                // Swamp has no edge against dirt: a bank cell beside swamp joins the swamp instead.
                if (swamp)
                {
                    cls[i] = Cls.Swamp;
                    b[g] = (byte)BiomeId.Swamp;
                    if (ir.Tables.Land.TryGetValue(BiomeId.Swamp, out var swampSet) && swampSet.Length > 0)
                        l[g] = LatticePick.Pick(swampSet, scope.X1 + lx, scope.Y1 + ly, ir.Seed);
                    continue;
                }
                cls[i] = Cls.None;
                b[g] = (byte)BiomeId.Road;
                l[g] = LatticePick.Pick(Network.RoadPaint.DirtTiles, scope.X1 + lx, scope.Y1 + ly, ir.Seed);
                dirtRoad.Add(g);
                dirtBanks++;
            }
        }

        // River banks: a grass, forest or jungle cell the bridges turned to sand, beside a river
        // and not beside the sea, becomes dirt. It leaves the class grid (like a road), so the
        // owner sides do not edge toward it; the road painter edges the grass into it below.
        if (cls0 is not null)
            for (int i = 0; i < n; i++)
            {
                if (cls[i] != Cls.Sand || cls0[i] is not (Cls.Grass or Cls.Forest or Cls.Jungle) || !InRegion(i)) continue;
                int lx = i % sw, ly = i / sw;
                bool river = false, sea = false;
                foreach (var (dx, dy, _) in DirOffsets)
                {
                    int nx = lx + dx, ny = ly + dy;
                    if ((uint)nx >= (uint)sw || (uint)ny >= (uint)sh) continue;
                    var nb = (BiomeId)b[G(ny * sw + nx)];
                    river |= nb == BiomeId.River;
                    sea |= nb is BiomeId.DeepWater or BiomeId.ShallowWater;
                }
                if (!river || sea) continue;
                int g = G(i);
                cls[i] = Cls.None;
                b[g] = (byte)BiomeId.Road;
                l[g] = LatticePick.Pick(Network.RoadPaint.DirtTiles, scope.X1 + lx, scope.Y1 + ly, ir.Seed);
                dirtRoad.Add(g);
                dirtBanks++;
            }

        // One bridging sweep over a class snapshot: the first neighbour for which rule(self,
        // neighbour) names a class turns the cell into it. Returns how many cells changed.
        int Bridge(Func<Cls, Cls, int, Cls> rule)
        {
            var next = (Cls[])cls.Clone();
            int changed = 0;
            for (int i = 0; i < n; i++)
            {
                var self = cls[i];
                if (self is Cls.None || !InRegion(i)) continue;
                int lx = i % sw, ly = i / sw;
                foreach (var (dx, dy, _) in DirOffsets)
                {
                    int nx = lx + dx, ny = ly + dy;
                    if ((uint)nx >= (uint)sw || (uint)ny >= (uint)sh) continue;
                    var c = cls[ny * sw + nx];
                    if (c == Cls.None || c == self) continue;
                    var to = rule(self, c, ny * sw + nx);
                    if (to == Cls.None) continue;
                    next[i] = to;
                    break;
                }
                if (next[i] == self) continue;
                int g = G(i);
                var bio = RepresentativeBiome(next[i]);
                b[g] = (byte)bio;
                if (ir.Tables.Land.TryGetValue(bio, out var set) && set.Length > 0)
                    l[g] = LatticePick.Pick(set, scope.X1 + lx, scope.Y1 + ly, ir.Seed);
                changed++;
            }
            cls = next;
            return changed;
        }

        // --- sliver absorption -------------------------------------------------------
        int absorbed = 0;
        var other = new Cls[n];
        var mask = new byte[n];
        for (int pass = 0; pass <= p.SliverPasses; pass++)
        {
            ComputeMasks(cls, sw, sh, owner, other, mask, p.DirectShores);
            if (pass == p.SliverPasses) break;
            var next = (Cls[])cls.Clone();
            int changed = 0;
            for (int i = 0; i < n; i++)
            {
                var o = other[i];
                if (o == Cls.None || !InRegion(i)) continue;
                var table = (measured is null || FlatQuad(i) ? lut : baseLut)[(int)cls[i], (int)o];
                if (table is null || Renders(table[mask[i]], o)) continue;
                // No tile renders this neighbourhood (or only a pure water tile does, as for a
                // sand speck with 7+ water neighbours): the cell joins the other class.
                next[i] = o;
                changed++;
            }
            if (changed == 0) break;
            for (int i = 0; i < n; i++)
            {
                if (next[i] == cls[i]) continue;
                int g = G(i);
                var nb = RepresentativeBiome(next[i]);
                // Keep the neighbour's exact biome when one is adjacent (Desert stays Desert).
                int lx = i % sw, ly = i / sw;
                foreach (var (dx, dy, _) in DirOffsets)
                {
                    int nx = lx + dx, ny = ly + dy;
                    if ((uint)nx >= (uint)sw || (uint)ny >= (uint)sh) continue;
                    int j = ny * sw + nx;
                    if (cls[j] == next[i]) { nb = (BiomeId)b[G(j)]; break; }
                }
                b[g] = (byte)nb;
                if (ir.Tables.Land.TryGetValue(nb, out var set) && set.Length > 0)
                    l[g] = LatticePick.Pick(set, scope.X1 + lx, scope.Y1 + ly, ir.Seed);
                if (next[i] == Cls.Water && z is not null) z[g] = (sbyte)ir.OceanZ;
                else if (cls[i] == Cls.Water && z is not null) z[g] = (sbyte)Math.Max(z[g], ir.OceanZ + 1);
            }
            cls = next;
            absorbed += changed;
        }

        // Seam ring: a tile that faced a class the stamp has since covered keeps a stale
        // edge tile; reset it to its interior before painting (road edges are redone below).
        int reset = 0;
        if (region is not null)
        {
            for (int i = 0; i < n; i++)
            {
                int g = G(i);
                if (!region[g] || dirty![g] || other[i] != Cls.None || cls[i] is Cls.None or Cls.Water) continue;
                var bio = (BiomeId)b[g];
                if (!ir.Tables.Land.TryGetValue(bio, out var set) || set.Length == 0 || Array.IndexOf(set, l[g]) >= 0) continue;
                bool nearRoad = false;
                int lx = i % sw, ly = i / sw;
                foreach (var (dx, dy, _) in DirOffsets)
                {
                    int nx = lx + dx, ny = ly + dy;
                    if ((uint)nx < (uint)sw && (uint)ny < (uint)sh && (BiomeId)b[G(ny * sw + nx)] == BiomeId.Road) { nearRoad = true; break; }
                }
                if (nearRoad) continue;
                l[g] = LatticePick.Pick(set, scope.X1 + lx, scope.Y1 + ly, ir.Seed);
                reset++;
            }
        }

        // --- paint ---------------------------------------------------------------------
        int painted = 0, hardEdges = 0, bluffs = 0, flattened = 0, lipped = 0;
        var pairCounts = new Dictionary<(Cls, Cls), int>();
        var bankLut = brushes.IsLoaded ? brushes.Lookup("Grassland", "Water") : null;
        var newZ = z is null ? null : (sbyte[])z.Clone();
        for (int i = 0; i < n; i++)
        {
            var o = other[i];
            if (o == Cls.None || !InRegion(i)) continue;
            int lx = i % sw, ly = i / sw;
            int gx = scope.X1 + lx, gy = scope.Y1 + ly;
            int g = ir.Index(gx, gy);
            // The measured atlas contains flat quads only. Slopes keep the
            // original brush rules instead of extrapolating that evidence.
            var table = (measured is null || FlatQuad(i) ? lut : baseLut)[(int)cls[i], (int)o];
            uint hash = FieldOps.Hash(gx, gy, ir.Seed ^ 0x7A11_5EEDUL);

            // High owner cell facing water: use the grass-topped bank tiles.
            if (o == Cls.Water && cls[i] != Cls.Grass && bankLut is not null && p.CliffDzThreshold > 0 && z is not null)
            {
                int minWaterZ = int.MaxValue;
                foreach (var (dx, dy, bit) in DirOffsets)
                    if ((mask[i] & bit) != 0)
                    {
                        int nx = gx + dx, ny = gy + dy;
                        minWaterZ = Math.Min(minWaterZ, z[ir.Index(nx, ny)]);
                    }
                if (minWaterZ != int.MaxValue && z[g] - minWaterZ >= p.CliffDzThreshold + GenIR.OceanDepth
                    && bankLut[mask[i]] is { Length: > 0 } bankAll
                    && bankAll.Where(id => !TileFlags.IsWaterLandId(id)).ToArray() is { Length: > 0 } bank)
                {
                    l[g] = bank[hash % (uint)bank.Length];
                    painted++; bluffs++;
                    continue;
                }
            }

            var cands = table?[mask[i]];
            if (o == Cls.Water && cands is { Length: > 0 } && cands.Any(TileFlags.IsWaterLandId))
                cands = cands.Where(id => !TileFlags.IsWaterLandId(id)).ToArray();
            if (cands is not { Length: > 0 })
            {
                if (!plain[(int)cls[i], (int)o]) hardEdges++;
                continue;
            }
            l[g] = cands[hash % (uint)cands.Length];
            painted++;
            pairCounts[(cls[i], o)] = pairCounts.GetValueOrDefault((cls[i], o)) + 1;

            // Table height offset: move toward the other side's mean height, at most the shape's offset.
            if (p.EdgeZOffsets && newZ is not null && (dirty is null || !dirty[g])
                && brushes.EdgeZ.TryGetValue(BrushName[(int)cls[i]] + ">" + BrushName[(int)o], out var zByDir)
                && EdgeShapes.ShapeOf(mask[i]) is { } shape && EdgeShapes.TryDirection(shape, out byte sdir)
                && zByDir.TryGetValue(sdir, out sbyte off))
            {
                int sum = 0, cnt = 0;
                foreach (var (dx, dy, bit) in DirOffsets)
                {
                    if ((mask[i] & bit) == 0) continue;
                    sum += z![ir.Index(gx + dx, gy + dy)];
                    cnt++;
                }
                int toward = (int)Math.Round((double)sum / cnt) - z![g];
                int moved = off > 0 ? Math.Clamp(toward, 0, (int)off) : Math.Clamp(toward, (int)off, 0);
                if (moved != 0) { newZ[g] = (sbyte)Math.Clamp(z[g] + moved, sbyte.MinValue, sbyte.MaxValue); lipped++; }
                continue;
            }

            // Relative flatten for land-land edges.
            if (p.FlattenGentleTransition && newZ is not null && o != Cls.Water && (dirty is null || !dirty[g]))
            {
                int sum = 0, cnt = 0;
                foreach (var (dx, dy, bit) in DirOffsets)
                {
                    if ((mask[i] & bit) == 0) continue;
                    sum += z![ir.Index(gx + dx, gy + dy)];
                    cnt++;
                }
                if (cnt > 0)
                {
                    int target = (int)Math.Round((z![g] + (double)sum / cnt) / 2.0);
                    if (o == Cls.Mountain) target = Math.Min(target, z[g]); // never raise toward a peak
                    if (target != z[g]) { newZ[g] = (sbyte)target; flattened++; }
                }
            }
        }
        if (newZ is not null) Array.Copy(newZ, z!, newZ.Length);

        foreach (var (i, towardSea) in thinBeaches)
        {
            if (cls[i] is not (Cls.Grass or Cls.Forest or Cls.Jungle or Cls.Swamp)) continue;
            var edge = lut[(int)cls[i], (int)Cls.Sand]?[towardSea];
            if (edge is not { Length: > 0 }) edge = lut[(int)Cls.Grass, (int)Cls.Sand]?[towardSea];
            if (edge is not { Length: > 0 }) continue;
            int g = G(i);
            l[g] = LatticePick.Pick(edge, scope.X1 + i % sw, scope.Y1 + i / sw, ir.Seed);
            // Mixed tiles retain the bank biome, including its swamp buffer.
            beachCells++;
        }

        int roadEdges = 0;
        if (dirtRoad.Count > 0) roadEdges += Network.RoadPaint.PaintEdges(ir, dirtRoad, "Dirt", skipMountain: false);
        if (cobbleRoad.Count > 0) roadEdges += Network.RoadPaint.PaintEdges(ir, cobbleRoad, "Cobble", skipMountain: false);

        // Remaining hard edges between DIFFERENT classes that have no allow-listed pair.
        int unpaired = 0;
        for (int i = 0; i < n; i++)
        {
            var c = cls[i];
            if (c == Cls.None || c == Cls.Water) continue;
            int lx = i % sw, ly = i / sw;
            if (lx + 1 < sw) unpaired += IsUnpaired(c, cls[i + 1]) ? 1 : 0;
            if (ly + 1 < sh) unpaired += IsUnpaired(c, cls[i + sw]) ? 1 : 0;
        }

        report.TilesTouched = painted + roadEdges + reset;
        report.Notes.Add($"transitions painted={painted} (bluff banks={bluffs}), table={brushes.Source}, via-bridged={viaBridged}, slivers absorbed={absorbed}, bridged (swamp->grass, rock->sand at water)={bridged}, dirt river banks={dirtBanks}, beach cells={beachCells}, z-flattened={flattened}, z-offset={lipped}, pairs: "
            + string.Join(", ", pairCounts.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key.Item1}>{kv.Key.Item2}={kv.Value}")));
        if (p.StrictNoGrassSurvivors && (hardEdges > 0 || unpaired > 0))
            report.Warnings.Add($"Land Transitions: {hardEdges} boundary cells kept an interior tile (no brush tile for their mask); {unpaired} edges between biome classes with no transition pair.");

        bool IsUnpaired(Cls a, Cls c2)
        {
            if (c2 == a || c2 == Cls.None) return false;
            if (c2 == Cls.Water && a == Cls.Mountain) return true;
            return !owner[(int)a, (int)c2] && !owner[(int)c2, (int)a];
        }
    }

    // Beach features on the SEA coast (water bodies that touch the scope border or hold more than
    // 0.5% of it; River-biome water and smaller bodies are fresh). A land cell that touches the sea
    // is a coast cell; a noise field plus shelter (little water in the 11x11 window around it) is
    // thresholded at the BeachShare quantile of coast cells, and each coast cell above it opens a
    // beach as wide as the field's excess over the threshold (up to BeachMaxWidth), over low ground
    // that is not rock or snow. The width tapers to one tile where the field falls to the threshold.
    // Cells become Beach biome / Sand class here, before the bridges, so the grass fringe and
    // the rest of the pass see them as ordinary sand. Fills `fresh` and returns the cells made sand.
    private static int PlaceBeaches(GenIR ir, LandTransitionParams p, Cls[] cls, bool[] fresh, Dictionary<int, byte> thinBeaches, int sw, int sh, Func<int, int> G)
    {
        int n = sw * sh;
        var b = ir.Biome!; var l = ir.LandId!; var z = ir.Height_Z;
        // Water bodies (4-connected): sea or fresh.
        var lab = new int[n];
        var sizes = new List<int> { 0 };
        var onEdge = new List<bool> { false };
        var st = new Stack<int>();
        for (int i = 0; i < n; i++)
        {
            if (cls[i] != Cls.Water || lab[i] != 0) continue;
            int id = sizes.Count, cnt = 0; bool edge = false;
            lab[i] = id; st.Push(i);
            while (st.Count > 0)
            {
                int c = st.Pop(); cnt++;
                int cx = c % sw, cy = c / sw;
                if (cx == 0 || cy == 0 || cx == sw - 1 || cy == sh - 1) edge = true;
                if (cx > 0 && cls[c - 1] == Cls.Water && lab[c - 1] == 0) { lab[c - 1] = id; st.Push(c - 1); }
                if (cx < sw - 1 && cls[c + 1] == Cls.Water && lab[c + 1] == 0) { lab[c + 1] = id; st.Push(c + 1); }
                if (cy > 0 && cls[c - sw] == Cls.Water && lab[c - sw] == 0) { lab[c - sw] = id; st.Push(c - sw); }
                if (cy < sh - 1 && cls[c + sw] == Cls.Water && lab[c + sw] == 0) { lab[c + sw] = id; st.Push(c + sw); }
            }
            sizes.Add(cnt); onEdge.Add(edge);
        }
        var sea = new bool[n];
        double seaCells = 0.005 * n;
        for (int i = 0; i < n; i++)
        {
            if (cls[i] != Cls.Water) continue;
            bool isSea = (onEdge[lab[i]] || sizes[lab[i]] > seaCells) && (BiomeId)b[G(i)] != BiomeId.River;
            sea[i] = isSea;
            fresh[i] = !isSea;
        }

        // Summed-area table of sea cells for the shelter term.
        var sat = new int[(sw + 1) * (sh + 1)];
        for (int y = 0; y < sh; y++)
        {
            int row = 0;
            for (int x = 0; x < sw; x++)
            {
                row += sea[y * sw + x] ? 1 : 0;
                sat[(y + 1) * (sw + 1) + x + 1] = sat[y * (sw + 1) + x + 1] + row;
            }
        }
        double WaterFraction(int cx, int cy)
        {
            int x0 = Math.Max(0, cx - 5), x1 = Math.Min(sw, cx + 6), y0 = Math.Max(0, cy - 5), y1 = Math.Min(sh, cy + 6);
            int cnt = sat[y1 * (sw + 1) + x1] - sat[y0 * (sw + 1) + x1] - sat[y1 * (sw + 1) + x0] + sat[y0 * (sw + 1) + x0];
            return (double)cnt / ((x1 - x0) * (y1 - y0));
        }

        bool Land(int i) => cls[i] is Cls.Grass or Cls.Forest or Cls.Jungle or Cls.Swamp;
        var oct = FieldOps.Octaves(ir.Seed, 0xBEAC4_0001UL, 2);
        var coast = new List<int>();
        var field = new Dictionary<int, double>();
        for (int i = 0; i < n; i++)
        {
            if (!Land(i)) continue;
            int cx = i % sw, cy = i / sw;
            bool touches = false;
            for (int dy = -1; dy <= 1 && !touches; dy++)
            for (int dx = -1; dx <= 1 && !touches; dx++)
            {
                int x = cx + dx, y = cy + dy;
                if ((uint)x < (uint)sw && (uint)y < (uint)sh && sea[y * sw + x]) touches = true;
            }
            if (!touches) continue;
            var bio = (BiomeId)b[G(i)];
            if (bio is BiomeId.Mountain or BiomeId.HighMountain or BiomeId.Snow) continue;
            if (z is not null && z[G(i)] - ir.OceanZ > 8) continue;   // a bluff, not a beach
            double f = FieldOps.Fbm(oct, ir.Scope.X1 + cx, ir.Scope.Y1 + cy, p.BeachFrequency) + 1.2 * (0.5 - WaterFraction(cx, cy));
            coast.Add(i); field[i] = f;
        }
        if (coast.Count == 0 || p.BeachShare <= 0) return 0;
        var sorted = coast.Select(i => field[i]).OrderBy(v => v).ToArray();
        double thr = sorted[Math.Clamp((int)((1.0 - p.BeachShare) * sorted.Length), 0, sorted.Length - 1)];
        double top = sorted[^1];
        int maxW = Math.Max(1, p.BeachMaxWidth);

        var width = new int[n];
        var dist = new int[n];
        var q = new Queue<int>();
        foreach (int i in coast)
        {
            double f = field[i];
            if (f < thr) continue;
            width[i] = 1 + (int)Math.Round((f - thr) / Math.Max(1e-6, top - thr) * (maxW - 1));
            // A width-one beach is the mixed edge tile itself. Making it a full sand
            // biome would cause the grass-to-sand brush to paint a second tile inland.
            if (width[i] == 1)
            {
                byte towardSea = 0;
                foreach (var (dx, dy, bit) in DirOffsets)
                {
                    int nx = i % sw + dx, ny = i / sw + dy;
                    if ((uint)nx < (uint)sw && (uint)ny < (uint)sh && sea[ny * sw + nx]) towardSea |= bit;
                }
                thinBeaches[i] = towardSea;
                continue;
            }
            dist[i] = 1; q.Enqueue(i);
        }
        int made = 0;
        var done = new bool[n];
        while (q.Count > 0)
        {
            int c = q.Dequeue();
            if (!done[c])
            {
                done[c] = true;
                int g = G(c);
                b[g] = (byte)BiomeId.Beach;
                if (ir.Tables.Land.TryGetValue(BiomeId.Beach, out var set) && set.Length > 0)
                    l[g] = LatticePick.Pick(set, ir.Scope.X1 + c % sw, ir.Scope.Y1 + c / sw, ir.Seed);
                cls[c] = Cls.Sand;
                made++;
            }
            if (dist[c] >= width[c]) continue;
            int cx = c % sw, cy = c / sw;
            for (int k = 0; k < 4; k++)
            {
                int nx = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = cy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                if ((uint)nx >= (uint)sw || (uint)ny >= (uint)sh) continue;
                int j = ny * sw + nx;
                if (dist[j] != 0 || !Land(j)) continue;
                var bio = (BiomeId)b[G(j)];
                if (bio is BiomeId.Mountain or BiomeId.HighMountain or BiomeId.Snow) continue;
                if (z is not null && z[G(j)] - z[G(c)] > 2) continue;   // keep beaches on low ground
                dist[j] = dist[c] + 1; width[j] = width[c];
                q.Enqueue(j);
            }
        }
        return made;
    }

    // For each cell: the other class it should blend into (None when it is not an owner of
    // any neighbouring class) and the 8-bit mask of neighbours in that class.
    private static void ComputeMasks(Cls[] cls, int sw, int sh, bool[,] owner, Cls[] other, byte[] mask, bool plainWater = false)
    {
        Span<int> count = stackalloc int[9];
        Span<byte> m = stackalloc byte[9];
        for (int i = 0; i < cls.Length; i++)
        {
            other[i] = Cls.None;
            mask[i] = 0;
            var self = cls[i];
            if (self == Cls.None || self == Cls.Water) continue;
            count.Clear(); m.Clear();
            int lx = i % sw, ly = i / sw;
            foreach (var (dx, dy, bit) in DirOffsets)
            {
                int nx = lx + dx, ny = ly + dy;
                // Off-scope neighbours count as the same class (no edge at the scope border).
                if ((uint)nx >= (uint)sw || (uint)ny >= (uint)sh) continue;
                var c = cls[ny * sw + nx];
                if (c == self || c == Cls.None) continue;
                if (!owner[(int)self, (int)c]) continue;
                count[(int)c]++;
                m[(int)c] |= bit;
            }
            Cls best = Cls.None;
            int bestN = 0;
            foreach (var c in Priority)
                if (count[(int)c] > bestN) { bestN = count[(int)c]; best = c; }
            if (best == Cls.None) continue;
            // Direct shores: water has no edge tile against grass, forest or jungle, so where such a cell
            // touches both sand and water it is edged toward the sand (and the mask takes the water in).
            if (plainWater && best == Cls.Water && count[(int)Cls.Sand] > 0 && owner[(int)self, (int)Cls.Sand]) best = Cls.Sand;
            other[i] = best;
            byte mk = m[(int)best];
            // Sand and water read as one shore for grass/forest owners: the tile faces both.
            if (best == Cls.Sand && owner[(int)self, (int)Cls.Water]) mk |= m[(int)Cls.Water];
            mask[i] = mk;
        }
    }

    // Grass->Swamp tiles (moss family 0x3DD5-0x3DE6) for tables that lack the pair. Built
    // from the same edge/corner semantics as the brush: mask bits = swamp neighbours.
    private static readonly ushort[]?[] SwampFallback = BuildSwampFallback();

    private static ushort[]?[] BuildSwampFallback()
    {
        // (Direction mask, tile) in brush convention, N=1 NE=2 E=4 SE=8 S=16 SW=32 W=64 NW=128.
        var entries = new (int Dir, ushort Tile)[]
        {
            (0x83, 0x3DE1), (0x0E, 0x3DDE), (0x38, 0x3DDF), (0xE0, 0x3DDB),   // edges N, E, S, W
            (0x80, 0x3DD8), (0x02, 0x3DD7), (0x20, 0x3DD5), (0x08, 0x3DD6),   // outer corners
            (0x7F, 0x3DE5), (0xFD, 0x3DE4), (0xDF, 0x3DE3), (0xF7, 0x3DE6),   // inner corners (all but one diagonal)
        };
        var lut = new ushort[]?[256];
        for (int mask = 1; mask < 256; mask++)
        {
            int best = int.MaxValue;
            var ids = new List<ushort>();
            foreach (var (dir, tile) in entries)
            {
                if ((dir & mask) != mask) continue;
                int pc = System.Numerics.BitOperations.PopCount((uint)dir);
                if (pc < best) { best = pc; ids.Clear(); }
                if (pc == best) ids.Add(tile);
            }
            lut[mask] = ids.Count > 0 ? ids.ToArray() : null;
        }
        return lut;
    }
}
