// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using GUO.Renderer.Uohd;
using GUO.Store;

namespace GUO.Configuration;

/// <summary>
/// Inspects installed optional content packs (<see cref="ModelPackFile"/> and
/// <c>guo/store-pack@2</c> / v1 packs), verifies client consumers before
/// offering activation, keeps client assets distinct from server modules, and
/// cleans up interrupted <c>.part</c> or staging files (#3858).
/// </summary>
internal static class GuoPackCatalog
{
    internal enum Kind { BuildModule, ClientAssetPack, ServerModule }

    internal sealed record Entry(
        string Id,
        string Name,
        Kind Kind,
        long Bytes,
        bool Installed,
        bool HasClientConsumer,
        bool CanActivate,
        string Status,
        string UnavailableReason);

    private static readonly HashSet<string> KnownClientV2Types = new(StringComparer.OrdinalIgnoreCase)
    {
        "static", "land", "texmap", "gump", "hue", "translation", "sound", "music",
        "multi", "tiledata", "light", "animation", "wearable", "font", "map",
        "region", "voice", "hd-art", "water", "mod",
    };

    public static string StoreRoot
    {
        get
        {
            string env = System.Environment.GetEnvironmentVariable("UO_CONTENT_STORE");
            return string.IsNullOrWhiteSpace(env) ? ProjectSettings.GlobalizePath("user://store") : env;
        }
    }

    public static int CleanupInterruptedStaging()
    {
        int cleaned = 0;
        try
        {
            string part = ModelPackFile.Installed + ".part";
            if (File.Exists(part))
            {
                File.Delete(part);
                cleaned++;
            }
        }
        catch (Exception) { }

        try
        {
            if (Directory.Exists(StoreRoot))
            {
                foreach (string f in Directory.EnumerateFiles(StoreRoot, "*.part", SearchOption.AllDirectories))
                {
                    try { File.Delete(f); cleaned++; } catch (Exception) { }
                }
                foreach (string d in Directory.EnumerateDirectories(StoreRoot, ".staging-*", SearchOption.AllDirectories))
                {
                    try { Directory.Delete(d, true); cleaned++; } catch (Exception) { }
                }
            }
        }
        catch (Exception) { }

        return cleaned;
    }

    public static IReadOnlyList<Entry> Scan()
    {
        CleanupInterruptedStaging();
        var list = new List<Entry>();

        // 1. Installed 3D Model Pack (model_pack.zip)
        var mp = new FileInfo(ModelPackFile.Installed);
        bool mpExists = mp.Exists;
        long mpBytes = mpExists ? mp.Length : 0;
        string mpDesc = string.Join(" ", ModelPackFile.Describe());
        bool mpUsable = mpExists && !mpDesc.Contains("cannot be used", StringComparison.OrdinalIgnoreCase);
        bool mpConsumer = GuoBuildFeatures.Uohd3DIncluded;
        list.Add(new Entry(
            Id: "uohd-model-pack",
            Name: "3D Model Pack (model_pack.zip)",
            Kind: Kind.ClientAssetPack,
            Bytes: mpBytes,
            Installed: mpExists,
            HasClientConsumer: mpConsumer,
            CanActivate: mpUsable && mpConsumer,
            Status: mpExists ? mpDesc : "Not installed (buildings fall back to UO art)",
            UnavailableReason: !mpConsumer
                ? "Excluded from this reduced build (uohd_3d=false)."
                : !mpExists ? "No model_pack.zip installed." : mpUsable ? "" : mpDesc));

        bool characters = CharacterPack.Installed;
        list.Add(new Entry(
            Id: "uohd-characters",
            Name: "3D characters, creatures and equipment",
            Kind: Kind.ClientAssetPack,
            Bytes: characters ? CharacterPack.InstalledBytes : 0,
            Installed: characters,
            HasClientConsumer: mpConsumer,
            CanActivate: characters && mpConsumer && !CharacterPack.Overridden,
            Status: CharacterPack.Status,
            UnavailableReason: !mpConsumer ? "3D views excluded from this build."
                : CharacterPack.Overridden ? "A custom character folder takes priority."
                : !characters ? "Import a character ZIP under Client." : ""));

        // 2. Installed Store packs (guo/store-pack@1 / guo/store-pack@2)
        if (Directory.Exists(StoreRoot))
        {
            foreach (string folder in Directory.EnumerateDirectories(StoreRoot))
            {
                string name = Path.GetFileName(folder);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                string manifestPath = Path.Combine(folder, "pack.json");
                if (!File.Exists(manifestPath)) continue;
                try
                {
                    var manifest = JsonSerializer.Deserialize<StoreManifest>(File.ReadAllText(manifestPath));
                    if (manifest == null) throw new InvalidDataException("Empty pack.json");
                    long bytes = FolderBytes(folder);
                    bool anyServer = string.Equals(manifest.Target, "server", StringComparison.OrdinalIgnoreCase);
                    bool anyClientSupported = false;
                    string unsupported = null;

                    if (string.Equals(manifest.Schema, "guo/store-pack@2", StringComparison.OrdinalIgnoreCase) && manifest.Components != null)
                    {
                        foreach (StoreComponent c in manifest.Components)
                        {
                            if (string.Equals(c.Target, "server", StringComparison.OrdinalIgnoreCase))
                            {
                                anyServer = true;
                            }
                            else if (KnownClientV2Types.Contains(c.Type ?? ""))
                            {
                                anyClientSupported = true;
                            }
                            else
                            {
                                unsupported ??= $"No client consumer for component type '{c.Type}'.";
                            }
                        }
                    }
                    else
                    {
                        anyClientSupported = manifest.Kind is "background" or "screensaver" or "postfx" or "razor-script";
                        if (!anyClientSupported)
                            unsupported = $"No client consumer for v1 pack kind '{manifest.Kind}'.";
                    }

                    Kind kind = anyServer && !anyClientSupported ? Kind.ServerModule : Kind.ClientAssetPack;
                    bool canActivate = kind == Kind.ClientAssetPack && anyClientSupported && unsupported == null;
                    string reason = kind == Kind.ServerModule
                        ? "Server-side module (target: server); managed by the shard host, not activated on clients."
                        : unsupported ?? "";
                    string packId = string.IsNullOrWhiteSpace(manifest.Id) ? name : manifest.Id;
                    list.Add(new Entry(
                        Id: packId,
                        Name: $"{manifest.Title ?? packId} ({manifest.Version ?? "0.0.0"})",
                        Kind: kind,
                        Bytes: bytes,
                        Installed: true,
                        HasClientConsumer: anyClientSupported,
                        CanActivate: canActivate,
                        Status: canActivate ? "Verified client consumer ready" : reason,
                        UnavailableReason: reason));
                }
                catch (Exception ex)
                {
                    list.Add(new Entry(
                        Id: name,
                        Name: name,
                        Kind: Kind.ClientAssetPack,
                        Bytes: FolderBytes(folder),
                        Installed: false,
                        HasClientConsumer: false,
                        CanActivate: false,
                        Status: $"Unusable pack: {ex.Message}",
                        UnavailableReason: ex.Message));
                }
            }
        }

        return list;
    }

    private static long FolderBytes(string folder)
    {
        long total = 0;
        try
        {
            foreach (string f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                total += new FileInfo(f).Length;
        }
        catch (Exception) { }
        return total;
    }
}
