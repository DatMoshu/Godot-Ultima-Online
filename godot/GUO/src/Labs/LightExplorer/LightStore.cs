// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
// GUO Labs (L4): authored light data for the Light Explorer. Engine-free so the
// headless probe exercises exactly what the window edits. Nothing here is read
// by a default or exported client.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GUO.Labs.LightExplorer;

internal enum LightOrigin : byte { Static, Item, Mobile, Effect, Custom, Heuristic, Spill }

/// <summary>An independently authored light (custom or accepted heuristic). Tile X/Y, native UO Z.</summary>
internal sealed record AuthoredLight
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("origin")] public string Origin { get; init; } = "custom";
    [JsonPropertyName("x")] public int X { get; init; }
    [JsonPropertyName("y")] public int Y { get; init; }
    [JsonPropertyName("z")] public int Z { get; init; }
    [JsonPropertyName("radius")] public int Radius { get; init; } = 4;
    [JsonPropertyName("energy")] public float Energy { get; init; } = LightStore.DefaultEnergy;
    [JsonPropertyName("r")] public float R { get; init; } = 1f;
    [JsonPropertyName("g")] public float G { get; init; } = 0.78f;
    [JsonPropertyName("b")] public float B { get; init; } = 0.45f;
    [JsonPropertyName("enabled")] public bool Enabled { get; init; } = true;
    [JsonPropertyName("note")] public string Note { get; init; } = "";
}

/// <summary>Explicit edits of a light the world offers. Unset fields keep the live offer.</summary>
internal sealed record LightOverride
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("enabled")] public bool? Enabled { get; init; }
    [JsonPropertyName("radius")] public int? Radius { get; init; }
    [JsonPropertyName("energy")] public float? Energy { get; init; }
    [JsonPropertyName("r")] public float? R { get; init; }
    [JsonPropertyName("g")] public float? G { get; init; }
    [JsonPropertyName("b")] public float? B { get; init; }
    [JsonIgnore] public bool IsEmpty => Enabled == null && Radius == null && Energy == null && R == null;
}

internal sealed class FacetLights
{
    [JsonPropertyName("custom")] public List<AuthoredLight> Custom { get; set; } = new();
    [JsonPropertyName("overrides")] public List<LightOverride> Overrides { get; set; } = new();
    internal FacetLights Clone() => new() { Custom = new(Custom), Overrides = new(Overrides) };
}

internal sealed class LightFile
{
    [JsonPropertyName("schema")] public string Schema { get; set; } = LightStore.Schema;
    [JsonPropertyName("facets")] public Dictionary<string, FacetLights> Facets { get; set; } = new();
}

/// <summary>
/// Working copy plus undo. Only <see cref="Save"/> writes; <see cref="Reload"/> returns to the
/// file. Every mutation is one undo step, so an edit, an add, a delete and a heuristic apply
/// are all reversible until the session ends.
/// </summary>
internal sealed class LightStore
{
    internal const string Schema = "guo/light-explorer@0";
    internal const float DefaultEnergy = 2.2f; // RealtimeLightField.Energy
    internal const int MinRadius = 1, MaxRadius = 8; // RealtimeLightField.MaxRadius
    internal const float MinEnergy = 0f, MaxEnergy = 8f;
    internal const int MaxCustomPerFacet = 64;
    internal const int MaxUndo = 64;

    private readonly Dictionary<int, FacetLights> _facets = new();
    private readonly List<(int Facet, FacetLights State)> _undo = new(), _redo = new();
    internal bool Dirty { get; private set; }
    internal int Revision { get; private set; }
    internal string LastError { get; private set; }

    internal FacetLights Facet(int facet)
    {
        if (!_facets.TryGetValue(facet, out var value)) _facets[facet] = value = new FacetLights();
        return value;
    }

    internal static int ClampRadius(int radius) => Math.Clamp(radius, MinRadius, MaxRadius);
    internal static float ClampEnergy(float energy) => float.IsFinite(energy) ? Math.Clamp(energy, MinEnergy, MaxEnergy) : DefaultEnergy;
    internal static float ClampChannel(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 1f;
    internal static AuthoredLight Sanitize(AuthoredLight light) => light with
    {
        X = Math.Clamp(light.X, 0, 8191), Y = Math.Clamp(light.Y, 0, 8191), Z = Math.Clamp(light.Z, -128, 127),
        Radius = ClampRadius(light.Radius), Energy = ClampEnergy(light.Energy),
        R = ClampChannel(light.R), G = ClampChannel(light.G), B = ClampChannel(light.B),
        Origin = light.Origin == "heuristic" ? "heuristic" : "custom", Note = light.Note ?? ""
    };

    private void Push(int facet)
    {
        _undo.Add((facet, Facet(facet).Clone()));
        if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        _redo.Clear();
        Dirty = true; Revision++;
    }

    /// <summary>Adds a light, or returns false when its id exists (no duplication) or the facet is full.</summary>
    internal bool Add(int facet, AuthoredLight light)
    {
        var state = Facet(facet);
        light = Sanitize(light);
        if (string.IsNullOrWhiteSpace(light.Id) || state.Custom.Any(l => l.Id == light.Id)) return false;
        if (state.Custom.Count >= MaxCustomPerFacet) { LastError = $"At most {MaxCustomPerFacet} authored lights per facet."; return false; }
        Push(facet); Facet(facet).Custom.Add(light); return true;
    }

    /// <summary>One undo step for a whole accepted batch; ids already present are skipped.</summary>
    internal int AddBatch(int facet, IEnumerable<AuthoredLight> lights)
    {
        var state = Facet(facet);
        var fresh = new List<AuthoredLight>();
        foreach (var raw in lights)
        {
            var light = Sanitize(raw);
            if (string.IsNullOrWhiteSpace(light.Id) || state.Custom.Any(l => l.Id == light.Id) || fresh.Any(l => l.Id == light.Id)) continue;
            if (state.Custom.Count + fresh.Count >= MaxCustomPerFacet) { LastError = $"At most {MaxCustomPerFacet} authored lights per facet."; break; }
            fresh.Add(light);
        }
        if (fresh.Count == 0) return 0;
        Push(facet); Facet(facet).Custom.AddRange(fresh); return fresh.Count;
    }

    internal bool Remove(int facet, string id)
    {
        int index = Facet(facet).Custom.FindIndex(l => l.Id == id);
        if (index < 0) return false;
        Push(facet); Facet(facet).Custom.RemoveAt(index); return true;
    }

    internal bool Update(int facet, AuthoredLight light)
    {
        light = Sanitize(light);
        int index = Facet(facet).Custom.FindIndex(l => l.Id == light.Id);
        if (index < 0 || Facet(facet).Custom[index] == light) return false;
        Push(facet); Facet(facet).Custom[index] = light; return true;
    }

    /// <summary>Sets or clears (empty override) the explicit edit of a world-offered light.</summary>
    internal bool SetOverride(int facet, LightOverride edit)
    {
        if (string.IsNullOrWhiteSpace(edit.Id)) return false;
        edit = edit with
        {
            Radius = edit.Radius is int r ? ClampRadius(r) : null, Energy = edit.Energy is float e ? ClampEnergy(e) : null,
            R = edit.R is float cr ? ClampChannel(cr) : null, G = edit.R is float ? ClampChannel(edit.G ?? 1f) : null,
            B = edit.R is float ? ClampChannel(edit.B ?? 1f) : null
        };
        var list = Facet(facet).Overrides;
        int index = list.FindIndex(o => o.Id == edit.Id);
        if (index < 0 && edit.IsEmpty) return false;
        if (index >= 0 && list[index] == edit) return false;
        Push(facet); list = Facet(facet).Overrides;
        if (index >= 0) list.RemoveAt(index);
        if (!edit.IsEmpty) list.Add(edit);
        return true;
    }

    internal LightOverride OverrideFor(int facet, string id)
        => _facets.TryGetValue(facet, out var state) ? state.Overrides.FirstOrDefault(o => o.Id == id) : null;

    internal bool CanUndo => _undo.Count > 0;
    internal bool CanRedo => _redo.Count > 0;
    internal bool Undo() => Swap(_undo, _redo);
    internal bool Redo() => Swap(_redo, _undo);
    private bool Swap(List<(int Facet, FacetLights State)> from, List<(int Facet, FacetLights State)> to)
    {
        if (from.Count == 0) return false;
        var (facet, state) = from[^1]; from.RemoveAt(from.Count - 1);
        to.Add((facet, Facet(facet).Clone()));
        _facets[facet] = state; Dirty = true; Revision++; return true;
    }

    private static readonly JsonSerializerOptions Json = new()
    { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    internal string Serialize()
    {
        var file = new LightFile();
        foreach (var (facet, state) in _facets.OrderBy(p => p.Key))
        {
            if (state.Custom.Count == 0 && state.Overrides.Count == 0) continue;
            file.Facets[facet.ToString()] = new FacetLights
            {
                Custom = state.Custom.OrderBy(l => l.Id, StringComparer.Ordinal).ToList(),
                Overrides = state.Overrides.OrderBy(o => o.Id, StringComparer.Ordinal).ToList()
            };
        }
        return JsonSerializer.Serialize(file, Json);
    }

    /// <summary>Atomic: a failed write leaves the previous file in place.</summary>
    internal bool Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, Serialize());
            File.Move(temporary, path, true);
            Dirty = false; LastError = null; return true;
        }
        catch (Exception error) { LastError = "Cannot save lights: " + error.Message; return false; }
    }

    /// <summary>Replaces the working copy with the file (missing file = empty). Clears undo.</summary>
    internal bool Reload(string path)
    {
        try
        {
            var next = new Dictionary<int, FacetLights>();
            if (File.Exists(path))
            {
                var file = JsonSerializer.Deserialize<LightFile>(File.ReadAllText(path), Json);
                if (file == null || file.Schema != Schema) throw new InvalidDataException($"Expected schema {Schema}.");
                foreach (var (key, state) in file.Facets)
                {
                    if (!int.TryParse(key, out int facet) || state == null) continue;
                    var clean = new FacetLights();
                    foreach (var light in state.Custom ?? new())
                        if (!string.IsNullOrWhiteSpace(light?.Id) && clean.Custom.All(l => l.Id != light.Id)
                            && clean.Custom.Count < MaxCustomPerFacet) clean.Custom.Add(Sanitize(light));
                    foreach (var edit in state.Overrides ?? new())
                        if (!string.IsNullOrWhiteSpace(edit?.Id) && !edit.IsEmpty && clean.Overrides.All(o => o.Id != edit.Id))
                            clean.Overrides.Add(edit);
                    next[facet] = clean;
                }
            }
            _facets.Clear();
            foreach (var pair in next) _facets[pair.Key] = pair.Value;
            _undo.Clear(); _redo.Clear(); Dirty = false; Revision++; LastError = null; return true;
        }
        catch (Exception error) { LastError = "Cannot load lights: " + error.Message; return false; }
    }

    /// <summary>The next free "cu:n" id of a facet; ids are never reused within a session's file.</summary>
    internal string NextCustomId(int facet)
    {
        int max = 0;
        foreach (var light in Facet(facet).Custom)
            if (light.Id.StartsWith("cu:", StringComparison.Ordinal) && int.TryParse(light.Id.AsSpan(3), out int n)) max = Math.Max(max, n);
        return "cu:" + (max + 1);
    }
}
#endif
