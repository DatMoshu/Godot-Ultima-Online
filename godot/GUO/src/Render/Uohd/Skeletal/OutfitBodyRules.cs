using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GUO.Renderer.Uohd.Skeletal
{
    // A manifest names complete, independently qualified outfits. Version 2 replaces
    // only equipment. Version 1 retains the previous guarded body route for rollback.
    internal sealed class OutfitBodyRules
    {
        internal readonly record struct Slot(int Layer, ushort Graphic, ushort Anim);
        internal sealed record Fit(GltfModel Body, GltfModel[] Equipment);
        private sealed record Rule(Slot[] Slots, Fit Fit);
        private readonly List<Rule> _rules = new();
        internal bool ReplacesBody { get; private init; }

        internal Fit Match(ReadOnlySpan<Slot> slots)
        {
            foreach (Rule rule in _rules)
                if (slots.SequenceEqual(rule.Slots))
                    return rule.Fit;
            return null;
        }

        internal static OutfitBodyRules Load(string root, ushort body, GltfModel legacy,
            Func<string, GltfModel> load, Func<ushort, GltfModel> equipment)
        {
            string path = Path.Combine(root, "bodies", $"body_{body}.outfits.json");
            if (!File.Exists(path))
                return null;

            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path));
                JsonElement rules = doc.RootElement;
                int version = rules.GetProperty("version").GetInt32();
                if (version is not (1 or 2) ||
                    !HasDigest(legacy, RequiredString(rules, "base_sha256")))
                    return null;

                GltfModel candidate = legacy;
                if (version == 1)
                {
                    JsonElement source = rules.GetProperty("candidate");
                    string candidateFile = RequiredString(source, "file");
                    if (candidateFile != $"body_{body}_annealed.glb")
                        return null;
                    candidate = load(Path.Combine(root, "bodies", candidateFile));
                    if (!HasDigest(candidate, RequiredString(source, "sha256")) ||
                        !candidate.Skeleton.Names.AsSpan().SequenceEqual(legacy.Skeleton.Names) ||
                        !candidate.Skeleton.Parent.AsSpan().SequenceEqual(legacy.Skeleton.Parent) ||
                        !candidate.Skeleton.RestLocal.AsSpan().SequenceEqual(legacy.Skeleton.RestLocal))
                        return null;
                }

                var result = new OutfitBodyRules { ReplacesBody = version == 1 };
                foreach (JsonElement rule in rules.GetProperty("outfits").EnumerateArray())
                {
                    var models = new GltfModel[25];
                    var slots = new List<Slot>();
                    bool valid = true;
                    foreach (JsonElement item in rule.GetProperty("items").EnumerateArray())
                    {
                        int layer = item.GetProperty("layer").GetInt32();
                        ushort graphic = item.GetProperty("graphic").GetUInt16();
                        ushort anim = item.GetProperty("anim").GetUInt16();
                        if (layer is < 1 or > 24 || graphic == 0 || anim == 0 || models[layer] != null)
                        {
                            valid = false;
                            break;
                        }

                        GltfModel baseline = equipment(anim);
                        if (!HasDigest(baseline, RequiredString(item, "base_sha256")) ||
                            !MotionFileMatches(baseline, OptionalString(item, "base_motion_sha256")))
                        {
                            valid = false;
                            break;
                        }

                        string variant = OptionalString(item, "variant_file");
                        string variantDigest = OptionalString(item, "variant_sha256");
                        string variantMotion = OptionalString(item, "variant_motion_sha256");
                        GltfModel selected = baseline;
                        if (variant != null)
                        {
                            if (!SafeFile(variant))
                            {
                                valid = false;
                                break;
                            }
                            selected = load(Path.Combine(root, "equipment", body.ToString(), "outfits", variant));
                            if (!HasDigest(selected, variantDigest) || !MotionFileMatches(selected, variantMotion))
                            {
                                valid = false;
                                break;
                            }
                        }
                        else if (variantDigest != null || variantMotion != null)
                        {
                            valid = false;
                            break;
                        }

                        string selectedMotion = variant == null ? OptionalString(item, "base_motion_sha256") : variantMotion;
                        if (selectedMotion != null && selected.HeldMotion?.BindsTo(candidate) != true)
                        {
                            valid = false;
                            break;
                        }
                        models[layer] = selected;
                        slots.Add(new Slot(layer, graphic, anim));
                    }

                    if (!valid || !InsetsMatch(candidate, models))
                        continue;
                    Slot[] signature = slots.OrderBy(s => s.Layer).ToArray();
                    if (result.Match(signature) != null)
                        throw new InvalidDataException("Repeated outfit signature.");
                    result._rules.Add(new Rule(signature, new Fit(candidate, models)));
                }
                return result;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                GltfAssetManager.Warn($"Body outfits {path} skipped: {error.Message}");
                return null;
            }
        }

        private static bool InsetsMatch(GltfModel body, GltfModel[] models)
        {
            for (int layer = 1; layer < models.Length; layer++)
            {
                if (models[layer] == null)
                    continue;
                foreach (CpuSkinnedMesh mesh in models[layer].Meshes)
                {
                    // Legacy covers have unbound body triangle indices. Reject them.
                    if (mesh.BodyCover.Count > 0 || mesh.InvalidCoveredInsets || mesh.InvalidCoveredPoseInsets || (mesh.BodyInset.Count > 0 &&
                        (mesh.BodyInsetWearerDigest != body.SourceDigest.Value || body.Meshes.Count != 1 ||
                        !mesh.BodyInset.TrueForAll(run => CpuSkinnedMesh.ValidInsetRun(body.Meshes[0].VertexCount,
                            run.Start, run.Count, run.Meters, .008001f)))))
                        return false;
                    if (mesh.CoveredInsets != null)
                        foreach (CpuSkinnedMesh.CoveredInset inset in mesh.CoveredInsets)
                        {
                            GltfModel target = InsetTarget(inset.TargetLayer, body, models);
                            if (target == null || target.Meshes.Count != 1 ||
                                !inset.Matches(layer, inset.TargetLayer, target.Meshes[0]))
                                return false;
                        }
                    if (mesh.CoveredPoseInsets == null)
                        continue;
                    foreach (CoveredPoseInset inset in mesh.CoveredPoseInsets)
                    {
                        GltfModel target = InsetTarget(inset.TargetLayer, body, models);
                        if (target == null || target.Meshes.Count != 1 ||
                            !inset.Matches(layer, inset.TargetLayer, mesh, target.Meshes[0], target, body))
                            return false;
                        foreach (CpuSkinnedMesh.InsetRun[] sample in inset.SeatSamples)
                            if (sample != null && !inset.ValidSample(target.Meshes[0].VertexCount, sample))
                                return false;
                    }
                }
            }
            return true;
        }

        private static GltfModel InsetTarget(int layer, GltfModel body, GltfModel[] models) =>
            layer == 0 ? body : layer > 0 && layer < models.Length ? models[layer] : null;

        private static bool HasDigest(GltfModel model, string digest) =>
            model != null && model.Meshes.Count != 0 && digest != null && digest == model.SourceDigest.Value;

        private static bool MotionFileMatches(GltfModel model, string expected)
        {
            string path = Path.ChangeExtension(model.Path, "motion.json");
            return !File.Exists(path) ? expected == null && model.HeldMotion == null :
                expected != null && model.HeldMotion?.SourceDigest == expected && EquipmentMotion.Digest(path) == expected;
        }

        private static string RequiredString(JsonElement node, string key) => node.GetProperty(key).GetString();
        private static string OptionalString(JsonElement node, string key) =>
            node.TryGetProperty(key, out JsonElement value) ? value.GetString() : null;
        private static bool SafeFile(string name) => name.Length > 4 && name.EndsWith(".glb", StringComparison.Ordinal) &&
            name[..^4].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    }
}
