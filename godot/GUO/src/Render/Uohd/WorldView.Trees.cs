// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using Godot;
using GUO.Assets;
using GUO.Game.GameObjects;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    // ClassicUO TreeArt and WorldModelSpritePlacement. A tree can span
    // diagonal strips, all pivoting around one trunk as the camera turns.
    private readonly Dictionary<ushort, Vector2> _treeContacts = new();

    private static class TreeArt
    {
        internal static (int Trunk, int Anchor) Parts(int graphic)
            => graphic switch
            {
                >= 0xD41 and <= 0xD44 => (0xD42, 0xD42),
                >= 0xD45 and <= 0xD4C => (0xD42, 0xD48),
                >= 0xD4D and <= 0xD53 => (0xD42, 0xD4F),
                >= 0xD57 and <= 0xD5B => (0xD59, 0xD59),
                >= 0xD5C and <= 0xD62 => (0xD59, 0xD5F),
                >= 0xD63 and <= 0xD69 => (0xD59, 0xD66),
                >= 0xD6E and <= 0xD72 => (0xD70, 0xD70),
                >= 0xD73 and <= 0xD79 => (0xD70, 0xD76),
                >= 0xD7A and <= 0xD7F => (0xD70, 0xD7D),
                >= 0xD84 and <= 0xD86 => (0xD85, 0xD85),
                >= 0xD87 and <= 0xD8B => (0xD85, 0xD89),
                >= 0xD8C and <= 0xD90 => (0xD85, 0xD8E),
                >= 0x12B5 and <= 0x12BD => (0x12B9, 0x12B9),
                >= 0x12BE and <= 0x12C7 => (0x12B9, 0x12C2),
                _ => (0, 0)
            };

        internal static bool TryRoot(GameObject obj, out GameObject root)
        {
            root = null;
            if (obj is not (Static or Multi) || obj.World?.Map == null) return false;
            var (trunk, anchor) = Parts(obj.Graphic);
            if (trunk == 0) return false;
            int delta = anchor - obj.Graphic;
            for (var part = obj.World.Map.GetTile(obj.X + delta, obj.Y - delta, false); part != null; part = part.TNext)
                if (!part.IsDestroyed && part is Static or Multi && part.Graphic == trunk && part.Z == obj.Z)
                { root = part; return true; }
            return false;
        }
    }

    // Contact is measured in pixels from the centre of the classic diamond.
    // Use the bottom band rather than letting an outlying root tip swing
    // the tree around the camera. Read only once per trunk graphic.
    private Vector2 TreeContact(ushort trunk)
    {
        if (trunk == 0) return default;
        if (_treeContacts.TryGetValue(trunk, out var contact)) return contact;
        var arts = Client.Game.UO.FileManager.Arts;
        var art = arts.GetArt((uint)(trunk + ArtLoader.MAX_LAND_DATA_INDEX_COUNT));
        if (art.Height <= 0 || art.Pixels.IsEmpty) return default;
        int first = trunk;
        while (TreeArt.Parts(first - 1).Anchor == trunk) first--;
        var rows = new (float Sum, int Count)[art.Height];
        for (int id = first; id == trunk || TreeArt.Parts(id).Anchor == trunk; id++)
        {
            var strip = id == trunk ? art : arts.GetArt((uint)(id + ArtLoader.MAX_LAND_DATA_INDEX_COUNT));
            if (strip.Pixels.IsEmpty) continue;
            int end = Math.Min(rows.Length, strip.Height);
            for (int d = 0; d < end; d++)
            for (int x = 0; x < strip.Width; x++)
            {
                if (strip.Pixels[(strip.Height - 1 - d) * strip.Width + x] == 0) continue;
                end = Math.Min(end, d + 44);
                rows[d].Sum += x + .5f - strip.Width * .5f + (id - trunk) * 44;
                rows[d].Count++;
            }
        }
        int bottom = Array.FindIndex(rows, row => row.Count > 0);
        if (bottom >= 0)
        {
            int band = Math.Clamp((rows.Length - bottom) / 10, 1, 44);
            float sum = 0;
            int count = 0;
            for (int d = bottom; d < bottom + band; d++)
            {
                sum += rows[d].Sum;
                count += rows[d].Count;
            }
            contact = new(sum / count, 21.5f - bottom);
        }
        return _treeContacts[trunk] = contact;
    }

    private static bool IsTree(string name) => name != null &&
        (name.Contains("tree", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("leaves", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("needles", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("blossoms", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("palm", StringComparison.OrdinalIgnoreCase) ||
         name.Equals("sapling", StringComparison.OrdinalIgnoreCase));

    private void AnchorTree(GameObject owner, bool canopy, ref Vector3 center, out Vector2 offset)
    {
        var root = owner;
        int strip = 0;
        _looksFar |= TreeArt.Parts(owner.Graphic).Trunk != 0;      // its trunk can stand some tiles away
        if (TreeArt.TryRoot(owner, out var anchor))
        {
            root = anchor;
            strip = owner.Graphic - TreeArt.Parts(owner.Graphic).Anchor;
        }
        else if (canopy)
        {
            for (var other = owner.World.Map.GetTile(owner.X, owner.Y, false); other != null; other = other.TNext)
            {
                if (other == owner || other is not (Static or Multi) || Math.Abs(other.Z - owner.Z) > 3) continue;
                ref var data = ref Client.Game.UO.FileManager.TileData.StaticData[other.Graphic];
                if (data.IsFoliage || data.Height < 5 || !IsTree(data.Name)) continue;
                root = other;
                break;
            }
        }
        var foot = TreeContact(root.Graphic);
        center = Position(root) + new Vector3((foot.Y + foot.X) / 44, 0, (foot.Y - foot.X) / 44);
        offset = new Vector2(strip * 44 - foot.X, -foot.Y);
    }
}
