// SPDX-License-Identifier: BSD-2-Clause
// GUO-owned (owner water sprint 2026-11-22): --water-look-shot --water-look-only coast|pan|bench|review|controls.
// Matched captures of coasts for the seam work: stills at fixed spots under a pinned light
// level and a frozen water clock, and a cell-by-cell pan that measures what changes on screen
// when the water windows re-centre. "review" shoots fixed scenes (stills, clips on a stepped
// clock, frame times) for before/after comparisons. "controls" proves each Water panel control
// changes water pixels and Undo puts them back, and shoots the panel with a pad focus. Dev shards
// only (staff [go). The profile is put back.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using GUO.Game.UI.Gumps;
using GUO.Input;
using GUO.Input.Gamepad;
using GUO.Renderer.Water;
using GumpLabel = GUO.Game.UI.Controls.Label;

namespace GUO.Host;

internal static class WaterSprintShot
{
    // Trammel: the Haven pier coast (the owner's reference), a Haven beach, Britain's docks.
    private const string DefaultSpots = "haven-pier:3515 2598 -5;haven-beach:3496 2610 -5;britain-docks:1489 1757 -5";

    private static string Env(string name, string fallback) =>
        System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    private static int EnvInt(string name, int fallback) =>
        int.TryParse(System.Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    public static async System.Threading.Tasks.Task<bool> Run(Node host, Game.World world, string dir, string mode)
    {
        var profile = ProfileManager.CurrentProfile;
        int overall = world.Light.Overall, real = world.Light.RealOverall;
        float? frozen = WaterRender.FrozenSeconds;
        bool speedMode = profile.LightingSpeedMode;
        try
        {
            // GUO_WSS_SPEEDMODE=1|0: realtime lighting (lighting speed mode) on or off for the shots; unset keeps the profile's.
            // GUO_WSS_SET="name=v[,v];...": water uniforms forced for the run (floats or vec2), to switch one effect off.
            string forced = Env("GUO_WSS_SET", "");
            if (forced != "")
            {
                WaterRender.CaptureOverrides = new Dictionary<string, Variant>();
                foreach (string part in forced.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] kv = part.Split('=');
                    float[] v = Array.ConvertAll(kv[1].Split(','), t => float.Parse(t, CultureInfo.InvariantCulture));
                    WaterRender.CaptureOverrides[kv[0].Trim()] = v.Length == 2 ? new Vector2(v[0], v[1]) : v[0];
                }
            }
            int sm = EnvInt("GUO_WSS_SPEEDMODE", -1);
            if (sm >= 0) profile.LightingSpeedMode = sm != 0;
            // GUO_WSS_LIGHT: the world light level, 0 full day to 30 the darkest night, set on the
            // client only and again after every move; unset keeps the shard's own light.
            _light = EnvInt("GUO_WSS_LIGHT", -1);
            // The swell is a function of the water clock; frozen, two frames differ only by what moved.
            if (EnvInt("GUO_WSS_FREEZE", 1) != 0) WaterRender.FrozenSeconds = 40f;
            string style = Env("GUO_WSS_STYLE", "");
            var look = WaterLookShot.FromProfile(Profile.CreatePlayerDefaults());
            if (style != "") look = look with { Style = style };
            WaterLookShot.Apply(world, profile, look);
            await InputProbe.Say(host, "[go " + Env("GUO_WSS_FACET", "Trammel"));
            await InputProbe.Wait(host, 120);
            GUO.Renderer.CleanShots.Set(true);
            float zoom = float.TryParse(Env("GUO_WSS_ZOOM", "1"), NumberStyles.Float, CultureInfo.InvariantCulture, out float zz) ? zz : 1f;
            if (Client.Game.GetScene<Game.Scenes.GameScene>()?.Camera is { } cam) cam.Zoom = zoom;
            return mode switch
            {
                "pan" => await Pan(host, world, dir),
                "bench" => await Bench(host, world, dir),
                "review" => await Review(host, world, dir),
                "controls" => await Controls(host, world, dir),
                _ => await Coast(host, world, dir)
            };
        }
        finally
        {
            GUO.Renderer.CleanShots.Set(false);
            WaterRender.FrozenSeconds = frozen;
            world.Light.Overall = overall; world.Light.RealOverall = real;
            profile.LightingSpeedMode = speedMode;
            WaterRender.CaptureOverrides = null;
        }
    }

    private static int _light = -1;

    private static void PinLight(Game.World world)
    {
        if (_light >= 0) world.Light.Overall = world.Light.RealOverall = Math.Clamp(_light, 0, 30);
    }

    private static IEnumerable<(string Name, int X, int Y, int Z)> Spots()
    {
        foreach (string part in Env("GUO_WSS_SPOTS", DefaultSpots).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] nv = part.Split(':');
            string[] c = nv[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (c.Length < 2 || !int.TryParse(c[0], out int x) || !int.TryParse(c[1], out int y)) continue;
            int z = c.Length > 2 && int.TryParse(c[2], out int pz) ? pz : -5;
            yield return (nv.Length > 1 ? nv[0] : $"{x}_{y}", x, y, z);
        }
    }

    private static async System.Threading.Tasks.Task<bool> GoTo(Node host, Game.World world, int x, int y, int z, int settle)
    {
        // The player object is replaced on a facet change and gone for a few frames after it: wait
        // for one instead of reading through a null (a run then ended with no result).
        for (int i = 0; i < 120 && world.Player == null; i++) await InputProbe.Wait(host, 5);
        if (world.Player == null) { GD.PrintErr("[water sprint] no player in the world (logged out?)"); return false; }
        await InputProbe.Say(host, $"[go {x} {y} {z}");
        for (int i = 0; i < 60 && !(world.Player is { } p && p.X == x && p.Y == y); i++) await InputProbe.Wait(host, 5);
        PinLight(world);
        await InputProbe.Wait(host, settle);
        PinLight(world);
        await InputProbe.Wait(host, 4);
        return world.Player is { } at && at.X == x && at.Y == y;
    }

    private static async System.Threading.Tasks.Task<Image> Grab(Node host)
    {
        await host.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return host.GetViewport().GetTexture().GetImage();
    }

    private static async System.Threading.Tasks.Task<bool> Coast(Node host, Game.World world, string dir)
    {
        bool ok = true;
        foreach (var s in Spots())
        {
            bool at = await GoTo(host, world, s.X, s.Y, s.Z, 240);
            ok &= at;
            using Image shot = await Grab(host);
            shot.SavePng(Path.Combine(dir, $"coast-{s.Name}.png"));
            var (ms, rebuilds) = WaterRender.MaskStats;
            GD.Print($"[water sprint] coast {s.Name} at {world.Player.X},{world.Player.Y} arrived={at} maskMs={ms:F2} maskRebuilds={rebuilds}");
            var p = ProfileManager.CurrentProfile;
            GD.Print($"[water sprint] lighting: speedMode={p.LightingSpeedMode} supported={GUO.Renderer.SpeedMode.SpeedModeDebug.Supported} reason={GUO.Renderer.SpeedMode.SpeedModeDebug.UnavailableReason ?? "none"} weatherBound={GUO.Renderer.SpeedMode.Weather.SpeedModeWeatherRuntime.LastFrameBound} style={p.WaterStyle}");
        }
        return ok;
    }

    // Default review scenes, name:x y z:zoom:light (Trammel; light 0 is day, higher is darker).
    private const string DefaultScenes = "still:2087 2861 -3:1:0;shore:3496 2610 -5:1:0;dusk:3515 2598 -5:1:18;wide:3515 2598 -5:2:0";

    /// <summary>
    /// Matched review frames of fixed scenes (GUO_WSS_SCENES): a full-size still with the water
    /// clock held, then GUO_WSS_CLIP_FRAMES half-size frames with the clock stepped by
    /// 1/GUO_WSS_CLIP_FPS a frame, so two builds draw the same water moments, then frame times with
    /// vsync off and the clock running. A scene's zoom is the camera's (above 1 is zoomed out).
    /// Writes scenes.csv; clips go to clip-NAME/.
    /// </summary>
    private static async System.Threading.Tasks.Task<bool> Review(Node host, Game.World world, string dir)
    {
        int clip = EnvInt("GUO_WSS_CLIP_FRAMES", 48), fps = Math.Max(1, EnvInt("GUO_WSS_CLIP_FPS", 12));
        int bench = EnvInt("GUO_WSS_BENCH_FRAMES", 240);
        float still = float.TryParse(Env("GUO_WSS_TIME", "40"), NumberStyles.Float, CultureInfo.InvariantCulture, out float t0) ? t0 : 40f;
        var camera = Client.Game.GetScene<Game.Scenes.GameScene>()?.Camera;
        Directory.CreateDirectory(dir);
        using var csv = new StreamWriter(Path.Combine(dir, "scenes.csv"));
        csv.WriteLine("scene,x,y,z,zoom,light,width,height,style,frames,medianMs,p95Ms,maxMs,maskMs,gpuMedianMs,gpuP95Ms");
        bool ok = true;
        foreach (string part in Env("GUO_WSS_SCENES", DefaultScenes).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] f = part.Split(':');
            string[] at = f.Length > 1 ? f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
            if (at.Length < 3) { GD.PrintErr($"[water sprint] bad scene '{part}'"); ok = false; continue; }
            string name = f[0];
            float zoom = f.Length > 2 && float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float zz) ? zz : 1f;
            _light = f.Length > 3 && int.TryParse(f[3], out int l) ? l : 0;
            if (camera != null) camera.Zoom = zoom;
            WaterRender.FrozenSeconds = still;
            if (!await GoTo(host, world, int.Parse(at[0]), int.Parse(at[1]), int.Parse(at[2]), 240)) { ok = false; continue; }
            if (camera != null) camera.Zoom = zoom;
            await InputProbe.Wait(host, 30);
            using (Image shot = await Grab(host))
            {
                shot.SavePng(Path.Combine(dir, $"{name}.png"));
                GD.Print($"[water sprint] review {name} still {shot.GetWidth()}x{shot.GetHeight()} zoom={camera?.Zoom} light={_light}");
            }

            string frames = Path.Combine(dir, $"clip-{name}");
            Directory.CreateDirectory(frames);
            for (int i = 0; i < clip; i++)
            {
                WaterRender.FrozenSeconds = still + i / (float)fps;
                PinLight(world);
                await InputProbe.Wait(host, 2);
                using Image frame = await Grab(host);
                frame.Resize(frame.GetWidth() / 2, frame.GetHeight() / 2, Image.Interpolation.Nearest);
                frame.SavePng(Path.Combine(frames, $"{name}-{i:D3}.png"));
            }

            WaterRender.FrozenSeconds = null;
            var gpu = new List<double>(bench);
            var t = await FrameTimes(host, world, bench, gpu);
            var size = host.GetViewport().GetVisibleRect().Size;
            string line = string.Create(CultureInfo.InvariantCulture,
                $"{name},{world.Player.X},{world.Player.Y},{world.Player.Z},{camera?.Zoom ?? 1f},{_light},{(int)size.X},{(int)size.Y},{ProfileManager.CurrentProfile.WaterStyle},{t.Count},{Percentile(t, 0.5):F3},{Percentile(t, 0.95):F3},{(t.Count > 0 ? t[^1] : 0):F3},{WaterRender.MaskStats.Ms:F2},{Percentile(gpu, 0.5):F3},{Percentile(gpu, 0.95):F3}");
            csv.WriteLine(line);
            GD.Print("[water sprint] review " + line);
        }
        return ok;
    }

    /// <summary>
    /// Every Water panel control in turn on one held shore frame, set through the panel as a
    /// click would set it, and put back with Undo. Water pixels only (styled against classic, and
    /// still in the reference frames, so art and creatures are left out); each control is compared
    /// with a frame taken just before it, so slow scene drift does not count, and a row with no
    /// change gives the noise. Ripple settings are compared on one pattern of splashes, with the
    /// same setting twice as the noise. Writes controls.csv and panel.png.
    /// </summary>
    private static async System.Threading.Tasks.Task<bool> Controls(Node host, Game.World world, string dir)
    {
        var camera = Client.Game.GetScene<Game.Scenes.GameScene>()?.Camera;
        float zoom = camera?.Zoom ?? 1f;
        string[] at = Env("GUO_WSS_SPOT", "3496 2610 -5").Split(' ');
        Directory.CreateDirectory(dir);
        _light = 0;
        WaterRender.FrozenSeconds = 40f;
        if (!await GoTo(host, world, int.Parse(at[0]), int.Parse(at[1]), int.Parse(at[2]), 240)) return false;
        if (camera != null) camera.Zoom = zoom;

        UIManager.GetGump<WaterQuickGump>()?.Dispose();
        WaterQuickGump.Open(world);
        var gump = UIManager.GetGump<WaterQuickGump>();
        HSliderBar S(string name) => Field<HSliderBar>(gump, name);
        HSliderBar Pair(string name) => Field<(GumpLabel, HSliderBar)>(gump, name).Item2;
        Checkbox Box(string name) => Field<Checkbox>(gump, name);
        void Style(string id) => Field<Combobox>(gump, "_style").SelectedIndex = Array.IndexOf(Field<string[]>(gump, "_ids"), id);
        string Says() => string.Join(" / ", Array.FindAll(
            new[] { Field<GumpLabel>(gump, "_surfaceReason").Text, Field<GumpLabel>(gump, "_depthReason").Text },
            t => !string.IsNullOrEmpty(t)));

        gump.OnButtonClick(11); // Coastal
        await PanelShot(host, gump, dir);
        Box("_ripples").IsChecked = false; // rings that move would hide what the still controls change
        gump.OnButtonClick(4); // Apply: where every Undo below goes back to

        using var csv = new StreamWriter(Path.Combine(dir, "controls.csv"));
        csv.WriteLine("control,waterPixels,changed,changedShare,afterUndoOrNoise,panelSays");
        bool ok = true;
        void Row(string control, int water, int changed, int back, string says)
        {
            string line = string.Create(CultureInfo.InvariantCulture,
                $"{control},{water},{changed},{(water > 0 ? (double)changed / water : 0):F4},{back},\"{says}\"");
            csv.WriteLine(line);
            GD.Print("[water sprint] control " + line);
            if (changed <= back && !control.StartsWith("no change")) ok = false;
        }

        async System.Threading.Tasks.Task<(byte[] Frame, bool[] Water, int Count)> Reference()
        {
            gump.OnButtonClick(21); // Classic
            byte[] classic = await Settled(host, 100);
            gump.OnButtonClick(3);
            byte[] a = await Settled(host, 100), b = await Settled(host, 45), c = await Settled(host, 45);
            var water = new bool[a.Length / 3];
            int count = 0;
            for (int i = 0; i < water.Length; i++)
            {
                water[i] = Differs(a, classic, i) && !Differs(a, b, i) && !Differs(a, c, i);
                if (water[i]) count++;
            }
            return (a, water, count);
        }

        async System.Threading.Tasks.Task Each((byte[] Frame, bool[] Water, int Count) r, params (string Name, Action Change)[] tests)
        {
            foreach (var (name, change) in tests)
            {
                PinLight(world);
                byte[] before = await Settled(host, 30);
                change();
                string says = Says();
                PinLight(world);
                int changed = Changed(await Settled(host, 90), before, r.Water);
                gump.OnButtonClick(3); // Undo
                PinLight(world);
                int back = Changed(await Settled(host, 90), before, r.Water);
                Row(name, r.Count, changed, back, says);
            }
        }

        var lighting = await Reference();
        await Each(lighting,
            ("no change (noise)", () => { }),
            ("look Calm", () => gump.OnButtonClick(10)),
            ("look Rough", () => gump.OnButtonClick(12)),
            ("style classic", () => gump.OnButtonClick(21)),
            ("wave speed 20", () => S("_speed").Value = 20),
            ("wave height 150", () => S("_wave").Value = 150),
            ("sun glints 150", () => S("_glint").Value = 150),
            ("wind 100", () => S("_wind").Value = 100),
            ("low motion on", () => Box("_lowMotion").IsChecked = true),
            ("surf and foam 0", () => S("_foam").Value = 0),
            ("shore waves 0", () => Pair("_shore").Value = 0),
            ("depth colour 0", () => Pair("_depth").Value = 0),
            ("caustics 0", () => Pair("_caustics").Value = 0),
            ("storm preview 100", () => Pair("_stormPreview").Value = 100),
            ("no change again (noise)", () => { }));

        // Shallow shores belong to the styles other than lighting; they share the depth rows.
        Style("uo");
        Box("_shallow").IsChecked = true;
        Pair("_shallowStrength").Value = 60;
        gump.OnButtonClick(4);
        var uo = await Reference();
        await Each(uo,
            ("uo: shallow shores off", () => Box("_shallow").IsChecked = false),
            ("uo: shore strength 0", () => Pair("_shallowStrength").Value = 0));

        // Ripples: the same splashes under each setting (the boat wake is filmed by the wake mode).
        Style("lighting");
        Box("_ripples").IsChecked = true;
        gump.OnButtonClick(4);
        async System.Threading.Tasks.Task<byte[]> Splashed()
        {
            await InputProbe.Wait(host, 100);
            var field = WaterRender.Ripples;
            field.Reset();
            await InputProbe.Wait(host, 4); // the field centres on the player again
            for (int y = -12; y <= 12; y += 4)
            for (int x = -12; x <= 12; x += 4)
                field.Stamp(world.Player.X + x, world.Player.Y + y, 1.2f, 1f);
            return await Settled(host, 12);
        }
        S("_ripplesDensity").Value = 100;
        byte[] full = await Splashed();
        int same = Changed(await Splashed(), full, lighting.Water);
        S("_ripplesDensity").Value = 0;
        Row("ripple density 100 vs 0 (splashes)", lighting.Count, Changed(await Splashed(), full, lighting.Water), same, Says());
        S("_ripplesDensity").Value = 100;
        Box("_ripples").IsChecked = false;
        Row("ripples and wakes on vs off (splashes)", lighting.Count, Changed(await Splashed(), full, lighting.Water), same, Says());

        gump.OnButtonClick(3);
        gump.Dispose();
        return ok;
    }

    // The panel as a pad user meets it, the D-pad walked down to a slider.
    private static async System.Threading.Tasks.Task PanelShot(Node host, WaterQuickGump gump, string dir)
    {
        var mode = typeof(InputMode).GetProperty(nameof(InputMode.Current));
        InputKind before = InputMode.Current;
        GUO.Renderer.CleanShots.Set(false);
        mode.SetValue(null, InputKind.Gamepad);
        try
        {
            var target = Field<HSliderBar>(gump, "_glint");
            for (int i = 0; i < 40 && PadGumpNav.FocusedIn(gump) != target; i++)
            {
                PadGumpNav.HandleButton(JoyButton.DpadDown, true);
                await InputProbe.Wait(host, 2);
            }
            await InputProbe.Wait(host, 30);
            using Image shot = await Grab(host);
            shot.SavePng(Path.Combine(dir, "panel.png"));
            GD.Print($"[water sprint] panel {gump.X},{gump.Y} {gump.Width}x{gump.Height} in {shot.GetWidth()}x{shot.GetHeight()} padFocus={PadGumpNav.FocusedIn(gump) == target}");
        }
        finally
        {
            mode.SetValue(null, before);
            GUO.Renderer.CleanShots.Set(true);
        }
    }

    private static T Field<T>(object o, string name) =>
        (T)o.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(o);

    private static async System.Threading.Tasks.Task<byte[]> Settled(Node host, int frames)
    {
        await InputProbe.Wait(host, frames);
        using Image shot = await Grab(host);
        shot.Convert(Image.Format.Rgb8);
        return shot.GetData();
    }

    private static bool Differs(byte[] a, byte[] b, int pixel)
    {
        int i = pixel * 3;
        return Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > 6;
    }

    private static int Changed(byte[] a, byte[] b, bool[] mask)
    {
        int n = 0;
        for (int i = 0; i < mask.Length; i++)
            if (mask[i] && Differs(a, b, i)) n++;
        return n;
    }

    /// <summary>
    /// Sorted frame times (ms) with vsync off and no frame limit; both restored after.
    /// <paramref name="gpu"/> gets the sorted GPU time of every viewport (the world target
    /// where the water is drawn among them), which says what a shader change costs.
    /// </summary>
    private static async System.Threading.Tasks.Task<List<double>> FrameTimes(Node host, Game.World world, int frames, List<double> gpu)
    {
        var viewports = new List<Rid> { host.GetTree().Root.GetViewportRid() };
        foreach (Node node in host.GetTree().Root.FindChildren("*", "SubViewport", true, false))
            viewports.Add(((SubViewport)node).GetViewportRid());
        var vsync = DisplayServer.WindowGetVsyncMode();
        int cap = Engine.MaxFps;
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = 0;
        foreach (Rid v in viewports) RenderingServer.ViewportSetMeasureRenderTime(v, true);
        var t = new List<double>(frames);
        try
        {
            await InputProbe.Wait(host, 30);
            ulong last = Godot.Time.GetTicksUsec();
            for (int i = 0; i < frames; i++)
            {
                PinLight(world);
                await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame);
                ulong now = Godot.Time.GetTicksUsec();
                t.Add((now - last) / 1000.0);
                last = now;
                double sum = 0;
                foreach (Rid v in viewports) sum += RenderingServer.ViewportGetMeasuredRenderTimeGpu(v);
                if (sum > 0) gpu.Add(sum);
            }
        }
        finally
        {
            DisplayServer.WindowSetVsyncMode(vsync);
            Engine.MaxFps = cap;
            foreach (Rid v in viewports) RenderingServer.ViewportSetMeasureRenderTime(v, false);
        }
        gpu.Sort();
        t.Sort();
        return t;
    }

    private static double Percentile(List<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * p))];

    /// <summary>
    /// Steps the camera a cell at a time along GUO_WSS_PAN_DIR ("dx dy", default "1 0") from the first
    /// spot and compares each frame with the one before, moved by the step's screen offset: with the
    /// water clock frozen the world should only slide. Pixels that changed are counted per step, with
    /// whether the water mask or the ripple window re-centred on it; frames go to pan/ at half size.
    /// </summary>
    private static async System.Threading.Tasks.Task<bool> Pan(Node host, Game.World world, string dir)
    {
        (string Name, int X, int Y, int Z) s = default;
        foreach (var first in Spots()) { s = first; break; }
        string[] d = Env("GUO_WSS_PAN_DIR", "1 0").Split(' ');
        int dx = int.Parse(d[0]), dy = int.Parse(d[1]);
        int steps = EnvInt("GUO_WSS_PAN_STEPS", 40);
        string frames = Path.Combine(dir, "pan");
        Directory.CreateDirectory(frames);
        if (!await GoTo(host, world, s.X, s.Y, s.Z, 240)) return false;
        using var csv = new StreamWriter(Path.Combine(dir, "pan.csv"));
        csv.WriteLine("step,x,y,maskRebuilds,maskMs,rippleOriginX,rippleOriginY,changedPixels,changedShare,maxBlock,recentred");
        Image before = null;
        int lastRebuilds = WaterRender.MaskStats.Rebuilds, lastOx = WaterRender.Ripples.OriginX, lastOy = WaterRender.Ripples.OriginY;
        // One cell along X is (+22, +22) on screen, along Y (-22, +22), times the zoom the view draws at.
        float scale = 1f / (Client.Game.GetScene<Game.Scenes.GameScene>()?.Camera?.Zoom ?? 1f);
        int sx = (int)MathF.Round((dx - dy) * 22 * scale), sy = (int)MathF.Round((dx + dy) * 22 * scale);
        long worst = 0; int worstStep = -1;
        for (int i = 0; i <= steps; i++)
        {
            if (i > 0 && !await GoTo(host, world, s.X + dx * i, s.Y + dy * i, s.Z, EnvInt("GUO_WSS_PAN_SETTLE", 45))) { GD.PrintErr($"[water sprint] pan step {i} did not arrive"); break; }
            Image now = await Grab(host);
            var (ms, rebuilds) = WaterRender.MaskStats;
            var r = WaterRender.Ripples;
            long changed = 0; int maxBlock = 0; long total = 0;
            if (before != null) Compare(before, now, sx, sy, out changed, out total, out maxBlock);
            bool recentred = rebuilds != lastRebuilds || r.OriginX != lastOx || r.OriginY != lastOy;
            csv.WriteLine($"{i},{world.Player.X},{world.Player.Y},{rebuilds},{ms:F2},{r.OriginX},{r.OriginY},{changed},{(total > 0 ? (double)changed / total : 0):F5},{maxBlock},{(recentred ? 1 : 0)}");
            if (changed > worst) { worst = changed; worstStep = i; }
            lastRebuilds = rebuilds; lastOx = r.OriginX; lastOy = r.OriginY;
            using (Image half = (Image)now.Duplicate())
            {
                half.Resize(now.GetWidth() / 2, now.GetHeight() / 2, Image.Interpolation.Nearest);
                half.SavePng(Path.Combine(frames, $"pan-{i:D3}.png"));
            }
            before?.Dispose();
            before = now;
        }
        before?.Dispose();
        GD.Print($"[water sprint] pan {s.Name} dir {dx},{dy} steps {steps}: worst step {worstStep} changed {worst} px");
        return true;
    }

    /// <summary>
    /// Counts the pixels of <paramref name="now"/> that differ from <paramref name="before"/> moved by
    /// the camera step (the world slid by -sx, -sy), over the part both frames hold, away from the
    /// centre where the player's own sprite stands. maxBlock is the most changed pixels in one
    /// 32 x 32 block: a pop is local, an animation is everywhere.
    /// </summary>
    /// <summary>
    /// Frame times along the pan's route with nothing captured: at each step the camera settles,
    /// then GUO_WSS_BENCH_FRAMES frames are timed with vsync off. Writes bench.csv (one row a step)
    /// and prints the median and p95 over all timed frames. Run it once a style (GUO_WSS_STYLE)
    /// on the same build to compare; the water clock is left running unless GUO_WSS_FREEZE=1.
    /// </summary>
    private static async System.Threading.Tasks.Task<bool> Bench(Node host, Game.World world, string dir)
    {
        (string Name, int X, int Y, int Z) s = default;
        foreach (var first in Spots()) { s = first; break; }
        string[] d = Env("GUO_WSS_PAN_DIR", "1 0").Split(' ');
        int dx = int.Parse(d[0]), dy = int.Parse(d[1]);
        int steps = EnvInt("GUO_WSS_PAN_STEPS", 24), frames = EnvInt("GUO_WSS_BENCH_FRAMES", 90);
        if (!await GoTo(host, world, s.X, s.Y, s.Z, 240)) return false;
        var vsync = DisplayServer.WindowGetVsyncMode();
        int cap = Engine.MaxFps;
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = 0;
        var all = new List<double>();
        try
        {
            using var csv = new StreamWriter(Path.Combine(dir, "bench.csv"));
            csv.WriteLine("step,x,y,frames,medianMs,p95Ms,maxMs,maskMs");
            for (int i = 0; i <= steps; i++)
            {
                if (i > 0 && !await GoTo(host, world, s.X + dx * i, s.Y + dy * i, s.Z, 30)) break;
                var t = new List<double>(frames);
                ulong last = Godot.Time.GetTicksUsec();
                for (int f = 0; f < frames; f++)
                {
                    PinLight(world);
                    await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame);
                    ulong now = Godot.Time.GetTicksUsec();
                    t.Add((now - last) / 1000.0);
                    last = now;
                }
                all.AddRange(t);
                t.Sort();
                csv.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{i},{world.Player.X},{world.Player.Y},{t.Count},{t[t.Count / 2]:F3},{t[(int)(t.Count * 0.95)]:F3},{t[^1]:F3},{WaterRender.MaskStats.Ms:F2}"));
            }
        }
        finally
        {
            DisplayServer.WindowSetVsyncMode(vsync);
            Engine.MaxFps = cap;
        }
        if (all.Count == 0) return false;
        all.Sort();
        GD.Print(string.Create(CultureInfo.InvariantCulture, $"[water sprint] bench {s.Name} style={Env("GUO_WSS_STYLE", "default")} frames={all.Count} median={all[all.Count / 2]:F3} ms p95={all[(int)(all.Count * 0.95)]:F3} ms max={all[^1]:F3} ms"));
        return true;
    }

    private static void Compare(Image before, Image now, int sx, int sy, out long changed, out long total, out int maxBlock)
    {
        int w = now.GetWidth(), h = now.GetHeight();
        byte[] a = before.GetData(), b = now.GetData();
        int bpp = a.Length / (w * h);
        int cx = w / 2, cy = h / 2;
        var blocks = new int[(w / 32 + 1) * (h / 32 + 1)];
        changed = 0; total = 0;
        for (int y = Math.Max(0, -sy); y < Math.Min(h, h - sy); y += 1)
        {
            for (int x = Math.Max(0, -sx); x < Math.Min(w, w - sx); x += 1)
            {
                if (Math.Abs(x - cx) < 140 && Math.Abs(y - cy) < 200) continue;
                int i = (y * w + x) * bpp, j = ((y + sy) * w + x + sx) * bpp;
                int diff = Math.Abs(b[i] - a[j]) + Math.Abs(b[i + 1] - a[j + 1]) + Math.Abs(b[i + 2] - a[j + 2]);
                total++;
                if (diff > 24)
                {
                    changed++;
                    blocks[(y / 32) * (w / 32 + 1) + x / 32]++;
                }
            }
        }
        maxBlock = 0;
        foreach (int n in blocks) if (n > maxBlock) maxBlock = n;
    }
}
