// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Linq;
using GUO.Assets;
using Uohd.Ships;

namespace GUO.Renderer.Uohd;

// Port of ClassicUO Game/WorldModels/ShipLayout. Retain each server tile
// as the pick target, but draw a single consistent hull at every heading.
// GUO rotates the source mesh at draw time instead of cloning its vertices.
internal sealed class ShipLayout
{
    internal readonly record struct Slot(ushort Graphic, int X, int Y, bool Fixture);
    private readonly Dictionary<Slot, Slot> _pieces = new();
    internal bool Lookup(Slot slot, out Slot source) => _pieces.TryGetValue(slot, out source);

    internal ShipLayout(List<MultiInfo> north, List<MultiInfo> proxy, int turns, WorldModels models)
    {
        // Only standard sailing ships have five runtime slots in this order:
        // root, helm, hold and the two planks. Custom multis keep their art.
        if (north.Count < 5 || proxy.Count < north.Count || proxy.Count > north.Count + 1 ||
            !ShipClientMath.IsHelmGraphic(north[1].ID) || !ShipClientMath.IsHelmGraphic(proxy[1].ID)) return;
        var available = new List<Slot>();
        var wanted = new List<Slot>();
        for (int i = 0; i < proxy.Count; i++)
        {
            var part = proxy[i];
            if (part.IsVisible != (i >= 5) || part.Z != 0 || !models.Enabled(part.ID, true, true)) return;
            available.Add(new(part.ID, part.X, part.Y, !part.IsVisible));
        }
        for (int i = 0; i < north.Count; i++)
        {
            var part = north[i];
            if (part.IsVisible != (i >= 5) || part.Z != 0 || !models.Enabled(part.ID, true, true)) return;
            int x = part.X, y = part.Y;
            for (int j = 0; j < turns; j++) (x, y) = (-y, x);
            wanted.Add(new(part.ID, x, y, !part.IsVisible));
        }

        void Assign(Slot source, Slot target)
        {
            _pieces[target] = source;
            // The open plank is a separate item graphic at the same station.
            ushort open = target.Graphic switch
            {
                0x3E85 => 0x3E84, 0x3E8A => 0x3E89, 0x3EB1 => 0x3ED5, 0x3EB2 => 0x3ED4, _ => 0
            };
            ushort plank = (ushort)(source.Graphic == 0x3EB1 ? 0x3ED5 : 0x3ED4);
            if (target.Fixture && open != 0 && models.Enabled(plank, true, true))
                _pieces[target with { Graphic = open }] = source with { Graphic = plank };
        }

        for (int i = 0; i < 5; i++) Assign(wanted[i], available[i]);
        available.RemoveRange(0, 5);
        wanted.RemoveRange(0, 5);
        // Match exact tile owners first. Only the art fragments with changed
        // anchors need an offset to the nearest remaining static component.
        for (int i = wanted.Count - 1; i >= 0; i--)
        {
            var source = wanted[i];
            int at = available.FindIndex(p => p.X == source.X && p.Y == source.Y);
            if (at < 0) continue;
            Assign(source, available[at]);
            available.RemoveAt(at);
            wanted.RemoveAt(i);
        }
        foreach (var source in wanted)
        {
            var target = available.MinBy(p => Math.Abs(source.X - p.X) + Math.Abs(source.Y - p.Y));
            Assign(source, target);
            available.Remove(target);
        }
        // Some long hulls use one additional art fragment in the proxy.
        foreach (var extra in available)
            _pieces[extra] = default;
    }
}
