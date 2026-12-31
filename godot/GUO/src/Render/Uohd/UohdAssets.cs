// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using GUO.Configuration;

namespace GUO.Renderer.Uohd;

/// <summary>
///     PORT DEVIATION (GUO): where the UOHD views look for files GUO cannot ship (ADR-0062): world models,
///     characters, footprints, room data and panel art. tools/uohd_assets checks the folders.
/// </summary>
/// <remarks>
///     One root holds them all: UOHD_ASSETS_DIRECTORY, else the workspace's uohd folder (ADR-0032). The two
///     model folders can also be set on their own, or sit in the UO install, where ClassicUO's build looks.
///     Every input is optional. A missing one falls back to the original art or ClassicUO's rules, and
///     <see cref="Status" /> says so.
/// </remarks>
internal static class UohdAssets
{
    internal const string Tool = "launchers/pipeline/06_uohd_assets";
    internal const string Hint = "All of these are optional. " + Tool + " in the GUO source checks and builds them.";
    internal const string WorldModelsName = "World models", CharactersName = "Characters",
        FootprintsName = "Footprints", RoomsName = "Room data";
    internal const int MaxImageSide = 8192;
    internal const long MaxFileBytes = 256L << 20;

    internal static string Root
    {
        get
        {
            string set = System.Environment.GetEnvironmentVariable("UOHD_ASSETS_DIRECTORY");
            return string.IsNullOrWhiteSpace(set) ? Path.Combine(Workspace.Workspace.Root, "uohd") : set;
        }
    }

    internal static string WorldModels => ModelFolder("UOHD_WORLD_MODELS_DIRECTORY", "world_models");
    internal static string Characters => !CharacterPack.Overridden && CharacterPack.Installed
        ? CharacterPack.Models
        : ModelFolder("UOHD_MODELS_DIRECTORY", "models3d");
    internal static string Footprints => Path.Combine(Root, "shapes");
    internal static string Rooms => Path.Combine(Root, "enclosures");
    internal static string Panels => Path.Combine(Root, "ui");

    /// <summary>
    ///     Whether an installed world pack also changes where a UOHD connection lets the player walk. Off, so
    ///     that installing a look never changes movement; turn it on only for a shard that uses the same pack.
    /// </summary>
    internal static readonly bool ModelCollision = System.Environment.GetEnvironmentVariable("GUO_UOHD_MODEL_COLLISION") == "1";

    // A blank setting means the default. An unset folder that exists nowhere resolves to where it should go.
    private static string ModelFolder(string variable, string name)
    {
        string set = System.Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(set)) return set;
        string shared = Path.Combine(Root, name);
        if (Directory.Exists(shared)) return shared;
        string install = Settings.GlobalSettings?.UltimaOnlineDirectory;
        string legacy = string.IsNullOrEmpty(install) ? null : Path.Combine(install, name);
        return legacy != null && Directory.Exists(legacy) ? legacy : shared;
    }

    internal readonly record struct Input(string Name, bool Present, string Path, string Without, string Problem)
    {
        internal bool Used => Present && Problem == null;

        /// <summary>One line for the options page.</summary>
        internal string Summary => Used ? $"{Name}: installed"
            : $"{Name}: {(Present ? "found but not usable" : "not installed")}, using {Without}";
    }

    // Why an installed input was turned down, by name. Loaders run on workers, so this is shared.
    private static readonly ConcurrentDictionary<string, string> Problems = new();

    /// <summary>Notes that an installed input cannot be used, once per reason, in the log and for the options page.</summary>
    internal static void Reject(string name, string why)
    {
        if (Problems.TryGetValue(name, out string known) && known == why) return;
        Problems[name] = why;
        Godot.GD.PushWarning($"[UOHD] {name}: {why} {Tool} checks the files.");
    }

    /// <summary>Forgets an earlier rejection when the input is about to be read again.</summary>
    internal static void Retry(string name) => Problems.TryRemove(name, out _);

    /// <summary>Each optional input, whether it is there, and what the client does without it.</summary>
    internal static IEnumerable<Input> Status(int map)
    {
        string world = Path.Combine(WorldModels, "models.bin"), bodies = Path.Combine(Characters, "bodies");
        string shapes = Path.Combine(Footprints, "shapes.jsonl");
        string rooms = Path.Combine(Rooms, map.ToString(System.Globalization.CultureInfo.InvariantCulture), "topology.uoma");
        yield return Check(WorldModelsName, File.Exists(world), world, "shapes read from your UO art");
        yield return Check(CharactersName, Directory.Exists(bodies), bodies, "original sprites");
        yield return Check(FootprintsName, File.Exists(shapes), shapes, "whole-tile collision");
        yield return Check(RoomsName, File.Exists(rooms), rooms, "classic roof cut");

        static Input Check(string name, bool present, string path, string without) =>
            new(name, present, path, without, present ? Problems.GetValueOrDefault(name) : null);
    }

    internal static void Report(int map)
    {
        bool missing = false;
        foreach (var input in Status(map))
        {
            // An ordinary player needs none of them, so only the extras name what is absent.
            if (!input.Present && !WorldView.Extras) continue;
            missing |= !input.Present;
            Godot.GD.Print(input.Present ? $"[UOHD] {input.Name}: {input.Path}"
                : $"[UOHD] {input.Name}: not installed, using {input.Without} (looked for {input.Path})");
        }
        if (missing) Godot.GD.Print("[UOHD] " + Hint);
    }

    /// <summary>
    ///     A panel or sky image: the player's own file, else the one built into GUO. Null when there is neither.
    ///     Never throws for a missing, damaged or oversized file.
    /// </summary>
    internal static byte[] ReadPanel(string name)
    {
        string file = Path.GetFileName(name);
        try
        {
            string path = Path.Combine(Panels, file);
            if (File.Exists(path))
            {
                byte[] players = ReadImage(path, 2048);
                // A sound header over damaged data passes that check, and would then draw nothing.
                using var image = new Godot.Image();
                if (image.LoadPngFromBuffer(players) == Godot.Error.Ok) return players;
                throw new InvalidDataException($"{path} cannot be read as a PNG.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Godot.GD.PushWarning($"[UOHD] Using GUO's own {file}. {ex.Message}");
        }
        using Stream own = typeof(UohdAssets).Assembly.GetManifestResourceStream("uohd/ui/" + file);
        if (own == null) return null;
        byte[] data = new byte[own.Length];
        own.ReadExactly(data);
        return data;
    }

    /// <summary>Reads an image file whose header promises no more than <paramref name="maxSide" /> pixels a side.</summary>
    internal static byte[] ReadImage(string path, int maxSide = MaxImageSide)
    {
        CheckSize(path);
        byte[] data = File.ReadAllBytes(path);
        if (!ImageFits(data, maxSide)) throw new InvalidDataException($"{path} is not a PNG, JPEG or DDS image of at most {maxSide} pixels a side.");
        return data;
    }

    internal static void CheckSize(string path, long limit = MaxFileBytes)
    {
        long length = new FileInfo(path).Length;
        if (length > limit) throw new InvalidDataException($"{path} is {length >> 20} MB; the limit is {limit >> 20} MB.");
    }

    // Reads the size a decoder would allocate from the header, before anything is decoded.
    internal static bool ImageFits(ReadOnlySpan<byte> data, int maxSide)
    {
        long width = 0, height = 0;
        if (data.Length > 24 && data[..8].SequenceEqual<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            width = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
            height = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
        }
        else if (data.Length > 128 && data[..4].SequenceEqual("DDS "u8))
        {
            height = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
            width = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
        }
        else if (data.Length > 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            for (int at = 2; at + 9 < data.Length && data[at] == 0xFF;)
            {
                byte marker = data[at + 1];
                if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                {
                    height = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]);
                    width = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]);
                    break;
                }
                at += marker == 0xFF ? 1 : 2 + BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            }
        }
        return width > 0 && height > 0 && width <= maxSide && height <= maxSide;
    }
}
