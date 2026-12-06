// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
// Headless contract for the Light Explorer's engine-free parts: the light store (bounds,
// undo, save and reload), the proxy shape (visibility through walls, windows and doors,
// rooms), the house heuristic (stable ids, no duplication), the command path and the two
// shader injection markers. Synthetic data; no shard and no client data.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace GUO.Labs.LightExplorer;

public partial class LightExplorerProbe : Node
{
    private static int _failed;
    // Synthetic wall art, 20 Z tall, along X on the tile's far edge; an optional see-through
    // rectangle and an optional missing corner. Same pixel mapping as the wall recipe.
    private static uint[] WallArt(int width, int height, float holeA0, float holeA1, float holeZ0, float holeZ1, bool cutCorner)
    {
        var pixels = new uint[width * height];
        for (int row = 0; row < height; row++)
        for (int column = 0; column < width; column++)
        {
            float along = 1 + (column + .5f - (width >> 1)) / 22;
            float z = (height - 44 + 22 * (along + 1) - row - .5f) / 4;
            bool wall = along >= 0 && along <= 1 && z >= 0 && z <= 20;
            if (along > holeA0 && along < holeA1 && z > holeZ0 && z < holeZ1) wall = false;
            if (cutCorner && along < .3f && z > 14) wall = false;
            pixels[row * width + column] = wall ? 0xFF808080u : 0u;
        }
        return pixels;
    }

    private static void WindowWalls()
    {
        Check(!GUO.Renderer.Lights.LightOpenings.WindowWallsCast, "window walls cast is off until the command switches it on");
        var face = new GUO.Renderer.Lights.WallFaces.Face(true, 22, 0, 22);
        const int W = 44, H = 124;
        bool Frame(uint[] pixels, out float a0, out float a1, out float z0, out float z1)
            => GUO.Renderer.SpeedMode.PhysicalWorld.PhysicalArtRecipe.WindowFrame(
                new GUO.Assets.ArtInfo { Pixels = pixels, Width = W, Height = H }, face, 0, 1, 20, out a0, out a1, out z0, out z1);
        bool holed = Frame(WallArt(W, H, .3f, .7f, 8, 14, false), out float a0, out float a1, out float z0, out float z1);
        Check(holed && MathF.Abs(a0 - .3f) < .06f && MathF.Abs(a1 - .7f) < .06f && MathF.Abs(z0 - 8) < .6f && MathF.Abs(z1 - 14) < .6f,
            $"a window's opening is read from its see-through pixels ({a0:0.00}..{a1:0.00}, Z {z0:0.0}..{z1:0.0})");
        bool plain = Frame(WallArt(W, H, 0, 0, 0, 0, false), out a0, out a1, out z0, out z1);
        Check(plain && a0 == .25f && a1 == .75f && z0 == 6 && z1 == 17, "a painted pane falls back to the centred default opening");
        Check(a0 > 0 && a1 < 1 && z0 > 0 && z1 < 20, "the opening leaves a sill, a head and two jambs to cast");
        Check(!Frame(WallArt(W, H, .3f, .7f, 8, 14, true), out _, out _, out _, out _), "art that is not a full wall face is refused (stays unknown)");
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) _failed++;
        GD.Print((ok ? "[light-explorer-probe] ok   " : "[light-explorer-probe] FAIL ") + what);
    }

    public override void _Ready() => GetTree().Quit(Run() ? 0 : 1);

    internal static bool Run()
    {
        _failed = 0;
        Store(); var proxy = Shape(); Heuristic(proxy); Commands(); Shader();
        WindowWalls();
        GD.Print(_failed == 0 ? "[light-explorer-probe] PASS" : $"[light-explorer-probe] FAILED {_failed}");
        return _failed == 0;
    }

    private static void Store()
    {
        var store = new LightStore();
        Check(store.Add(0, new AuthoredLight { Id = "cu:1", X = 100, Y = 200, Z = 5 }), "add an authored light");
        Check(!store.Add(0, new AuthoredLight { Id = "cu:1", X = 1, Y = 1 }), "a second light with the same id is refused");
        Check(store.Update(0, store.Facet(0).Custom[0] with { Radius = 99, Energy = 1e9f, R = -3f }), "edit applies");
        var edited = store.Facet(0).Custom[0];
        Check(edited.Radius == LightStore.MaxRadius && edited.Energy == LightStore.MaxEnergy && edited.R == 0f, "range, intensity and colour are clamped");
        Check(store.SetOverride(0, new LightOverride { Id = "it:40001234", Enabled = false, Energy = 1.5f }), "override a world light");
        Check(store.OverrideFor(0, "it:40001234")?.Enabled == false, "override is read back");
        Check(store.Undo() && store.OverrideFor(0, "it:40001234") == null, "undo removes the override");
        Check(store.Redo() && store.OverrideFor(0, "it:40001234")?.Energy == 1.5f, "redo restores it");
        Check(store.NextCustomId(0) == "cu:2", "next custom id");

        string path = Path.Combine(Path.GetTempPath(), $"guo-light-explorer-probe-{System.Environment.ProcessId}.json");
        try
        {
            Check(store.Save(path) && !store.Dirty, "save");
            string saved = store.Serialize();
            Check(store.Remove(0, "cu:1") && store.Facet(0).Custom.Count == 0, "delete an authored light");
            Check(store.Undo() && store.Facet(0).Custom.Count == 1, "undo the delete");
            store.Remove(0, "cu:1");
            Check(store.Reload(path) && store.Serialize() == saved && !store.CanUndo, "reload returns to the saved file");
            var second = new LightStore();
            Check(second.Reload(path) && second.Serialize() == saved, "a fresh store reads the same file");
            File.WriteAllText(path, "{ \"schema\": \"other\" }");
            Check(!second.Reload(path) && second.Serialize() == saved, "a foreign file is refused and nothing changes");
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }

        var full = new LightStore();
        for (int i = 0; i < LightStore.MaxCustomPerFacet + 5; i++) full.Add(0, new AuthoredLight { Id = "cu:" + (i + 1) });
        Check(full.Facet(0).Custom.Count == LightStore.MaxCustomPerFacet, "authored lights per facet are capped");
    }

    // A 10 x 6 room at (10..19, 10..15), floor Z 0, walls 20 high, a two-tile window in the
    // south wall at x 14..15, a door in the east wall at y 12, and a second small room.
    private static LightProxy Shape(ProxyEdge door = ProxyEdge.DoorClosed)
    {
        var proxy = new LightProxy(0, 0, 40, 30, 0);
        for (int y = 10; y <= 15; y++) for (int x = 10; x <= 19; x++) proxy.SetRoofed(x, y);
        for (int x = 10; x <= 19; x++)
        {
            proxy.AddEdge(x, 10, true, 0f, 0, 20, ProxyEdge.Wall, 0);                       // north, y = 10
            proxy.AddEdge(x, 15, true, 1f, 0, 20, x is 14 or 15 ? ProxyEdge.Window : ProxyEdge.Wall, 0x0100); // south, y = 16
        }
        for (int y = 10; y <= 15; y++)
        {
            proxy.AddEdge(10, y, false, 0f, 0, 20, ProxyEdge.Wall, 0);                      // west, x = 10
            proxy.AddEdge(19, y, false, 1f, 0, 20, y == 12 ? door : ProxyEdge.Wall, 0x0675); // east, x = 20
        }
        proxy.AddFixture(new ProxyFixture(12, 11, 6, 0x0A22, "candle"));
        proxy.AddSurface(12, 11, 6);
        for (int y = 20; y <= 21; y++) for (int x = 10; x <= 11; x++) proxy.SetRoofed(x, y); // 4 tiles: below MinArea
        proxy.Seal();
        if (door != ProxyEdge.DoorClosed) return proxy;

        Check(proxy.Rooms.Count == 2 && proxy.Rooms[0].Area == 60 && proxy.Rooms[0].OpenSides == 0, "rooms: one closed 60-tile room and one open scrap");
        Check(proxy.Rooms[1].OpenSides > 0, "an unwalled shelter is a porch (open sides)");
        Check(proxy.Apertures.Count == 2 && proxy.Apertures.Any(a => a.Kind == ProxyEdge.Window && a.Length == 2)
            && proxy.Apertures.Any(a => a.Kind == ProxyEdge.DoorClosed && a.Length == 1), "openings: a two-tile window and a door");
        Check(proxy.Visible(12.5f, 12.5f, 10, 17.5f, 13.5f, 1) == ProxyVisibility.Clear, "inside to inside is clear");
        Check(proxy.Visible(12.5f, 12.5f, 10, 12.5f, 18.5f, 1) == ProxyVisibility.Blocked, "a solid wall blocks");
        Check(proxy.Visible(15f, 14.5f, 12, 15f, 17.5f, 12) == ProxyVisibility.ThroughAperture, "the window passes light at its height");
        Check(proxy.Visible(15f, 14.5f, 2, 15f, 17.5f, 2) == ProxyVisibility.Blocked, "below the sill the window's wall blocks");
        Check(proxy.Visible(15f, 14.5f, 30, 15f, 17.5f, 30) == ProxyVisibility.Clear, "above the wall top is clear");
        Check(proxy.Visible(18.5f, 12.5f, 10, 22.5f, 12.5f, 1) == ProxyVisibility.Blocked, "a closed door blocks");
        Check(proxy.Visible(12.5f, 12.5f, 10, 60f, 12.5f, 1) == ProxyVisibility.Unknown, "leaving the proxy is unknown, never clear");
        var open = Shape(ProxyEdge.DoorOpen);
        Check(open.Visible(18.5f, 12.5f, 10, 22.5f, 12.5f, 1) == ProxyVisibility.ThroughAperture, "an open door passes light");
        var unknown = Shape(ProxyEdge.DoorUnknown);
        Check(unknown.Visible(18.5f, 12.5f, 10, 22.5f, 12.5f, 1) == ProxyVisibility.Blocked && unknown.UnknownDoors == 1, "a door of unknown state blocks and is counted");
        Check(proxy.ToJson(0).Contains(LightProxy.Schema), "the proxy exports its versioned schema");
        return proxy;
    }

    private static void Heuristic(LightProxy proxy)
    {
        var none = Array.Empty<HouseHeuristic.Existing>();
        var first = HouseHeuristic.Propose(proxy, none);
        var again = HouseHeuristic.Propose(proxy, none);
        Check(first.Count == 2, $"a 60-tile room gets two lights (got {first.Count}); the 4-tile scrap gets none");
        Check(first.Select(p => p.Light.Id).SequenceEqual(again.Select(p => p.Light.Id)), "placement and ids are stable");
        Check(first.Any(p => p.Light.X == 12 && p.Light.Y == 11 && p.Light.Z == 6), "a fixture hint takes a light at its own height");
        Check(first.All(p => proxy.RoomAt(p.Light.X, p.Light.Y) == 0), "every proposal is inside its room");
        float apart = MathF.Sqrt(MathF.Pow(first[0].Light.X - first[1].Light.X, 2) + MathF.Pow(first[0].Light.Y - first[1].Light.Y, 2));
        Check(apart >= 3f, $"the two lights keep apart ({apart:0.0} tiles)");
        Check(first.All(p => !(p.Light.X == 19 && p.Light.Y == 12)), "no light on the door tile");
        var placed = first.Select(p => new HouseHeuristic.Existing(p.Light.X + 0.5f, p.Light.Y + 0.5f, p.Light.Z, p.Light.Radius)).ToArray();
        Check(HouseHeuristic.Propose(proxy, placed).Count == 0, "a lit room gets no further proposals");
        Check(HouseHeuristic.Building(proxy, 0).SetEquals(new[] { 0 }) && HouseHeuristic.Building(proxy, -1).Count == 0, "a building is the rooms joined by doors");
        Check(HouseHeuristic.Propose(proxy, none, null, new HashSet<int> { 1 }).Count == 0, "a room filter keeps proposals to the chosen building");
        var store = new LightStore();
        Check(store.AddBatch(0, first.Select(p => p.Light)) == 2 && store.AddBatch(0, again.Select(p => p.Light)) == 0, "accepting twice does not duplicate");
        Check(store.Undo() && store.Facet(0).Custom.Count == 0, "an accepted batch is one undo step");
    }

    private static void Commands()
    {
        bool enabled = LightExplorer.Enabled; var view = LightExplorer.View;
        try
        {
            LightExplorerCommands.Dispatch(null, new[] { "view", "bleed" });
            Check(LightExplorer.View == LightView.Bleed && LightExplorer.Enabled, "command: view bleed");
            LightExplorerCommands.Dispatch(null, new[] { "view", "3" });
            Check(LightExplorer.View == LightView.AO, "command: view by number");
            LightExplorerCommands.Dispatch(null, new[] { "view", "nonsense" });
            Check(LightExplorer.View == LightView.AO && LightExplorerCommands.LastMessage.StartsWith("usage"), "command: an unknown view changes nothing and says how");
            LightExplorerCommands.Dispatch(null, new[] { "close" });
            Check(LightExplorer.View == LightView.Off && !LightExplorer.Enabled, "command: close returns to the ordinary frame");
            Check(LightExplorer.Views.Length == 8 && LightExplorer.Views.All(v => v.Legend.Length > 20), "every view has a legend with its units");
        }
        finally { LightExplorer.Enabled = enabled; LightExplorer.View = view; }
    }

    private static void Shader()
    {
        using var file = Godot.FileAccess.Open("res://src/Render/SpeedMode/light_fragment.glsl.txt", Godot.FileAccess.ModeFlags.Read);
        string text = file?.GetAsText() ?? "";
        Check(text.Contains("// LABS_AMBIENT_VIEW") && text.Contains("// LABS_LAMP_VIEW"), "the light shader keeps both debug-view markers");
    }
}
#endif
