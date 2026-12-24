using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Uohd.Props;

// Metadata for one composed UOWM v1 pack. Never infer ownership from page ranges.
public sealed class PropCategories
{
    private readonly Dictionary<ushort, string> _categories = new();
    public bool Enabled(ushort graphic, bool world, bool props)
        => _categories.TryGetValue(graphic, out string category) && (category == "props" ? props : world);

    private static void UniqueProperties(JsonElement element)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate category metadata property");
    }

    public static PropCategories Load(Stream json, Stream models, IEnumerable<ushort> graphics)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        UniqueProperties(root);
        if (root.GetProperty("version").GetInt32() != 1) throw new InvalidDataException("Unsupported categories version");
        string expected = root.GetProperty("modelsSha256").GetString();
        string actual = Convert.ToHexString(SHA256.HashData(models)).ToLowerInvariant();
        if (!string.Equals(expected, actual, StringComparison.Ordinal)) throw new InvalidDataException("Categories models hash mismatch");
        var remaining = new HashSet<ushort>(graphics);
        var result = new PropCategories();
        foreach (var entry in root.GetProperty("graphics").EnumerateArray())
        {
            UniqueProperties(entry);
            ushort graphic = entry.GetProperty("graphic").GetUInt16();
            string category = entry.GetProperty("category").GetString();
            string animation = entry.GetProperty("animation").GetString();
            if (!remaining.Remove(graphic) || (category != "world" && category != "props")
                || string.IsNullOrWhiteSpace(entry.GetProperty("family").GetString())
                || entry.GetProperty("hue").GetString() != "zero"
                || !(animation == "static" || category == "props" && animation == "source-frames-v1"))
                throw new InvalidDataException("Invalid or conflicting category entry");
            result._categories.Add(graphic, category);
        }
        if (remaining.Count != 0) throw new InvalidDataException("Categories must cover every packed graphic");
        return result;
    }
}
