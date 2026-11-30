// SPDX-License-Identifier: BSD-2-Clause
// GUO-owned: the map sizes a staged data set declares (docs/data_formats.md section 58).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using GUO.Utility.Logging;

namespace GUO.Assets
{
    /// <summary>
    /// Reads "map" from the stage.json beside a files override: {"map": {"4": [1024, 1024]}} says facet 4 of
    /// this stage is 1024 x 1024 tiles. Land and statics are indexed by column height, so a facet built at
    /// another size than its slot's default reads scrambled without it. A stage with no "map" key changes nothing.
    /// </summary>
    public static class StageMapSize
    {
        public static Dictionary<int, (int Width, int Height)> Read(string overrideFile)
        {
            var sizes = new Dictionary<int, (int, int)>();
            if (string.IsNullOrWhiteSpace(overrideFile)) return sizes;
            string file;
            try { file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(overrideFile)) ?? "", "stage.json"); }
            catch (Exception) { return sizes; }
            if (!File.Exists(file)) return sizes;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("map", out var map) || map.ValueKind != JsonValueKind.Object)
                    return sizes;
                foreach (var entry in map.EnumerateObject())
                {
                    if (!int.TryParse(entry.Name, out int facet) || facet < 0 || entry.Value.ValueKind != JsonValueKind.Array
                        || entry.Value.GetArrayLength() != 2
                        || !entry.Value[0].TryGetInt32(out int w) || !entry.Value[1].TryGetInt32(out int h)
                        || w < 8 || h < 8 || w > 65536 || h > 65536 || (w & 7) != 0 || (h & 7) != 0)
                    {
                        Log.Warn($"[stage] stage.json map entry '{entry.Name}' is not a facet with [width, height] in whole blocks; ignored: {file}");
                        continue;
                    }
                    sizes[facet] = (w, h);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[stage] stage.json could not be read for map sizes ({ex.Message}); ignored: {file}");
            }
            return sizes;
        }
    }
}
