// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.IO;
using GUO.Game.Movement;
using GUO.Renderer.Uohd;
using Uohd.Enclosures;

namespace GUO.Game.Enclosures;

// Room archives are baked from one exact set of map and art files, so GUO ships none (ADR-0062). They are
// read from UohdAssets.Rooms, one folder per facet, and used only after they match the player's own files.
internal static class EnclosureAssets
{
    internal static string Root => UohdAssets.Rooms;

    // Verify the collision data the client actually uses. The geometry contract also checks the installed map.
    internal static Tuple<bool,string> Verify(string archive, string assets)
    {
        string shapes = Path.Combine(UohdAssets.Footprints, ClientFootprintSource.ShapesFile);
        if (!File.Exists(shapes)) return Tuple.Create(false, $"no {ClientFootprintSource.ShapesFile} in {UohdAssets.Footprints}");
        if (File.Exists(Path.Combine(UohdAssets.Footprints, ClientFootprintSource.OverridesFile))) return Check(UohdAssets.Footprints);

        // The folder has no hand-made fixes of its own, so the ones GUO carries are in use. Put the two together.
        var temp = Directory.CreateTempSubdirectory("guo-enclosure-");
        try
        {
            File.Copy(shapes, Path.Combine(temp.FullName, ClientFootprintSource.ShapesFile));
            using (var own = ClientFootprintSource.OwnOverrides())
            using (var to = File.Create(Path.Combine(temp.FullName, ClientFootprintSource.OverridesFile))) own?.CopyTo(to);
            return Check(temp.FullName);
        }
        finally { temp.Delete(true); }

        Tuple<bool,string> Check(string folder)
        {
            bool verified = GeometryContract.Verify(archive, assets, folder, out string reason);
            return Tuple.Create(verified, reason);
        }
    }
}
