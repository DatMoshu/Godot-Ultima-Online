using System.Text;

namespace GUO.MapGen.IR;

/// <summary>Ground names as the world format and the tile table write them: lower case with underscores.</summary>
public static class BiomeNames
{
    private static readonly Dictionary<string, BiomeId> ByName =
        Enum.GetValues<BiomeId>().ToDictionary(b => Snake(b.ToString()), b => b, StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<string> All => ByName.Keys;
    public static string Of(BiomeId id) => Snake(id.ToString());
    public static bool TryParse(string? name, out BiomeId id) { id = default; return name is not null && ByName.TryGetValue(name, out id); }

    private static string Snake(string name)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(name[i]));
        }
        return sb.ToString();
    }
}
