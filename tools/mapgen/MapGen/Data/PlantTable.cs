using System.Text.Json.Nodes;
using GUO.MapGen.IR;

namespace GUO.MapGen.Data;

/// <summary>
/// What grows and lies on the ground: per ground type a chance and weighted groups for ground cover, and the
/// trees (a trunk with its separate leaves, or a one-piece tree) with how thickly they stand.
/// </summary>
public sealed class PlantTable
{
    /// <summary>Each group's weight is split over its variants at this scale, so small groups keep their share.</summary>
    private const int VariantScale = 120;

    public readonly record struct Piece(ushort Id, sbyte X, sbyte Y, sbyte Z, ushort Hue);
    public sealed record Group(string Name, int Weight, Piece[] Pieces);
    public sealed record Tree(string Name, ushort Trunk, ushort Leaves);
    public sealed record Wood(double Density, Tree[] Trees);

    public sealed class Cover
    {
        public double ChancePercent;
        public List<Group> Groups = new();
        public int TotalWeight;

        public Group? Pick(Random rng)
        {
            if (TotalWeight <= 0) return null;
            int roll = rng.Next(TotalWeight);
            foreach (var g in Groups) if ((roll -= g.Weight) < 0) return g;
            return Groups[^1];
        }
    }

    public Dictionary<BiomeId, Cover> GroundCover { get; } = new();
    public Dictionary<BiomeId, Wood> Woods { get; } = new();
    public Dictionary<string, Tree> Trees { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static PlantTable Parse(JsonObject doc, string where = "plants")
    {
        var t = new PlantTable();
        foreach (var (name, tn) in Object(doc, "trees", where))
        {
            string at = $"{where}.trees.{name}";
            if (tn is not JsonObject o) throw new InvalidDataException($"{at}: not an object");
            ushort leaves = o["leaves"] is null ? (ushort)0 : TileCatalogue.Id(o["leaves"], at), trunk = TileCatalogue.Id(o["trunk"], at);
            if (trunk == leaves) throw new InvalidDataException($"{at}: trunk and leaves are the same tile");
            t.Trees[name] = new Tree(name, trunk, leaves);
        }
        foreach (var (name, wn) in Object(doc, "woods", where))
        {
            string at = $"{where}.woods.{name}";
            var trees = (wn!["trees"] as JsonArray ?? throw new InvalidDataException($"{at}: no trees"))
                .Select(x => t.Trees.TryGetValue((string)x!, out var tree) ? tree : throw new InvalidDataException($"{at}: unknown tree '{x}'")).ToArray();
            double density = (double?)wn["density"] ?? 0;
            if (density is < 0 or > 4 || trees.Length == 0) throw new InvalidDataException($"{at}: needs trees and a density from 0 to 4");
            t.Woods[TileCatalogue.Biome(name, at)] = new Wood(density, trees);
        }
        foreach (var (name, cn) in Object(doc, "ground_cover", where))
        {
            string at = $"{where}.ground_cover.{name}";
            var c = new Cover { ChancePercent = (double?)cn?["chance"] ?? 0 };
            if (c.ChancePercent is < 0 or > 100) throw new InvalidDataException($"{at}: chance {c.ChancePercent} is out of range");
            foreach (var gn in cn?["groups"] as JsonArray ?? throw new InvalidDataException($"{at}: no groups"))
            {
                string gname = (string?)gn?["name"] ?? "", gat = $"{at}.{gname}";
                int weight = (int?)gn?["weight"] ?? 0;
                if (weight is < 1 or > 10000) throw new InvalidDataException($"{gat}: weight {weight} is out of range");
                var sets = new List<Piece[]>();
                foreach (var e in gn!["any"] as JsonArray ?? new JsonArray()) sets.Add(new[] { new Piece(TileCatalogue.Id(e, gat), 0, 0, 0, 0) });
                foreach (var s in gn["sets"] as JsonArray ?? new JsonArray()) sets.Add(Set(s, gat));
                if (sets.Count == 0) throw new InvalidDataException($"{gat}: no 'any' tiles or 'sets'");
                int each = Math.Max(1, (int)Math.Round((double)weight * VariantScale / sets.Count));
                foreach (var set in sets) { c.Groups.Add(new Group(gname, each, set)); c.TotalWeight += each; }
            }
            t.GroundCover[TileCatalogue.Biome(name, at)] = c;
        }
        foreach (var (name, target) in doc["same_as"] as JsonObject ?? new JsonObject())
        {
            var (from, to) = (TileCatalogue.Biome(name, $"{where}.same_as"), TileCatalogue.Biome((string?)target, $"{where}.same_as"));
            if (!t.GroundCover.TryGetValue(to, out var cover)) throw new InvalidDataException($"{where}.same_as: {target} has no ground cover");
            if (!t.GroundCover.TryAdd(from, cover)) throw new InvalidDataException($"{where}.same_as: {name} already has its own ground cover");
        }
        return t;
    }

    private static JsonObject Object(JsonObject doc, string key, string where) =>
        doc[key] as JsonObject ?? throw new InvalidDataException($"{where}: no {key}");

    private static Piece[] Set(JsonNode? s, string at)
    {
        var pieces = (s as JsonArray ?? throw new InvalidDataException($"{at}: a set is not a list")).Select(n =>
        {
            // [tile, x, y, z] or [tile, x, y, z, hue]
            if (n is not JsonArray a || a.Count is < 4 or > 5) throw new InvalidDataException($"{at}: a piece is not [tile, x, y, z(, hue)]");
            int x = (int?)a[1] ?? 0, y = (int?)a[2] ?? 0, z = (int?)a[3] ?? 0, hue = a.Count == 5 ? (int?)a[4] ?? 0 : 0;
            if (x is < -8 or > 8 || y is < -8 or > 8 || z is < -64 or > 64 || hue is < 0 or > 0xFFFF)
                throw new InvalidDataException($"{at}: offset or hue out of range in {a.ToJsonString()}");
            return new Piece(TileCatalogue.Id(a[0], at), (sbyte)x, (sbyte)y, (sbyte)z, (ushort)hue);
        }).ToArray();
        return pieces.Length > 0 ? pieces : throw new InvalidDataException($"{at}: an empty set");
    }
}
