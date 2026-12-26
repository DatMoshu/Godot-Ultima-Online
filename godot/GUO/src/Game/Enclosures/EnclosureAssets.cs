// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.IO;
using GUO.Game.Movement;
using Uohd.Enclosures;

namespace GUO.Game.Enclosures;

// RoomStore seeks individual tables by filename. Materialize only the requested
// facet from GUO.dll, even in exports without a loose Game directory.
internal static class EnclosureAssets
{
    internal static readonly string Root = Path.Combine(Godot.OS.GetUserDataDir(), "uohd", "enclosures");

    internal static void InstallMap(int map, string path)
    {
        using var source = typeof(EnclosureAssets).Assembly.GetManifestResourceStream($"uohd/enclosures/{map}.uoma");
        if (source == null) throw new FileNotFoundException($"No room archive for map {map}.");
        string parent = Directory.CreateDirectory(Path.GetDirectoryName(path)).FullName;
        string tmp = Path.Combine(parent, Path.GetRandomFileName());
        try
        {
            using (var target = File.Create(tmp)) source.CopyTo(target);
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }

    // Verify the actual embedded collision data, never a loose copy from a
    // different build. The geometry contract also checks the installed map.
    internal static Tuple<bool,string> Verify(string archive, string assets)
    {
        var temp = Directory.CreateTempSubdirectory("guo-enclosure-");
        try
        {
            foreach (string name in new[] { ClientFootprintSource.ShapesResource, ClientFootprintSource.OverridesResource })
            {
                using var source = typeof(EnclosureAssets).Assembly.GetManifestResourceStream(name);
                if (source == null) return Tuple.Create(false, "missing embedded " + name);
                using var output = File.Create(Path.Combine(temp.FullName, Path.GetFileName(name)));
                source.CopyTo(output);
            }
            bool verified = GeometryContract.Verify(archive, assets, temp.FullName, out string reason);
            return Tuple.Create(verified, reason);
        }
        finally { temp.Delete(true); }
    }
}
