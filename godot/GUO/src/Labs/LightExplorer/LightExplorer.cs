// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
// GUO Labs (L4): Light Explorer runtime. Debug views of the lighting speed mode's buffers,
// a table of this frame's lights, authored lights and a house heuristic. Engaged only by
// its command, its Options row or GUO_LIGHT_EXPLORER=1; until then every hook returns at
// once and the frame is the ordinary speed-mode frame.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Renderer.Lights;
using GUO.Renderer.SpeedMode;

namespace GUO.Labs.LightExplorer;

internal enum LightView { Off = 0, Depth = 1, Shape = 2, AO = 3, Direct = 4, Ambient = 5, Occlusion = 6, Bleed = 7 }

internal sealed class LightRow
{
    public string Id = "";
    public LightOrigin Origin;
    public int X, Y, Z, Radius;
    public float OffsetX, OffsetY, Energy;
    public Color Color;
    public bool Enabled = true, Edited, Indoor, Preview, InFrame;
    /// <summary>A window static's own soft glow (tiledata light source on a window), not a lamp.</summary>
    public bool WindowGlow;
    public ushort Graphic;
    public uint Serial;
    public string Note = "";
    /// <summary>Share of the light's reach-lit tiles the proxy shape says a wall blocks; -1 = not measured.</summary>
    public float Bleed = -1;
    /// <summary>Share of the proxy-visible tiles in range the reach map leaves dark; -1 = not measured.</summary>
    public float Clip = -1;
    public int LitTiles;
    /// <summary>The same two measures against the second shape source, when one is loaded; -1 otherwise.</summary>
    public float Bleed2 = -1, Clip2 = -1;
    public bool Editable => Origin is LightOrigin.Custom or LightOrigin.Heuristic && !Preview;
}

internal static class LightExplorer
{
    internal static bool Enabled = System.Environment.GetEnvironmentVariable("GUO_LIGHT_EXPLORER") == "1";
    internal static LightView View;
    internal static string SelectedId;
    internal static bool Isolate, ShowMarkers = true, ShowProxy;
    /// <summary>Opt-in: a lit room sends a small warm light out through each opening its lamps can see.</summary>
    internal static bool ApertureSpill;
    internal const int MaxSpillLights = 16;
    internal const float SpillShare = 0.5f;
    internal static readonly LightStore Store = new();
    internal static readonly List<LightRow> Rows = new();
    internal static readonly List<HouseHeuristic.Proposal> Preview = new();
    internal static LightProxy Proxy;
    /// <summary>An optional second shape source answering the same segment query (an external mesh export).</summary>
    internal static Func<float, float, float, float, float, float, ProxyVisibility> SecondShape;
    internal static string SecondShapeName = "";
    internal static int Facet;
    internal static int FrameStamp;
    internal static string Status = "";
    private static bool _loaded;
    private static int _statsStamp = -1000;
    private static readonly Dictionary<(int, int, int), (LightOrigin Origin, uint Serial, ushort Graphic, bool Window)> _offers = new();
    internal static (int X, int Y, int Z) Player;
    // Cost of the explorer's own hooks, for `lightexplorer cost`.
    internal static long CostTicks, CostFrames;
    internal static string CostReport()
    {
        double ms = CostFrames == 0 ? 0 : CostTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / CostFrames;
        double frame = Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000.0;
        string text = $"explorer hooks {ms:0.000} ms/frame over {CostFrames} frame(s); frame {frame:0.00} ms ({Engine.GetFramesPerSecond():0} fps); "
            + $"{Rows.Count} light(s), view {View}, spill {(ApertureSpill ? "on" : "off")}, second shape {(SecondShape == null ? "none" : SecondShapeName)}";
        CostTicks = CostFrames = 0;
        return text;
    }
    private static readonly List<(int Source, int Row)> _frameRows = new();
    private static readonly List<(string Id, float Bleed, float Clip, int Lit, float Bleed2, float Clip2)> _stats = new();

    internal static readonly (LightView View, string Name, string Legend)[] Views =
    {
        (LightView.Off, "off", "Ordinary frame: the light buffer multiplied into the world."),
        (LightView.Depth, "depth", "World Z of each pixel. Grey 0..1 = player Z -20 .. +80 (UO Z; 20 Z is about one storey, 11 Z one tile of screen height). Orange lines at player Z +10, +30, +50 ... (between storeys)."),
        (LightView.Shape, "shape", "Surface class: red floor, green wall facing south (+Y), blue wall facing east (+X), white upright, magenta roof, cyan water. Yellow = window opening flag. Dimmed = sheltered (cover flag)."),
        (LightView.AO, "ao", "Contact occlusion on floors and roofs. White = 1.0 (open), black = 0.66 (strongest; the term never goes lower). Walls and uprights have none (white)."),
        (LightView.Direct, "direct", "Direct light only: sun key x sun shadow, plus every lamp. Linear buffer value, 1.0 = white; above 1 is hue-normalised."),
        (LightView.Ambient, "ambient", "Ambient only: sky colour x contact occlusion x roof share. No sun key, no lamps. Linear buffer value."),
        (LightView.Occlusion, "occlusion", "Lamp energy by fate: green = delivered, red = removed by reach or shadow, blue = sun shadow (1 = fully shadowed). Energy is falloff x facing x intensity."),
        (LightView.Bleed, "bleed", "Lamp light that crosses the building envelope: magenta = the lamp and the pixel are on different sides of the cover flag (must pass an opening to be right), grey = same side. Yellow = window opening pixels."),
    };

    internal static string FilePath
    {
        get
        {
            string forced = System.Environment.GetEnvironmentVariable("GUO_LIGHT_EXPLORER_FILE");
            if (!string.IsNullOrWhiteSpace(forced)) return forced;
            string profile = ProfileManager.ProfilePath;
            return string.IsNullOrEmpty(profile) ? null : Path.Combine(profile, "labs_light_explorer.json");
        }
    }

    internal static void Enable()
    {
        Enabled = true;
        if (_loaded) return;
        _loaded = true;
        string path = FilePath;
        if (path != null && !Store.Reload(path)) Status = Store.LastError;
    }

    /// <summary>Called from the offer seam while enabled: remember what made the offer at this tile.</summary>
    internal static void ObserveOffer(GameObject obj, ushort graphic)
    {
        if (!Enabled || obj == null) return;
        var origin = obj switch
        {
            Mobile => LightOrigin.Mobile, Item => LightOrigin.Item, Static or Multi => LightOrigin.Static, _ => LightOrigin.Effect
        };
        ushort art = obj.Graphic;
        ref var statics = ref Client.Game.UO.FileManager.TileData.StaticData;
        bool window = obj is Static or Multi && art < statics.Length && statics[art].IsWindow;
        _offers[(obj.X, obj.Y, obj.Z)] = (origin, obj is Entity entity ? entity.Serial : 0u, graphic, window);
    }

    private static string IdFor(LightOrigin origin, uint serial, ushort graphic, int x, int y, int z) => origin switch
    {
        LightOrigin.Item => $"it:{serial:X8}",
        LightOrigin.Mobile => $"mo:{serial:X8}",
        LightOrigin.Static => $"st:{x},{y},{z}:{graphic:X4}",
        _ => $"fx:{x},{y},{z}"
    };

    /// <summary>
    /// Rewrites this frame's offers: explicit overrides, authored lights, the heuristic
    /// preview and isolation. Returns the new count. World offers keep their live position.
    /// </summary>
    internal static int ApplySources(RealtimeLightField.Source[] sources, int count, int capacity,
        int facet, RealtimeLightField field)
    {
        if (!Enabled) { _offers.Clear(); return count; }
        Enable();
        Facet = facet; FrameStamp++;
        Rows.Clear(); _frameRows.Clear();
        var seen = new HashSet<string>();
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            var s = sources[i];
            var (origin, serial, graphic, window) = _offers.TryGetValue((s.X, s.Y, s.Z), out var offer) ? offer : (LightOrigin.Effect, 0u, (ushort)0, false);
            string id = IdFor(origin, serial, graphic, s.X, s.Y, s.Z);
            for (int n = 2; !seen.Add(id); n++) id = IdFor(origin, serial, graphic, s.X, s.Y, s.Z) + "#" + n;
            var row = new LightRow { Id = id, Origin = origin, X = s.X, Y = s.Y, Z = s.Z, OffsetX = s.OffsetX, OffsetY = s.OffsetY,
                Radius = s.Radius, Energy = s.Energy, Color = s.Color, Graphic = graphic, Serial = serial, WindowGlow = window };
            var edit = Store.OverrideFor(facet, id);
            if (edit != null)
            {
                row.Edited = true;
                row.Enabled = edit.Enabled ?? true;
                row.Radius = edit.Radius ?? row.Radius; row.Energy = edit.Energy ?? row.Energy;
                if (edit.R is float r) row.Color = new Color(r, edit.G ?? 1f, edit.B ?? 1f);
                s = new RealtimeLightField.Source(s.X, s.Y, s.Z, row.Radius, row.Color, s.OffsetX, s.OffsetY, s.Curve, row.Energy, s.CustomCurve);
            }
            Rows.Add(row);
            if (!row.Enabled) continue;
            _frameRows.Add((kept, Rows.Count - 1));
            sources[kept++] = s;
        }
        _offers.Clear();
        foreach (var light in Store.Facet(facet).Custom) kept = AddAuthored(sources, kept, capacity, field, light, false);
        foreach (var proposal in Preview)
            if (Store.Facet(facet).Custom.All(l => l.Id != proposal.Light.Id))
                kept = AddAuthored(sources, kept, capacity, field, proposal.Light, true);
        if (ApertureSpill && Proxy != null) kept = AddSpill(sources, kept, capacity, field);
        if (Isolate && SelectedId != null)
        {
            int selected = _frameRows.FindIndex(p => Rows[p.Row].Id == SelectedId);
            if (selected >= 0)
            {
                var (source, rowIndex) = _frameRows[selected];
                sources[0] = sources[source]; kept = 1;
                _frameRows.Clear(); _frameRows.Add((0, rowIndex));
            }
        }
        foreach (var (_, rowIndex) in _frameRows) Rows[rowIndex].InFrame = true;
        return kept;
    }

    private static int AddAuthored(RealtimeLightField.Source[] sources, int kept, int capacity,
        RealtimeLightField field, AuthoredLight light, bool preview)
    {
        var row = new LightRow { Id = light.Id, Origin = light.Origin == "heuristic" ? LightOrigin.Heuristic : LightOrigin.Custom,
            X = light.X, Y = light.Y, Z = light.Z, Radius = light.Radius, Energy = light.Energy,
            Color = new Color(light.R, light.G, light.B), Enabled = light.Enabled, Preview = preview, Note = light.Note };
        Rows.Add(row);
        if (!light.Enabled || kept >= capacity || field == null || !field.Contains(light.X, light.Y)) return kept;
        _frameRows.Add((kept, Rows.Count - 1));
        sources[kept] = new RealtimeLightField.Source(light.X, light.Y, light.Z, light.Radius, row.Color,
            0f, 0f, LightCurve.C, light.Energy);
        return kept + 1;
    }

    /// <summary>
    /// Light leaving a lit room through its openings. For every lamp standing in a room of the
    /// proxy shape and every window or open door of that room the lamp sees (a segment query at
    /// the opening's own height), one small light is placed just outside the opening. A wall with
    /// no opening gets none, a closed or unknown door gets none, and an unlit room gets none.
    /// Derived each frame, never saved; the pane's own glow is a separate, existing effect.
    /// </summary>
    private static int AddSpill(RealtimeLightField.Source[] sources, int kept, int capacity, RealtimeLightField field)
    {
        int made = 0, lamps = _frameRows.Count;
        for (int n = 0; n < lamps && made < MaxSpillLights; n++)
        {
            var (sourceIndex, rowIndex) = _frameRows[n];
            var lamp = Rows[rowIndex];
            if (lamp.Origin is LightOrigin.Effect or LightOrigin.Spill || lamp.Preview || lamp.WindowGlow) continue;
            int room = Proxy.RoomAt(lamp.X, lamp.Y);
            if (room < 0 || MathF.Abs(lamp.Z - Proxy.FloorZ) > 18f) continue;
            float lx = lamp.X + 0.5f, ly = lamp.Y + 0.5f;
            foreach (int id in Proxy.Rooms[room].Apertures)
            {
                var opening = Proxy.Apertures[id];
                if (opening.Kind is not (ProxyEdge.Window or ProxyEdge.DoorOpen)) continue;
                float cx = opening.CentreX, cy = opening.CentreY, mid = (opening.ZBase + opening.ZTop) * 0.5f;
                float distance = MathF.Sqrt((cx - lx) * (cx - lx) + (cy - ly) * (cy - ly));
                if (distance > lamp.Radius + 1f) continue;
                // Outward: away from the lamp's side of the wall line.
                float nx = opening.AlongX ? 0f : (lx < cx ? 1f : -1f), ny = opening.AlongX ? (ly < cy ? 1f : -1f) : 0f;
                if (Proxy.Visible(lx, ly, lamp.Z + 10f, cx + nx * 0.4f, cy + ny * 0.4f, mid) != ProxyVisibility.ThroughAperture) continue;
                float ox = cx + nx * 0.75f, oy = cy + ny * 0.75f;
                int tx = (int)MathF.Floor(ox), ty = (int)MathF.Floor(oy);
                if (kept >= capacity || made >= MaxSpillLights || field == null || !field.Contains(tx, ty)) return kept;
                float near = distance / (lamp.Radius + 2f);
                float reach = Math.Clamp(1f - near * near, 0f, 1f);
                float energy = lamp.Energy * SpillShare * reach * MathF.Min(opening.Length, 2);
                if (energy < 0.05f) continue;
                int z = (int)MathF.Round(opening.Kind == ProxyEdge.Window ? opening.ZBase - LightProxy.WindowSill : opening.ZBase);
                var row = new LightRow { Id = $"sp:{opening.X},{opening.Y},{(opening.AlongX ? 'x' : 'y')}:{lamp.Id}", Origin = LightOrigin.Spill,
                    X = tx, Y = ty, Z = z, OffsetX = ox - tx - 0.5f, OffsetY = oy - ty - 0.5f, Radius = 3, Energy = energy, Color = lamp.Color,
                    Note = $"Spill of {lamp.Id} through {opening.Kind} {opening.Id} ({opening.Length} tile(s), Z {opening.ZBase:0}..{opening.ZTop:0}); {SpillShare:0.00} x lamp x distance falloff." };
                Rows.Add(row);
                _frameRows.Add((kept, Rows.Count - 1));
                sources[kept++] = new RealtimeLightField.Source(tx, ty, z, row.Radius, row.Color, row.OffsetX, row.OffsetY, LightCurve.C, energy);
                made++;
            }
        }
        return kept;
    }

    /// <summary>After the frame's lights are built: debug view parameters and the measurements.</summary>
    internal static void ApplyFrame(SpeedLightFrame frame, RealtimeLightField field, int playerX, int playerY, int playerZ)
    {
        frame.LabsView = 0;
        if (!Enabled) return;
        Player = (playerX, playerY, playerZ);
        frame.LabsView = (int)View; frame.LabsViewZ = playerZ;
        for (int i = 0; i < frame.Count; i++)
        {
            var s = frame.Lights[i].Source;
            bool indoor = field != null && field.IsRoofed(s.X, s.Y);
            frame.Lights[i].LabsIndoor = indoor;
            foreach (var (source, rowIndex) in _frameRows) if (source == i) { Rows[rowIndex].Indoor = indoor; break; }
        }
        if (View != LightView.Off)
        {
            // The views show the raw buffer: no blur across it, no window patches on top
            // except where the patch is itself the direct light under inspection.
            frame.Soften = 0;
            if (View != LightView.Direct) frame.RenderPatches = null;
        }
        if (Proxy != null && FrameStamp - _statsStamp >= 20)
        {
            _statsStamp = FrameStamp; _stats.Clear();
            for (int i = 0; i < frame.Count; i++)
            {
                int rowIndex = -1;
                foreach (var (source, r) in _frameRows) if (source == i) { rowIndex = r; break; }
                if (rowIndex < 0) continue;
                var proxy = Proxy;
                var (bleed, clip, lit) = Measure(proxy.Visible, frame.Lights[i].Source, frame.Lights[i].Reach, proxy.Contains, proxy.IsSolid);
                var (bleed2, clip2, _) = SecondShape == null ? (-1f, -1f, 0)
                    : Measure(SecondShape, frame.Lights[i].Source, frame.Lights[i].Reach, proxy.Contains, proxy.IsSolid);
                _stats.Add((Rows[rowIndex].Id, bleed, clip, lit, bleed2, clip2));
            }
        }
        foreach (var (id, bleed, clip, lit, bleed2, clip2) in _stats)
        {
            var row = Rows.FirstOrDefault(r => r.Id == id);
            if (row != null) { row.Bleed = bleed; row.Clip = clip; row.LitTiles = lit; row.Bleed2 = bleed2; row.Clip2 = clip2; }
        }
    }

    /// <summary>
    /// Compares a lamp's reach map with the proxy shape, tile by tile at floor height.
    /// Bleed: reach says lit, a wall line of the proxy says blocked. Clip: the proxy sees the
    /// tile (clear or through an opening), the reach map leaves it dark.
    /// </summary>
    internal static (float Bleed, float Clip, int Lit) Measure(Func<float, float, float, float, float, float, ProxyVisibility> shape,
        in RealtimeLightField.Source source, RealtimeLightField.SpeedReach reach, Func<int, int, bool> contains, Func<int, int, bool> solid)
    {
        if (shape == null || reach?.Pixels == null || reach.Scale <= 0) return (-1, -1, 0);
        int measured = 0;
        float lx = source.X + 0.5f, ly = source.Y + 0.5f, lz = source.Z + 10f;
        int lit = 0, bleed = 0, visible = 0, clipped = 0, tiles = reach.Side / reach.Scale;
        for (int ty = 0; ty < tiles; ty++) for (int tx = 0; tx < tiles; tx++)
        {
            int x = reach.X + tx, y = reach.Y + ty;
            float d = MathF.Sqrt((x + 0.5f - lx) * (x + 0.5f - lx) + (y + 0.5f - ly) * (y + 0.5f - ly));
            if (d > source.Radius || d < 0.75f || !contains(x, y) || solid(x, y)) continue;
            int px = tx * reach.Scale + reach.Scale / 2, py = ty * reach.Scale + reach.Scale / 2;
            bool reached = reach.Pixels[(py * reach.Side + px) * 2] >= 64;
            var seen = shape(lx, ly, lz, x + 0.5f, y + 0.5f, source.Z + 1f);
            if (seen == ProxyVisibility.Unknown) continue;
            measured++;
            if (reached) { lit++; if (seen == ProxyVisibility.Blocked) bleed++; }
            if (seen != ProxyVisibility.Blocked) { visible++; if (!reached) clipped++; }
        }
        // Fewer than a handful of tiles the shape can answer for is no measurement.
        if (measured < 6) return (-1, -1, lit);
        return (lit == 0 ? 0 : bleed / (float)lit, visible == 0 ? 0 : clipped / (float)visible, lit);
    }

    // ---- authoring -------------------------------------------------------------------

    internal static LightRow Selected => SelectedId == null ? null : Rows.FirstOrDefault(r => r.Id == SelectedId);

    internal static string AddAt(int x, int y, int z)
    {
        Enable();
        string id = Store.NextCustomId(Facet);
        if (!Store.Add(Facet, new AuthoredLight { Id = id, X = x, Y = y, Z = z })) { Status = Store.LastError ?? "Cannot add."; return null; }
        SelectedId = id; Status = $"Added {id} at {x},{y},{z}. Not saved yet."; return id;
    }

    internal static bool Delete(string id)
    {
        if (Store.Remove(Facet, id)) { if (SelectedId == id) SelectedId = null; Status = $"Deleted {id}. Not saved yet."; return true; }
        Status = "Only authored lights (cu:, he:) can be deleted; a world light can be switched off instead."; return false;
    }

    /// <summary>Edits an authored light, or stores an explicit override for a world light.</summary>
    internal static bool Edit(string id, bool? enabled = null, int? radius = null, float? energy = null,
        Color? color = null, int? x = null, int? y = null, int? z = null)
    {
        var authored = Store.Facet(Facet).Custom.FirstOrDefault(l => l.Id == id);
        if (authored != null)
            return Store.Update(Facet, authored with
            {
                Enabled = enabled ?? authored.Enabled, Radius = radius ?? authored.Radius, Energy = energy ?? authored.Energy,
                R = color?.R ?? authored.R, G = color?.G ?? authored.G, B = color?.B ?? authored.B,
                X = x ?? authored.X, Y = y ?? authored.Y, Z = z ?? authored.Z
            });
        var row = Rows.FirstOrDefault(r => r.Id == id);
        if (row == null || row.Preview) return false;
        var edit = Store.OverrideFor(Facet, id) ?? new LightOverride { Id = id };
        edit = edit with
        {
            Enabled = enabled ?? edit.Enabled, Radius = radius ?? edit.Radius, Energy = energy ?? edit.Energy,
            R = color?.R ?? edit.R, G = color?.G ?? edit.G, B = color?.B ?? edit.B
        };
        return Store.SetOverride(Facet, edit);
    }

    /// <summary>Drops every explicit edit of a world light; it follows its item or static again.</summary>
    internal static bool Revert(string id) => Store.SetOverride(Facet, new LightOverride { Id = id });

    internal static bool Save()
    {
        string path = FilePath;
        if (path == null) { Status = "No profile folder to save into."; return false; }
        bool ok = Store.Save(path);
        Status = ok ? "Saved " + path : Store.LastError; return ok;
    }

    internal static bool Reload()
    {
        string path = FilePath;
        if (path == null) { Status = "No profile folder to load from."; return false; }
        bool ok = Store.Reload(path); _loaded = true;
        Status = ok ? "Reloaded " + path : Store.LastError; return ok;
    }

    /// <summary>Proposals for the building the player stands in, or for every room in view.</summary>
    internal static int PreviewHeuristic(bool everyRoom = false)
    {
        Preview.Clear();
        if (Proxy == null) { Status = "No proxy shape yet: turn on Lighting speed mode and stand in view of the house."; return 0; }
        var existing = new List<HouseHeuristic.Existing>();
        foreach (var row in Rows)
            if (row.Enabled && !row.Preview && !row.WindowGlow && row.Origin is not (LightOrigin.Effect or LightOrigin.Mobile or LightOrigin.Spill))
                existing.Add(new(row.X + 0.5f, row.Y + 0.5f, row.Z, row.Radius));
        HashSet<int> building = null;
        if (!everyRoom)
        {
            building = HouseHeuristic.Building(Proxy, Proxy.RoomAt(Player.X, Player.Y));
            if (building.Count == 0) { Status = "Stand inside the house first (under its roof), or preview every room in view."; return 0; }
        }
        Preview.AddRange(HouseHeuristic.Propose(Proxy, existing, null, building));
        Status = $"Preview: {Preview.Count} light(s) in {Preview.Select(p => p.Room).Distinct().Count()} room(s). Nothing is saved until Apply and Save.";
        return Preview.Count;
    }

    internal static int ApplyHeuristic()
    {
        int added = Store.AddBatch(Facet, Preview.Select(p => p.Light));
        Preview.Clear();
        Status = $"Accepted {added} heuristic light(s) (one undo step). Not saved yet.";
        return added;
    }

    internal static void SetView(LightView view) { Enable(); View = view; }

    internal static bool TrySetView(string name)
    {
        foreach (var (view, viewName, _) in Views)
            if (string.Equals(viewName, name, StringComparison.OrdinalIgnoreCase) || name == ((int)view).ToString())
            { SetView(view); return true; }
        return false;
    }

    internal static string Legend => Views[(int)View].Legend;

    // ---- shader fragments, injected into the speed-mode light pass in Labs builds only ----

    /// <summary>Inside the ambient draw, after its terms are known. View id in reach_bounds.w, base Z in unused.z.</summary>
    internal const string AmbientGlsl = """
            int lview=int(pc.reach_bounds.w+0.5);
            if(lview>0) {
                vec3 c=vec3(0.0);
                if(lview==1 && kind!=0) {
                    c=vec3(clamp((surface.z-pc.unused.z+20.0)/100.0,0.0,1.0));
                    if(mod(surface.z-pc.unused.z+10.5,20.0)<1.0) c=mix(c,vec3(1.0,0.6,0.0),0.6);
                } else if(lview==2) {
                    c=kind==1 ? vec3(1,0,0) : kind==2 ? vec3(0,1,0) : kind==3 ? vec3(0,0,1) : kind==4 ? vec3(1)
                        : kind==5 ? vec3(1,0,1) : kind==6 ? vec3(0,1,1) : vec3(0);
                    if((packed&16)!=0) c*=0.45;
                    if((packed&64)!=0) c=vec3(1.0,0.9,0.0);
                } else if(lview==3 && kind!=0) c=vec3(clamp((ao-0.66)/0.34,0.0,1.0));
                else if(lview==4) c=pc.colour_energy.rgb*(direct_vis*ndotl*mix(1.0,ao,0.35))*roof;
                else if(lview==5) c=pc.reach_bounds.rgb*ao*roof;
                else if(lview==6) c=vec3(0.0,0.0,kind!=0 ? 1.0-sun : 0.0);
                else if(lview==7 && (packed&64)!=0) c=vec3(0.35,0.3,0.0);
                light=vec4(c,1.0); return;
            }
""";

    /// <summary>Inside a lamp draw, before its output. View id + 16 x (lamp under cover) in origin_curve.w.</summary>
    internal const string LampGlsl = """
    {
        int lraw=int(pc.origin_curve.w+0.5), lview=lraw&15;
        if(lview>0) {
            if(lview<=3 || lview==5) discard;
            float energy=pc.colour_energy.w*falloff*facing, vis=visibility*shadow;
            if(lview==6) { light=vec4(energy*(1.0-vis),energy*vis,0.0,0.0); return; }
            if(lview==7) {
                float e=energy*vis;
                light=((lraw&16)!=0)!=((packed&16)!=0) ? vec4(e,0.0,e,0.0) : vec4(vec3(e*0.2),0.0);
                return;
            }
        }
    }
""";
}
#endif
