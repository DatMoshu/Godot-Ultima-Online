// SPDX-License-Identifier: BSD-2-Clause

// Compiled into GUO, and into the out-of-tree ClassicUO build (with
// PERF_DUMP_CUO defined, through tools\render_dump\inject.targets), as
// PerfDump is: both clients photograph the same spot the same way, with their
// own screenshot code, and nothing types into either window. sources\ is never
// edited.

#if PERF_DUMP_CUO
using ClassicUO.Configuration;
using ClassicUO.Game;
using ClassicUO.Game.Data;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using ClassicUO.Game.Scenes;
using ClassicUO.Game.UI.Gumps;
using ClientRoot = ClassicUO.Client;
using Env = ClassicUO.CUOEnviroment;
#else
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Gumps;
using ClientRoot = GUO.Client;
using Env = GUO.CUOEnviroment;
#endif

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

#if PERF_DUMP_CUO
namespace ClassicUO.PerfDumpInjected;
#else
namespace GUO.Host;
#endif

/// <summary>
/// Visual A/B (B7): stand in one spot, do a few scripted things, and save the
/// client's own screenshot after each, so ClassicUO and GUO (with any renderer
/// flags) can be laid side by side.
/// </summary>
/// <remarks>
/// Off unless GUO_SHOT_DUMP is set to "DIR;LABEL;X;Y;Z;ZOOM;STEPS" (Z may be
/// empty). Once in the world, on the game loop: [go X Y Z, the zoom, a wait
/// for the fade-in after the jump, then STEPS, separated by '|':
/// <list type="bullet">
/// <item>shot:NAME -- the client's own screenshot (TakeScreenshot), moved to DIR\LABEL\VARIANT_NAME.png</item>
/// <item>anim:GROUP -- the player loops animation group GROUP (0x6E-style, client-side)</item>
/// <item>wait:MS</item>
/// <item>say:TEXT -- said as the player would (a shard command with '['); {x}, {y}, {z}, {x+2},
/// {y-1}, ... become the player's position</item>
/// <item>set:PROPERTY=VALUE -- a profile property (DrawRoofs=false, ...), put back as it was
/// before the run ends, so a saved profile never keeps it</item>
/// <item>door[:X,Y] -- double-click the nearest door item within 6 tiles of the player (or within 2 of X,Y)</item>
/// <item>find:X,Y -- only note the doors within 2 tiles of X,Y</item>
/// <item>land:X,Y -- note the land tile there: graphic, z, stretched, texmap, and in GUO the
/// UVs its chunk mesh holds against the texmap's own</item>
/// <item>hide -- hide every gump but the game window, for this run only (nothing is closed or saved)</item>
/// <item>walk:DIRECTION[:run] -- one step (North, Right, East, Down, South, Left, West, Up); the
/// next step follows 120 ms on, so a shot right after it lands mid-step</item>
/// <item>mark[:fixture], surface:NAME[:ARG], surfaces:NAME, give:TYPE, use, place:TYPE,X,Y,Z, sweep, note:TEXT -- GUO Debug builds only: the content
/// review's fixtures (ReviewFixtures; tools/content_review/README.md)</item>
/// <item>goto:X,Y,Z -- the client's pathfinder walks the player to within a tile of X,Y,Z; the
/// next step follows once it stops (60 s at most). A player without [go reaches a place this way</item>
/// </list>
/// VARIANT is "cuo" or "guo", or GUO_SHOT_VARIANT when set (guo-array, ...).
/// DIR\LABEL\VARIANT.done is written last, with a line per step.
/// </remarks>
internal static class ShotDump
{
#if PERF_DUMP_CUO
    private const string ClientName = "cuo";
#else
    private const string ClientName = "guo";
#endif

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static string[] _args;
    private static Timer _timer;
    private static object _attached;
    private static Queue<string> _steps;
    private static readonly List<string> _log = new();
    private static string _variant, _dir;
    private static long _fadeStart = -1;
    private static readonly List<(PropertyInfo, object)> _restore = new();

    [ModuleInitializer]
    internal static void Start()
    {
        string spec = Environment.GetEnvironmentVariable("GUO_SHOT_DUMP");
        if (string.IsNullOrWhiteSpace(spec))
        {
            return;
        }

        _args = spec.Split(';', 7);
        if (_args.Length < 7)
        {
            Console.WriteLine("[shot_dump] GUO_SHOT_DUMP wants DIR;LABEL;X;Y;Z;ZOOM;STEPS");
            return;
        }

        string v = Environment.GetEnvironmentVariable("GUO_SHOT_VARIANT");
        _variant = string.IsNullOrWhiteSpace(v) ? ClientName : v;
        _dir = Path.Combine(_args[0], _args[1]);
        _steps = new Queue<string>(_args[6].Split('|', StringSplitOptions.RemoveEmptyEntries));
        _timer = new Timer(_ => Attach(), null, 1000, 1000);
    }

    private static void Attach()
    {
        try
        {
            if (ClientRoot.Game?.Scene is not GameScene scene || Field(scene, "_world") is not World world
                || ReferenceEquals(world, _attached) || world.Player == null)
            {
                return;
            }

            // As PerfDump: onto the game loop a few seconds on, once.
            _attached = world;
            _timer.Dispose();
            _timer = null;
            ClientRoot.Game.EnqueueAction(3000, Go);
            Console.WriteLine($"[shot_dump] {_variant}: in the world; starting in 3 s");
        }
        catch (Exception e)
        {
            Console.WriteLine($"[shot_dump] attach failed: {e.Message}");
        }
    }

    private static World World => _attached as World;

    private static void Go()
    {
        float zoom = float.Parse(_args[5], CultureInfo.InvariantCulture);
        var camera = ClientRoot.Game.Scene.Camera;
        if (zoom > 0)
        {
            camera.Zoom = Math.Clamp(zoom, camera.ZoomMin, camera.ZoomMax);
        }

        string go = $"[go {_args[2]} {_args[3]}" + (string.IsNullOrWhiteSpace(_args[4]) ? "" : $" {_args[4]}");
        GameActions.Say(go);
        Note($"{go}, zoom {camera.Zoom:F2}");
        ClientRoot.Game.EnqueueAction(3000, WaitForFade);
    }

    // After a jump everything in view fades in; a shot mid-fade shows the fade.
    private static void WaitForFade()
    {
        long now = Environment.TickCount64;
        if (_fadeStart < 0)
        {
            _fadeStart = now;
        }

        int fading = Field(ClientRoot.Game.Scene, "_renderLists") is object lists
                     && Field(lists, "_transparentObjects") is System.Collections.ICollection c ? c.Count : -1;
        if (fading <= 20 || now - _fadeStart >= 30_000)
        {
            Note($"{fading} fading after {now - _fadeStart} ms");
            ClientRoot.Game.EnqueueAction(1000, Next);
            return;
        }

        ClientRoot.Game.EnqueueAction(500, WaitForFade);
    }

    private static void Next()
    {
        if (_steps.Count == 0)
        {
            for (int i = _restore.Count - 1; i >= 0; i--)
            {
                _restore[i].Item1.SetValue(ProfileManager.CurrentProfile, _restore[i].Item2);
            }
#if !PERF_DUMP_CUO
            GUO.Renderer.SpeedMode.Shadows.SunShadowProjection.CaptureMinuteOverride = null;
            GameScene.CaptureAmbientLevelOverride = null;
#endif

            Directory.CreateDirectory(_dir);
            File.WriteAllLines(Path.Combine(_dir, _variant + ".done"), _log);
            Console.WriteLine($"[shot_dump] {_variant}: done");
            return;
        }

        string step = _steps.Dequeue();
        uint delay = 300;
        try
        {
            int colon = step.IndexOf(':');
            string verb = colon < 0 ? step : step.Substring(0, colon);
            string arg = colon < 0 ? "" : step.Substring(colon + 1);
            switch (verb)
            {
                case "shot":
                    Shot(arg);
                    // Screenshot names carry the second; the next one must not share it.
                    delay = 1200;
                    break;
                case "wait":
                    delay = uint.Parse(arg, CultureInfo.InvariantCulture);
                    Note($"wait {arg} ms");
                    break;
                case "say":
                    arg = Placeholders(arg);
                    GameActions.Say(arg);
                    Note($"said {arg}");
                    delay = 1500;
                    break;
                case "cmd":
                    {
                        // A client command exactly as chat runs it ("-labs fog on": Execute(tt[0], tt)).
                        string[] tt = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (tt.Length != 0) World.CommandManager.Execute(tt[0], tt);
                        Note($"command {arg}");
                    }
                    break;
                case "set":
                    Set(arg);
                    break;
                case "door":
                    Door(arg, true);
                    // The door's own open/close animation is a couple of frames.
                    delay = 1500;
                    break;
                case "find":
                    Door(arg, false);
                    break;
                case "land":
                    LandAt(arg);
                    break;
                case "hide":
                    Hide();
                    break;
                case "walk":
                    Walk(arg);
                    delay = 120;
                    break;
#if !PERF_DUMP_CUO
                case "sun":
                    GUO.Renderer.SpeedMode.Shadows.SunShadowProjection.CaptureMinuteOverride =
                        arg == "clear" ? null : float.Parse(arg, CultureInfo.InvariantCulture);
                    Note($"sun {arg}");
                    break;
                case "cycle":
                    RunMovieCycle(int.Parse(arg, CultureInfo.InvariantCulture));
                    return;
                case "equiptorch":
                    EquipTorch();
                    break;
                case "unequiptorch":
                    UnequipTorch();
                    break;
                case "toggledoor":
                    {
                        var p = World.Player;
                        var statics = Client.Game.UO.FileManager.TileData.StaticData;
                        int toggled = 0;
                        foreach (var item in World.Items.Values)
                        {
                            if (p != null && item != null && !item.IsDestroyed && item.OnGround && !item.IsMulti
                                && item.Graphic < statics.Length && statics[item.Graphic].IsDoor
                                && Math.Abs(item.X - p.X) <= 3 && Math.Abs(item.Y - p.Y) <= 3)
                            {
                                GameActions.DoubleClick(World, item.Serial);
                                toggled++;
                            }
                        }
                        Note($"toggledoor: {toggled}");
                        break;
                    }
                case "openpack":
                    {
                        var bp = World.Player?.FindItemByLayer(GUO.Game.Data.Layer.Backpack);
                        if (bp != null) GameActions.DoubleClick(World, bp.Serial);
                        Note($"openpack: {(bp != null ? $"0x{bp.Serial:X}" : "none")}");
                        break;
                    }
                case "tour":
                    RunMovieTour(arg);
                    return;
                case "spawnnpc":
                    SpawnNpc(arg);
                    break;
                case "dynlights":
                    RunMovieDynLights(int.Parse(arg, CultureInfo.InvariantCulture));
                    return;
                case "spells":
                    RunMovieSpells(int.Parse(arg, CultureInfo.InvariantCulture));
                    return;
#if GUO_LABS
                case "sparks":
                    RunMovieSparks(int.Parse(arg, CultureInfo.InvariantCulture));
                    return;
                case "volumetrics":
                    RunMovieVolumetrics(int.Parse(arg, CultureInfo.InvariantCulture));
                    return;
#endif
                // The content review's fixtures (tools/content_review; ReviewFixtures). Debug builds only.
#if DEBUG
                case "mark":
                    Note(ReviewFixtures.Mark(World));
                    if (arg == "fixture")
                    {
                        ReviewFixtures.Begin(World, QueueReviewAction, response => FinishReviewStep("mark", response, 300));
                        return;
                    }
                    break;
                case "note":
                    Note(arg);
                    delay = 1;
                    break;
                case "surface":
                    Note(ReviewFixtures.Open(World, arg));
                    delay = 900;
                    break;
                case "surfaces":
                    Note(ReviewFixtures.Dump(World, Path.Combine(_dir, $"{_variant}_{arg}.surfaces.json")));
                    break;
                case "give":
                case "place":
                    ReviewFixtures.Create(World, verb, Placeholders(arg), QueueReviewAction,
                        response => FinishReviewStep(verb, response, 500));
                    return;
                case "use":
                    Note(ReviewFixtures.Use(World));
                    delay = 1500;
                    break;
                case "sweep":
                    ReviewFixtures.Sweep(World, QueueReviewAction, response => FinishReviewStep("sweep", response, 500));
                    return;
#endif
#endif
                case "goto":
                    {
                        string[] xyz = arg.Split(',');
                        int gx = int.Parse(xyz[0], CultureInfo.InvariantCulture);
                        int gy = int.Parse(xyz[1], CultureInfo.InvariantCulture);
                        int gz = xyz.Length > 2 ? int.Parse(xyz[2], CultureInfo.InvariantCulture) : World.Player.Z;
                        var p = World.Player;
                        bool ok = p.Pathfinder.WalkTo(gx, gy, gz, 1);
                        Note($"goto {gx},{gy},{gz} from {p.X},{p.Y},{p.Z}: {(ok ? "walking" : "no path")}");
                        if (ok)
                        {
                            long until = Environment.TickCount64 + 60_000;
                            ClientRoot.Game.EnqueueAction(500, () => Arrive(until));
                            return;
                        }
                    }
                    break;
                case "anim":
                    {
                        // The player plays animation group GROUP on a loop, as a
                        // server's 0x6E would ask: a look at a body's actions
                        // (an attack) without a fight. Client-side only.
                        byte group = byte.Parse(arg, CultureInfo.InvariantCulture);
                        World.Player.SetAnimation(group, 2, 0, 20, true, true, true);
                        Note($"anim {group}");
                    }
                    break;
                default:
                    Note($"unknown step {step}");
                    break;
            }
        }
        catch (Exception e)
        {
            Note($"{step} failed: {e.Message}");
        }

        ClientRoot.Game.EnqueueAction(delay, Next);
    }

#if DEBUG && !PERF_DUMP_CUO
    private static void QueueReviewAction(uint delay, Action action) => ClientRoot.Game.EnqueueAction(delay, action);

    private static void FinishReviewStep(string verb, string response, uint delay)
    {
        Note($"{verb}: {response}");
        QueueReviewAction(delay, Next);
    }
#endif

    private static void Shot(string name)
    {
        string folder = Path.Combine(Env.ExecutablePath, "Data", "Client", "Screenshots");
        DateTime before = DateTime.Now.AddSeconds(-1);
        ClientRoot.Game.GetType().GetMethod("TakeScreenshot", Any)!.Invoke(ClientRoot.Game, null);
        FileInfo shot = new DirectoryInfo(folder).GetFiles("screenshot_*.png")
            .Where(f => f.LastWriteTime >= before).OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
        if (shot == null)
        {
            Note($"shot {name}: no screenshot appeared in {folder}");
            return;
        }

        Directory.CreateDirectory(_dir);
        string target = Path.Combine(_dir, $"{_variant}_{name}.png");
        File.Copy(shot.FullName, target, true);
        shot.Delete();
        var p = World?.Player;
        Note($"shot {name} at {p?.X},{p?.Y},{p?.Z}");
    }

    private static void Set(string assignment)
    {
        int eq = assignment.IndexOf('=');
        string name = assignment.Substring(0, eq);
        string value = assignment.Substring(eq + 1);
        PropertyInfo prop = typeof(Profile).GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
        _restore.Add((prop, prop!.GetValue(ProfileManager.CurrentProfile)));
        // Enum fields (UoPlusFlags) take names, comma lists or integers; Enum.Parse reads all three.
        object parsed = prop.PropertyType.IsEnum
            ? Enum.Parse(prop.PropertyType, value, ignoreCase: true)
            : Convert.ChangeType(value, prop.PropertyType, CultureInfo.InvariantCulture);
        prop.SetValue(ProfileManager.CurrentProfile, parsed);
        Note($"profile {name} = {value}");
    }

    private static void Door(string at, bool click)
    {
        var player = World.Player;
        int x = player.X, y = player.Y, range = 6;
        if (!string.IsNullOrEmpty(at))
        {
            string[] xy = at.Split(',');
            x = int.Parse(xy[0], CultureInfo.InvariantCulture);
            y = int.Parse(xy[1], CultureInfo.InvariantCulture);
            range = 2;
        }

        Item best = null;
        int bestDistance = int.MaxValue;
        foreach (Item item in World.Items.Values)
        {
            if (!item.OnGround || !item.ItemData.IsDoor)
            {
                continue;
            }

            int d = Math.Max(Math.Abs(item.X - x), Math.Abs(item.Y - y));
            if (d <= range && d < bestDistance)
            {
                best = item;
                bestDistance = d;
            }
        }

        if (best == null)
        {
            Note($"door: none within {range} tiles of {x},{y}");
            return;
        }

        if (click)
        {
            GameActions.DoubleClick(World, best.Serial);
        }

        Note($"door 0x{best.Graphic:X4} at {best.X},{best.Y},{best.Z} {(click ? "double-clicked" : "found")}");
    }

    private static void LandAt(string at)
    {
        string[] xy = at.Split(',');
        int x = int.Parse(xy[0], CultureInfo.InvariantCulture), y = int.Parse(xy[1], CultureInfo.InvariantCulture);
        Land land = null;
        for (GameObject o = World.Map.GetTile(x, y, false); o != null; o = o.TNext)
        {
            if (o is Land l)
            {
                land = l;
                break;
            }
        }

        if (land == null)
        {
            Note($"land {x},{y}: none loaded");
            return;
        }

        ushort tex = land.TileData.TexID;
        ref readonly var texmap = ref ClientRoot.Game.UO.Texmaps.GetTexmap(tex);
        string line = $"land {x},{y} at screen {land.RealScreenPosition.X},{land.RealScreenPosition.Y}: 0x{land.Graphic:X4} z {land.Z} stretched {land.IsStretched} texmap 0x{tex:X4} "
                      + $"uv {texmap.UV.X},{texmap.UV.Y},{texmap.UV.Width},{texmap.UV.Height} "
                      + $"avgz {land.AverageZ} minz {land.MinZ} yoff {land.YOffsets.Top},{land.YOffsets.Right},{land.YOffsets.Bottom},{land.YOffsets.Left} "
                      + $"n {N(land.NormalTop)} {N(land.NormalRight)} {N(land.NormalBottom)} {N(land.NormalLeft)}";
#if !PERF_DUMP_CUO
        var chunk = World.Map.GetChunk(x, y, false);
        int i = land.MeshSpriteIndex;
        if (chunk != null && land.InChunkMesh && i >= 0 && i < chunk.Mesh.Land.Count)
        {
            var q = chunk.Mesh.Land.Vertices[i];
            var t = chunk.Mesh.Land.Textures[i];
            line += $"; mesh #{i} tex {(ReferenceEquals(t, texmap.Texture) ? "same" : "OTHER")} {t?.GetWidth()}x{t?.GetHeight()} "
                    + $"uv0 {q.TextureCoordinate0.X * t?.GetWidth():F1},{q.TextureCoordinate0.Y * t?.GetHeight():F1} "
                    + $"uv3 {q.TextureCoordinate3.X * t?.GetWidth():F1},{q.TextureCoordinate3.Y * t?.GetHeight():F1}";
            if (!land.IsStretched && t != null)
            {
                ref readonly var art = ref ClientRoot.Game.UO.Arts.GetLand(land.Graphic);
                int cx = (int)(q.TextureCoordinate0.X * t.GetWidth()) + 22, cy = (int)(q.TextureCoordinate0.Y * t.GetHeight()) + 22;
                var gpu = t.GetImage()?.GetPixel(cx, cy);
                var cpu = TextureAtlasPage(t)?.GetPixel(cx, cy);
                line += $"; art {(ReferenceEquals(art.Texture, t) ? "same" : "OTHER")} uv {art.UV.X},{art.UV.Y}"
                        + $"; gpu {gpu?.ToHtml(false)} cpu {cpu?.ToHtml(false)}";
            }
        }
        else
        {
            line += $"; not in a mesh (index {i}, in mesh {land.InChunkMesh})";
        }
#endif
        Note(line);
    }

#if !PERF_DUMP_CUO
    private static Godot.Image TextureAtlasPage(Godot.Texture2D t) =>
        GUO.Renderer.TextureAtlas.TryGetPage(t, out Godot.Image page, out _) ? page : null;
#endif

    private static string N(object v) => v.ToString()?.Replace(" ", "");

    private static string Placeholders(string text)
    {
        var p = World.Player;
        return System.Text.RegularExpressions.Regex.Replace(text, @"\{([xyz])([+-]\d+)?\}", m =>
        {
            int v = m.Groups[1].Value switch { "x" => p.X, "y" => p.Y, _ => p.Z };
            if (m.Groups[2].Success)
            {
                v += int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            }

            return v.ToString(CultureInfo.InvariantCulture);
        });
    }

    private static void Hide()
    {
        int hidden = 0;
        foreach (Gump gump in UIManager.Gumps)
        {
            if (gump is not WorldViewportGump && gump.IsVisible)
            {
                gump.IsVisible = false;
                hidden++;
            }
        }

        if (UIManager.SystemChat != null) UIManager.SystemChat.IsVisible = false;
        Note($"hid {hidden} gumps");
    }

    // goto: next step once the pathfinder has stopped, or the time is up.
    private static void Arrive(long until)
    {
        var p = World.Player;
        if (p.Pathfinder.AutoWalking && Environment.TickCount64 < until)
        {
            ClientRoot.Game.EnqueueAction(500, () => Arrive(until));
            return;
        }

        Note($"goto ended at {p.X},{p.Y},{p.Z}{(p.Pathfinder.AutoWalking ? " (timed out)" : "")}");
        ClientRoot.Game.EnqueueAction(500, Next);
    }

    private static void Walk(string arg)
    {
        string[] parts = arg.Split(':');
        var direction = (Direction)Enum.Parse(typeof(Direction), parts[0], true);
        var p = World.Player;
        bool ok = p.Walk(direction, parts.Length > 1 && parts[1] == "run");
        Note($"walk {direction} from {p.X},{p.Y},{p.Z}: {(ok ? "started" : "refused")}");
    }

    private static void Note(string line)
    {
        _log.Add(line);
        Console.WriteLine($"[shot_dump] {_variant}: {line}");
    }

#if !PERF_DUMP_CUO
    private static void RunMovieCycle(int totalFrames)
    {
        var tree = (Godot.SceneTree)Godot.Engine.GetMainLoop();
        ulong startFrame = Godot.Engine.GetProcessFrames();
        ulong lastCycleFrame = startFrame;
        int step = 0;
        static float SmoothStep(float e0, float e1, float x)
        {
            float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }
        void OnFrame()
        {
            if (step < totalFrames)
            {
                lastCycleFrame = Godot.Engine.GetProcessFrames();
                float u = step / (float)Math.Max(1, totalFrames);
                float minute = (420f + u * 1440f) % 1440f;
                float hour = minute / 60f;
                float dayFactor = SmoothStep(4.5f, 9.0f, hour) * (1f - SmoothStep(15.0f, 20.5f, hour));
                GUO.Renderer.SpeedMode.Shadows.SunShadowProjection.CaptureMinuteOverride = minute;
                GameScene.CaptureAmbientLevelOverride = 0.125f + 0.875f * dayFactor;
                step++;
                return;
            }
            tree.ProcessFrame -= OnFrame;
            GUO.Renderer.SpeedMode.Shadows.SunShadowProjection.CaptureMinuteOverride = null;
            GameScene.CaptureAmbientLevelOverride = null;
            Note($"MOVIE_CLIP_RANGE start={startFrame} end={lastCycleFrame} frames={totalFrames}");
            for (int i = _restore.Count - 1; i >= 0; i--)
                _restore[i].Item1.SetValue(ProfileManager.CurrentProfile, _restore[i].Item2);
            Directory.CreateDirectory(_dir);
            File.WriteAllLines(Path.Combine(_dir, _variant + ".done"), _log);
            Console.WriteLine($"[shot_dump] {_variant}: done");
            tree.Quit(0);
        }
        tree.ProcessFrame += OnFrame;
    }

    internal static readonly System.Collections.Generic.List<GUO.Renderer.Lights.RealtimeLightField.Source> ShowcaseLights = new();

    private static void SpawnNpc(string arg)
    {
        string[] parts = arg.Split(',');
        string typeName = parts[0];
        ushort x = ushort.Parse(parts[1], CultureInfo.InvariantCulture);
        ushort y = ushort.Parse(parts[2], CultureInfo.InvariantCulture);
        short z = short.Parse(parts[3], CultureInfo.InvariantCulture);
        GameActions.Say($"[add {typeName}");
        ClientRoot.Game.EnqueueAction(450, () => World.TargetManager.Target(0, x, y, z));
        Note($"spawnnpc: {typeName} at {x},{y},{z}");
    }

    private static void RecordRdTimestamps(Godot.RenderingDevice rdev,
        System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<double>> passTimes,
        ref ulong lastStampFrame, object passLock)
    {
        if (rdev == null) return;
        uint count = rdev.GetCapturedTimestampsCount();
        if (count == 0) return;
        ulong stampFrame = rdev.GetCapturedTimestampsFrame();
        lock (passLock)
        {
            if (stampFrame == lastStampFrame) return;
            lastStampFrame = stampFrame;
            var begins = new System.Collections.Generic.Dictionary<string, ulong>();
            for (uint i = 0; i < Math.Min(count, 4096u); i++)
            {
                string name = rdev.GetCapturedTimestampName(i);
                ulong t = rdev.GetCapturedTimestampGpuTime(i);
                if (name.EndsWith(".begin", StringComparison.Ordinal))
                    begins[name[..^6]] = t;
                else if (name.EndsWith(".end", StringComparison.Ordinal) && begins.TryGetValue(name[..^4], out ulong t0) && t >= t0)
                {
                    string key = name[..^4];
                    if (!passTimes.TryGetValue(key, out var list)) passTimes[key] = list = new();
                    list.Add((t - t0) / 1_000_000.0);
                }
                else if (name.EndsWith("_begin", StringComparison.Ordinal))
                    begins[name[..^6]] = t;
                else if (name.EndsWith("_end", StringComparison.Ordinal) && begins.TryGetValue(name[..^4], out ulong t0u) && t >= t0u)
                {
                    string key = name[..^4];
                    if (!passTimes.TryGetValue(key, out var list)) passTimes[key] = list = new();
                    list.Add((t - t0u) / 1_000_000.0);
                }
            }
        }
    }

    private static string FormatGpuMs(System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<double>> passTimes, object passLock)
    {
        var gpuParts = new System.Collections.Generic.List<string>();
        lock (passLock)
        {
            foreach (var kv in passTimes)
            {
                var l = kv.Value;
                l.Sort();
                double sum = 0; foreach (double v in l) sum += v;
                double p95 = l[(int)Math.Floor(0.95 * (l.Count - 1))];
                gpuParts.Add($"{kv.Key}=mean:{sum / l.Count:F3}ms/p95:{p95:F3}ms/max:{l[^1]:F3}ms(n={l.Count})");
            }
        }
        return string.Join(" ", gpuParts);
    }

    private static void RunMovieDynLights(int totalFrames)
    {
        var tree = (Godot.SceneTree)Godot.Engine.GetMainLoop();
        var vpRid = tree.Root.GetViewportRid();
        Godot.RenderingServer.ViewportSetMeasureRenderTime(vpRid, true);
        ulong startFrame = Godot.Engine.GetProcessFrames();
        ulong lastFrame = startFrame;
        int step = 0;
        var passTimes = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<double>>();
        var passLock = new object();
        ulong lastStampFrame = ulong.MaxValue;
        GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = rdev =>
            RecordRdTimestamps(rdev, passTimes, ref lastStampFrame, passLock);

        // 7 coloured point lights (red, green, blue, amber, violet, cyan, white)
        // orbiting the Britain Bank party (1436.5, 1696.5) at distinct radii/speeds,
        // bobbing in Z (0..40), with the white light orbiting inside the bank below its roof.
        var specs = new (Godot.Color Col, float Cx, float Cy, float OrbitR, float Speed, float Phase, int ZMin, int ZMax, float ZFreq, int Radius, float Energy)[]
        {
            (new(1.00f, 0.14f, 0.10f), 1436.0f, 1697.5f, 3.0f,  1.00f, 0.0f, 2, 40, 1.3f, 6, 2.8f), // Red
            (new(0.12f, 1.00f, 0.22f), 1436.0f, 1697.5f, 4.0f, -0.80f, 0.9f, 0, 38, 1.1f, 6, 2.6f), // Green
            (new(0.15f, 0.42f, 1.00f), 1436.0f, 1697.5f, 2.4f,  1.35f, 1.8f, 4, 40, 1.6f, 6, 2.8f), // Blue
            (new(1.00f, 0.65f, 0.12f), 1436.0f, 1697.5f, 4.8f,  0.65f, 2.7f, 0, 34, 0.9f, 5, 2.5f), // Amber
            (new(0.76f, 0.22f, 1.00f), 1436.0f, 1697.5f, 3.5f, -1.15f, 3.6f, 2, 38, 1.4f, 5, 2.6f), // Violet
            (new(0.10f, 0.92f, 1.00f), 1436.0f, 1697.5f, 4.4f,  0.90f, 4.5f, 0, 36, 1.2f, 6, 2.6f), // Cyan
            (new(0.96f, 0.96f, 1.00f), 1434.0f, 1690.0f, 1.2f,  0.75f, 5.2f, 0,  6, 1.0f, 5, 2.4f), // White inside bank strictly below roof (lightZ 10..16 < roofZ 20)
        };

        void OnFrame()
        {
            if (step < totalFrames)
            {
                lastFrame = Godot.Engine.GetProcessFrames();
                double vpGpu = Godot.RenderingServer.ViewportGetMeasuredRenderTimeGpu(vpRid);
                if (vpGpu > 0) lock (passLock)
                {
                    if (!passTimes.TryGetValue("viewport_gpu", out var list)) passTimes["viewport_gpu"] = list = new();
                    list.Add(vpGpu);
                }
                float t = step / 60.0f;
                ShowcaseLights.Clear();
                foreach (var s in specs)
                {
                    float ang = t * s.Speed * 1.4f + s.Phase;
                    float wx = s.Cx + MathF.Cos(ang) * s.OrbitR;
                    float wy = s.Cy + MathF.Sin(ang) * s.OrbitR;
                    int tx = (int)MathF.Floor(wx);
                    int ty = (int)MathF.Floor(wy);
                    float zWave = 0.5f + 0.5f * MathF.Sin(t * s.ZFreq * 1.8f + s.Phase);
                    int tz = (int)MathF.Round(s.ZMin + (s.ZMax - s.ZMin) * zWave);
                    ShowcaseLights.Add(new GUO.Renderer.Lights.RealtimeLightField.Source(
                        tx, ty, tz, s.Radius, s.Col, wx - tx - 0.5f, wy - ty - 0.5f,
                        GUO.Renderer.Lights.LightCurve.C, s.Energy, null));
                }
                step++;
                return;
            }
            tree.ProcessFrame -= OnFrame;
            ShowcaseLights.Clear();
            GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = null;
            Note($"DYNLIGHTS_GPU_MS {FormatGpuMs(passTimes, passLock)}");
            Note($"MOVIE_CLIP_RANGE start={startFrame} end={lastFrame} frames={totalFrames}");
            for (int i = _restore.Count - 1; i >= 0; i--)
                _restore[i].Item1.SetValue(ProfileManager.CurrentProfile, _restore[i].Item2);
            Directory.CreateDirectory(_dir);
            File.WriteAllLines(Path.Combine(_dir, _variant + ".done"), _log);
            Console.WriteLine($"[shot_dump] {_variant}: done");
            tree.Quit(0);
        }
        tree.ProcessFrame += OnFrame;
    }

    private static void RunMovieSpells(int totalFrames)
    {
        var profile = ProfileManager.CurrentProfile;
        bool prevSpellEnabled = UoPlusOptions.Enabled(profile, UoPlusFeature.SpellLights);
        int prevSpellDensity = UoPlusOptions.Density(profile, UoPlusFeature.SpellLights);
        UoPlusOptions.Set(profile, UoPlusFeature.SpellLights, true, 100);

        var tree = (Godot.SceneTree)Godot.Engine.GetMainLoop();
        var vpRid = tree.Root.GetViewportRid();
        Godot.RenderingServer.ViewportSetMeasureRenderTime(vpRid, true);
        ulong startFrame = Godot.Engine.GetProcessFrames();
        ulong lastFrame = startFrame;
        int step = 0, nextCastStep = 10;
        var rng = new Random(42);
        var passTimes = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<double>>();
        var passLock = new object();
        ulong lastStampFrame = ulong.MaxValue;
        GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = rdev =>
            RecordRdTimestamps(rdev, passTimes, ref lastStampFrame, passLock);

        void OnFrame()
        {
            if (step < totalFrames)
            {
                lastFrame = Godot.Engine.GetProcessFrames();
                double vpGpu = Godot.RenderingServer.ViewportGetMeasuredRenderTimeGpu(vpRid);
                if (vpGpu > 0) lock (passLock)
                {
                    if (!passTimes.TryGetValue("viewport_gpu", out var list)) passTimes["viewport_gpu"] = list = new();
                    list.Add(vpGpu);
                }
                if (step >= nextCastStep && World != null)
                {
                    int kind = rng.Next(6);
                    ushort tx = (ushort)rng.Next(1429, 1442);
                    ushort ty = (ushort)rng.Next(1694, 1702);
                    sbyte tz = 2;
                    ushort sx = (ushort)Math.Clamp(tx + rng.Next(-6, 7), 1424, 1446);
                    ushort sy = (ushort)Math.Clamp(ty + rng.Next(-5, 6), 1692, 1705);
                    switch (kind)
                    {
                        case 0: // Fireball
                            World.SpawnEffect(GraphicEffectType.Moving, 0, 0, 0x36D4, 0,
                                sx, sy, 14, tx, ty, tz, 6, 0, true, true, false, GraphicEffectBlendMode.Normal);
                            break;
                        case 1: // Energy Bolt
                            World.SpawnEffect(GraphicEffectType.Moving, 0, 0, 0x379F, 0,
                                sx, sy, 14, tx, ty, tz, 7, 0, true, false, false, GraphicEffectBlendMode.Normal);
                            break;
                        case 2: // Lightning
                            World.SpawnEffect(GraphicEffectType.Lightning, 0, 0, 0, 0,
                                tx, ty, tz, tx, ty, tz, 0, 12, true, false, false, GraphicEffectBlendMode.Normal);
                            break;
                        case 3: // Flamestrike
                            World.SpawnEffect(GraphicEffectType.FixedXYZ, 0, 0, 0x3709, 0,
                                tx, ty, tz, tx, ty, tz, 10, 30, true, false, false, GraphicEffectBlendMode.Normal);
                            break;
                        case 4: // Heal sparkles
                            World.SpawnEffect(GraphicEffectType.FixedXYZ, 0, 0, 0x376A, 0,
                                tx, ty, tz, tx, ty, tz, 10, 24, true, false, false, GraphicEffectBlendMode.Normal);
                            break;
                        case 5: // Explosion
                            World.SpawnEffect(GraphicEffectType.FixedXYZ, 0, 0, 0x36BD, 0,
                                tx, ty, tz, tx, ty, tz, 10, 18, true, false, false, GraphicEffectBlendMode.Normal);
                            break;
                    }
                    nextCastStep = step + rng.Next(32, 68);
                }
                step++;
                return;
            }
            tree.ProcessFrame -= OnFrame;
            GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = null;
            UoPlusOptions.Set(profile, UoPlusFeature.SpellLights, prevSpellEnabled, prevSpellDensity);
            Note($"SPELLS_GPU_MS {FormatGpuMs(passTimes, passLock)}");
            Note($"MOVIE_CLIP_RANGE start={startFrame} end={lastFrame} frames={totalFrames}");
            for (int i = _restore.Count - 1; i >= 0; i--)
                _restore[i].Item1.SetValue(ProfileManager.CurrentProfile, _restore[i].Item2);
            Directory.CreateDirectory(_dir);
            File.WriteAllLines(Path.Combine(_dir, _variant + ".done"), _log);
            Console.WriteLine($"[shot_dump] {_variant}: done");
            tree.Quit(0);
        }
        tree.ProcessFrame += OnFrame;
    }

#if GUO_LABS
    private static void RunMovieSparks(int totalFrames)
    {
        var tree = (Godot.SceneTree)Godot.Engine.GetMainLoop();
        var vpRid = tree.Root.GetViewportRid();
        Godot.RenderingServer.ViewportSetMeasureRenderTime(vpRid, true);
        GUO.Labs.Sparks.SparksLab.Reset();
        GUO.Labs.Sparks.SparksLab.Active = true;
        ulong startFrame = Godot.Engine.GetProcessFrames();
        ulong lastFrame = startFrame;
        int step = 0;
        var passTimes = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<double>>();
        var passLock = new object();
        ulong lastStampFrame = ulong.MaxValue;
        GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = rdev =>
            RecordRdTimestamps(rdev, passTimes, ref lastStampFrame, passLock);

        void OnFrame()
        {
            if (step < totalFrames)
            {
                lastFrame = Godot.Engine.GetProcessFrames();
                double vpGpu = Godot.RenderingServer.ViewportGetMeasuredRenderTimeGpu(vpRid);
                if (vpGpu > 0) lock (passLock)
                {
                    if (!passTimes.TryGetValue("viewport_gpu", out var list)) passTimes["viewport_gpu"] = list = new();
                    list.Add(vpGpu);
                }

                if (step % 65 == 6)
                {
                    // Burst aimed at Britain Bank south stone wall (y ~ 1693)
                    GUO.Labs.Sparks.SparksLab.SpawnBurst(
                        new Godot.Vector3(1434.5f, 1696.0f, 8.0f),
                        new Godot.Vector3(0.4f, -6.8f, 11.0f),
                        28, 2.6f, 1000 + step);
                    // Burst aimed at left plaza stone wall (x ~ 1431)
                    GUO.Labs.Sparks.SparksLab.SpawnBurst(
                        new Godot.Vector3(1434.5f, 1697.0f, 8.0f),
                        new Godot.Vector3(-6.8f, 0.2f, 10.5f),
                        24, 2.4f, 2000 + step);
                }
                if (step % 65 == 34)
                {
                    // Fountain burst over plaza floor
                    GUO.Labs.Sparks.SparksLab.SpawnBurst(
                        new Godot.Vector3(1435.5f, 1697.5f, 4.0f),
                        new Godot.Vector3(0.0f, 0.0f, 14.0f),
                        30, 4.2f, 3000 + step);
                }

                GUO.Labs.Sparks.SparksLab.Step(1f / 60f);
                step++;
                return;
            }

            tree.ProcessFrame -= OnFrame;
            GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = null;
            Godot.RenderingServer.ViewportSetMeasureRenderTime(vpRid, false);
            Note($"SPARKS_STATS wall_bounces={GUO.Labs.Sparks.SparksLab.WallBounces} floor_bounces={GUO.Labs.Sparks.SparksLab.FloorBounces} remaining={GUO.Labs.Sparks.SparksLab.ActiveCount}");
            GUO.Labs.Sparks.SparksLab.Active = false;
            GUO.Labs.Sparks.SparksLab.Reset();
            Note($"SPARKS_GPU_MS {FormatGpuMs(passTimes, passLock)}");
            Note($"MOVIE_CLIP_RANGE start={startFrame} end={lastFrame} frames={totalFrames}");
            for (int i = _restore.Count - 1; i >= 0; i--)
                _restore[i].Item1.SetValue(ProfileManager.CurrentProfile, _restore[i].Item2);
            Directory.CreateDirectory(_dir);
            File.WriteAllLines(Path.Combine(_dir, _variant + ".done"), _log);
            Console.WriteLine($"[shot_dump] {_variant}: done");
            tree.Quit(0);
        }
        tree.ProcessFrame += OnFrame;
    }

    private static void RunMovieVolumetrics(int totalFrames)
    {
        var tree = (Godot.SceneTree)Godot.Engine.GetMainLoop();
        var vpRid = tree.Root.GetViewportRid();
        Godot.RenderingServer.ViewportSetMeasureRenderTime(vpRid, true);
        GUO.Labs.Volumetrics.VolumetricsLab.InitBritainPlaza();
        ulong startFrame = Godot.Engine.GetProcessFrames();
        ulong lastFrame = startFrame;
        int step = 0;
        var passTimes = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<double>>();
        var passLock = new object();
        ulong lastStampFrame = ulong.MaxValue;
        GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = rdev =>
            RecordRdTimestamps(rdev, passTimes, ref lastStampFrame, passLock);

        void OnFrame()
        {
            if (step < totalFrames)
            {
                lastFrame = Godot.Engine.GetProcessFrames();
                double vpGpu = Godot.RenderingServer.ViewportGetMeasuredRenderTimeGpu(vpRid);
                if (vpGpu > 0) lock (passLock)
                {
                    if (!passTimes.TryGetValue("viewport_gpu", out var list)) passTimes["viewport_gpu"] = list = new();
                    list.Add(vpGpu);
                }

                float u = Math.Clamp(step / (float)Math.Max(1, totalFrames - 1), 0f, 1f);
                // Sweep golden dusk (1040 = 17:20, LightLevel 14) -> night (1200 = 20:00, LightLevel 28)
                GUO.Renderer.SpeedMode.Shadows.SunShadowProjection.CaptureMinuteOverride = 1040f + 160f * u;
                ProfileManager.CurrentProfile.LightLevel = (byte)MathF.Round(14f + 14f * u);
                GUO.Labs.Volumetrics.VolumetricsLab.Daylight = Math.Clamp(1f - u * 1.15f, 0f, 1f);

                GUO.Labs.Volumetrics.VolumetricsLab.Step(1f / 60f);
                step++;
                return;
            }

            tree.ProcessFrame -= OnFrame;
            GUO.Renderer.SpeedMode.Shadows.SunShadowProjection.CaptureMinuteOverride = null;
            GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = null;
            Godot.RenderingServer.ViewportSetMeasureRenderTime(vpRid, false);
            GUO.Labs.Volumetrics.VolumetricsLab.Active = false;
            GUO.Labs.Volumetrics.VolumetricsLab.Reset();
            Note($"VOLUMETRICS_GPU_MS {FormatGpuMs(passTimes, passLock)}");
            Note($"MOVIE_CLIP_RANGE start={startFrame} end={lastFrame} frames={totalFrames}");
            for (int i = _restore.Count - 1; i >= 0; i--)
                _restore[i].Item1.SetValue(ProfileManager.CurrentProfile, _restore[i].Item2);
            Directory.CreateDirectory(_dir);
            File.WriteAllLines(Path.Combine(_dir, _variant + ".done"), _log);
            Console.WriteLine($"[shot_dump] {_variant}: done");
            tree.Quit(0);
        }
        tree.ProcessFrame += OnFrame;
    }
#endif

    private static void EquipTorch()
    {
        var p = World.Player;
        if (p == null) { Note("equiptorch: no player"); return; }
        var hand = p.FindItemByLayer(GUO.Game.Data.Layer.TwoHanded);
        if (hand != null && hand.Graphic == 0x0A12)
        {
            Note($"equiptorch: already lit 0x{hand.Graphic:X4}");
            return;
        }
        if (hand != null && hand.Graphic == 0x0F6B)
        {
            GameActions.DoubleClick(World, hand.Serial);
            Note($"equiptorch: double-clicked hand 0x{hand.Graphic:X4}");
            return;
        }
        var bp = p.FindItemByLayer(GUO.Game.Data.Layer.Backpack);
        for (var it = bp?.Items; it != null; it = it.Next)
        {
            if (it is Item item && (item.Graphic == 0x0A12 || item.Graphic == 0x0F6B))
            {
                GameActions.DoubleClick(World, item.Serial);
                Note($"equiptorch: double-clicked pack 0x{item.Graphic:X4}");
                return;
            }
        }
        foreach (var item in World.Items.Values)
        {
            if (item != null && !item.IsDestroyed && (item.Graphic == 0x0A12 || item.Graphic == 0x0F6B))
            {
                GameActions.DoubleClick(World, item.Serial);
                Note($"equiptorch: double-clicked world 0x{item.Graphic:X4} serial=0x{item.Serial:X}");
                return;
            }
        }
        Note("equiptorch: no torch found");
    }

    private static void UnequipTorch()
    {
        var p = World.Player;
        var hand = p?.FindItemByLayer(GUO.Game.Data.Layer.TwoHanded);
        if (hand != null && hand.Graphic == 0x0A12)
        {
            GameActions.DoubleClick(World, hand.Serial);
            Note($"unequiptorch: extinguished 0x{hand.Graphic:X4}");
            return;
        }
        Note("unequiptorch: none lit");
    }

    private static void RunMovieTour(string arg)
    {
        var waypoints = new System.Collections.Generic.List<(int X, int Y)>();
        foreach (string part in arg.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] xy = part.Split(',');
            waypoints.Add((int.Parse(xy[0], CultureInfo.InvariantCulture), int.Parse(xy[1], CultureInfo.InvariantCulture)));
        }
        if (waypoints.Count == 0) { Note("tour: empty waypoints"); ClientRoot.Game.EnqueueAction(50, Next); return; }

        var tree = (Godot.SceneTree)Godot.Engine.GetMainLoop();
        var vpRid = tree.Root.GetViewportRid();
        Godot.RenderingServer.ViewportSetMeasureRenderTime(vpRid, true);
        ulong startFrame = Godot.Engine.GetProcessFrames();
        ulong lastTourFrame = startFrame;
        int wpIndex = 0, wpFrames = 0, settle = 30, totalSteps = 0, doorWait = 0;
        bool startedWp = false;
        var passTimes = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<double>>();
        ulong lastStampFrame = ulong.MaxValue;
        var passLock = new object();
        GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = rdev =>
            RecordRdTimestamps(rdev, passTimes, ref lastStampFrame, passLock);

        int OpenNearbyDoors(PlayerMobile p)
        {
            int clicked = 0;
            var statics = Client.Game.UO.FileManager.TileData.StaticData;
            foreach (var item in World.Items.Values)
            {
                if (item != null && !item.IsDestroyed && item.OnGround && !item.IsMulti
                    && item.Graphic < statics.Length && statics[item.Graphic].IsDoor
                    && Math.Abs(item.X - p.X) <= 4 && Math.Abs(item.Y - p.Y) <= 4)
                {
                    GameActions.DoubleClick(World, item.Serial);
                    clicked++;
                }
            }
            return clicked;
        }

        void OnFrame()
        {
            totalSteps++;
            lastTourFrame = Godot.Engine.GetProcessFrames();
            double vpGpu = Godot.RenderingServer.ViewportGetMeasuredRenderTimeGpu(vpRid);
            if (vpGpu > 0) lock (passLock)
            {
                if (!passTimes.TryGetValue("viewport_gpu", out var list)) passTimes["viewport_gpu"] = list = new();
                list.Add(vpGpu);
            }
            var p = World.Player;
            if (wpIndex < waypoints.Count && p != null)
            {
                var (wx, wy) = waypoints[wpIndex];
                if (doorWait > 0) { doorWait--; return; }
                if (!startedWp)
                {
                    if (wpFrames == 0 && OpenNearbyDoors(p) > 0) { doorWait = 20; wpFrames++; return; }
                    p.Pathfinder.WalkTo(wx, wy, p.Z, 0);
                    startedWp = true;
                    wpFrames = 0;
                }
                if (wpFrames % 30 == 25) OpenNearbyDoors(p);
                wpFrames++;
                int dist = Math.Max(Math.Abs(p.X - wx), Math.Abs(p.Y - wy));
                if (dist <= 1 || wpFrames >= 300 || (!p.Pathfinder.AutoWalking && wpFrames > 25))
                {
                    Note($"tour: wp[{wpIndex}] target=({wx},{wy}) at=({p.X},{p.Y},{p.Z}) frames={wpFrames}");
                    wpIndex++;
                    startedWp = false;
                    wpFrames = 0;
                }
                return;
            }
            if (settle-- > 0) return;

            tree.ProcessFrame -= OnFrame;
            GUO.Renderer.SpeedMode.SpeedLightFrame.TimestampObserver = null;
            Note($"TOUR_GPU_MS {FormatGpuMs(passTimes, passLock)}");
            Note($"MOVIE_CLIP_RANGE start={startFrame} end={lastTourFrame} frames={totalSteps}");
            for (int i = _restore.Count - 1; i >= 0; i--)
                _restore[i].Item1.SetValue(ProfileManager.CurrentProfile, _restore[i].Item2);
            Directory.CreateDirectory(_dir);
            File.WriteAllLines(Path.Combine(_dir, _variant + ".done"), _log);
            Console.WriteLine($"[shot_dump] {_variant}: done");
            tree.Quit(0);
        }
        tree.ProcessFrame += OnFrame;
    }
#endif

    private static object Field(object target, string name)
    {
        for (Type t = target.GetType(); t != null; t = t.BaseType)
        {
            FieldInfo f = t.GetField(name, Any | BindingFlags.DeclaredOnly);
            if (f != null)
            {
                return f.GetValue(target);
            }
        }

        return null;
    }
}
