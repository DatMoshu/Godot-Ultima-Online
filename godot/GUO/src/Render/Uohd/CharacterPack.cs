// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace GUO.Renderer.Uohd;

/// <summary>Verified, optional skeletal models. Never unpack over a loose models3d folder.</summary>
internal static class CharacterPack
{
    // UltimateAssets 52da2182. Trust the pinned inventory, not hashes supplied by an arbitrary ZIP.
    private const string Manifest = "models.sha256.json";
    private const string InventoryHash = "25F2DA5B6873DAA481B635E816E475AF2AEC9D183CF65EA9FBA6E5B00D8FE742";
    internal const long InstalledBytes = 114202347; // 708 payload files, two indexes and the notice
    private static string Home => Path.Combine(ModelPackFile.Folder ?? Workspace.Workspace.Root, "character-pack-v1");
    internal static string Models => Path.Combine(Home, "models3d");
    internal static bool Installed => File.Exists(Path.Combine(Home, Manifest)) && Directory.Exists(Models);
    internal static bool Overridden => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("UOHD_MODELS_DIRECTORY"));
    internal static string Status => Overridden ? "Using a custom character folder" :
        Installed ? "Installed: 176 body IDs and 349 equipment fits" : "Optional - sprites without models";
    private static int _revision;
    internal static int Revision => Volatile.Read(ref _revision);

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }

    private static Dictionary<string, string> Inventory(byte[] bytes)
    {
        Require(Convert.ToHexString(SHA256.HashData(bytes)) == InventoryHash, "Unrecognized character pack version");
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Manifest] = InventoryHash,
            ["index.json"] = "B2753E85A035DCFEEF33DF701D86FA676262B79FB470A7D4B47F888EAEB9AE6E",
            ["LICENSE"] = "9B4FA203B0A674BACC62B909272BCB0577D88DA251C3272C3A8CCF77DE5C7A41"
        };
        foreach (var item in JsonSerializer.Deserialize<Dictionary<string, string>>(bytes))
            files.Add("models3d/" + item.Key, item.Value);
        return files;
    }

    private static byte[] Read(ZipArchiveEntry entry, int limit)
    {
        Require(entry.Length <= limit, "Character pack exceeds its size limit");
        byte[] bytes = new byte[(int)entry.Length];
        using var stream = entry.Open();
        stream.ReadExactly(bytes);
        Require(stream.ReadByte() == -1, "Invalid character file size");
        return bytes;
    }

    // Only write names from the pinned inventory. No archive path or symlink is extracted directly.
    internal static bool TryInstall(string path, out string message)
    {
        message = null;
        using var zip = ZipFile.OpenRead(path);
        var manifest = zip.GetEntry(Manifest);
        if (manifest == null) return false; // the scenery reader checks its own format
        var files = Inventory(Read(manifest, 128 << 10));
        Require(zip.Entries.Count == files.Count, "Character pack has missing or extra files");
        var names = new HashSet<string>(files.Keys, StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
            Require(names.Remove(entry.FullName), "Unexpected or duplicate character file");
        Require(!Overridden, "A custom UOHD_MODELS_DIRECTORY is active");
        Require(!Directory.Exists(Home), "Remove the existing character pack before reinstalling");
        string destination = Home;
        string temp = destination + "." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            int left = (int)InstalledBytes;
            foreach (var entry in zip.Entries)
            {
                string expected = files[entry.FullName];
                var bytes = Read(entry, Math.Min(left, 32 << 20));
                left -= bytes.Length;
                Require(Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase),
                    "Character data failed verification");
                string file = Path.Combine(temp, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, bytes);
            }
            Require(left == 0, "Incomplete character pack");
            Directory.Move(temp, destination);
            Interlocked.Increment(ref _revision);
            message = "Installed characters and creatures. Enable 3D and select Perspective to see them.";
            return true;
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    internal static string Remove()
    {
        try
        {
            string root = Home;
            if (!Directory.Exists(root)) return "No character pack installed.";
            // Leave any edited or extra files alone, even inside the managed directory.
            const string changed = "Character folder changed. Your files have been kept";
            void CheckPath(string path) => Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, changed);
            CheckPath(root);
            string manifest = Path.Combine(root, Manifest);
            CheckPath(manifest);
            Require(new FileInfo(manifest).Length <= 128 << 10, changed);
            var files = Inventory(File.ReadAllBytes(manifest));
            var directories = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in files.Keys)
                for (int i = file.IndexOf('/'); i >= 0; i = file.IndexOf('/', i + 1)) directories.Add(file[..i]);
            void Verify(string dir)
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(dir))
                {
                    CheckPath(path);
                    string key = Path.GetRelativePath(root, path).Replace('\\', '/');
                    if (Directory.Exists(path))
                    {
                        Require(directories.Contains(key), changed);
                        Verify(path);
                        continue;
                    }
                    Require(files.Remove(key, out string expected), changed);
                    using var stream = File.OpenRead(path);
                    Require(stream.Length <= 32 << 20 &&
                        Convert.ToHexString(SHA256.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase), changed);
                }
            }
            Verify(root);
            Require(files.Count == 0, changed);
            string removed = root + "." + Guid.NewGuid().ToString("N");
            Directory.Move(root, removed);
            Interlocked.Increment(ref _revision);
            Directory.Delete(removed, true);
            return "Removed the character pack. Loose models and scenery are unchanged.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return $"Not removed: {ex.Message}";
        }
    }
}
