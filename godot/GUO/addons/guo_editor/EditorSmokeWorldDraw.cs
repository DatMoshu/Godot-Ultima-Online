#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Godot;
using GUO.Game.GameObjects;
using GUO.Renderer.Water;

/// <summary>
/// The reasons the World view has to draw, and what its first picture of a newly loaded place holds. Part of the redraw
/// checks (<c>--world-speed</c>) and of the load-ahead checks (<c>--world-ahead</c>).
/// </summary>
public partial class EditorSmoke
{
    // Draws until nothing asks for a draw. False when something keeps asking.
    private bool ViewQuiet()
    {
        for (int i = 0; i < 8; i++)
        {
            if (!ViewAsks()) return true;
            _world.DrawOnce();
        }

        return false;
    }

    private bool ViewAsks()
    {
        _world.Host.Tick();
        return _world.Host.NeedsDraw(_world.CanvasSize, null);
    }

    // What a view mode that only looks does: nothing.
    private sealed class StillViewMode : IWorldViewMode
    {
        public string Name => "smoke";
        public string Tooltip => "smoke";
        public Control Enter(WorldViewState state, WorldHost host) => null;
        public void Exit(WorldViewState state) { }
    }

    private void AddViewDrawSteps(int wait)
    {
        void Still()
        {
            _world.ForcedMouse = null;
            _world.SetToggle("Animation", false);
            _world.GoTo(0, SpeedX, SpeedY);
        }

        // The live feed: every change of what it draws wakes the view, the same answer twice does not.
        _steps.Add((1, Still));
        _steps.Add((wait, () =>
        {
            var world = _world.Host.World;
            sbyte z = world.Map.GetTileZ(SpeedX + 1, SpeedY + 1);
            var mobile = new LiveMobile("smoke", 0, SpeedX + 1, SpeedY + 1, z, false, Serial: 0x0001_0001, Body: 400);
            var item = new LiveItem(0, SpeedX + 2, SpeedY + 1, z, Serial: 0x4001_0001, Id: 0x0EED, Amount: 1);
            var mobiles = new List<LiveMobile>();
            var items = new List<LiveItem>();
            void Poll() => LiveObjects.Sync(world, 0, mobiles, items);

            void Wakes(string what, Action change)
            {
                bool rested = ViewQuiet();
                change();
                bool stale = _world.Host.PickStale(_world.CanvasSize, null);
                SpeedExpect(rested && stale && ViewAsks(), what);
            }

            void Sleeps(string what)
            {
                bool rested = ViewQuiet();
                OS.DelayMsec(300); // a view with a switch off looks through its blocks four times a second
                Poll();
                SpeedExpect(rested && !ViewAsks(), what);
            }

            LiveObjects.Clear(world);
            Wakes("live_new_mobile_is_drawn", () => { mobiles.Add(mobile); Poll(); });
            Wakes("live_new_item_is_drawn", () => { items.Add(item); Poll(); });
            Sleeps("live_same_answer_rests");
            _world.Host.ShowStatics = false;
            Sleeps("live_same_answer_rests_with_a_switch_off");
            _world.Host.ShowStatics = true;
            Wakes("live_move_is_drawn", () => { mobiles[0] = mobile = mobile with { X = SpeedX + 2 }; Poll(); });
            Wakes("live_turn_is_drawn", () => { mobiles[0] = mobile = mobile with { Direction = 2 }; Poll(); });
            Wakes("live_new_look_is_drawn", () => { mobiles[0] = mobile = mobile with { Body = 401 }; Poll(); });
            Wakes("live_worn_item_is_drawn", () =>
            {
                mobiles[0] = mobile = mobile with { Equip = new List<LiveEquip> { new(0x4002_0001, (int)GUO.Game.Data.Layer.Shirt, 0x1517, 0) } };
                Poll();
            });
            Wakes("live_changed_item_is_drawn", () => { items[0] = item with { Hue = 0x21 }; Poll(); });
            Wakes("live_removal_is_drawn", () => { items.Clear(); Poll(); Poll(); });
            Wakes("live_clear_is_drawn", () => LiveObjects.Clear(world));
        }));

        // The Water panel's preview, on and off again, and a window back from being minimised.
        _steps.Add((1, () =>
        {
            var was = WaterRender.EditorWorld;
            bool rested = ViewQuiet();
            WaterRender.EditorWorld = _world.Host.World;
            SpeedExpect(rested && ViewAsks(), "water_preview_is_drawn");
            // Past the draws that follow any change, so that leaving has to ask by itself.
            for (int i = 0; i <= WorldHost.SettleDraws + 1; i++) _world.DrawOnce();
            WaterRender.EditorWorld = was;
            SpeedExpect(ViewAsks(), "leaving_the_water_preview_is_drawn");
            SpeedExpect(ViewQuiet(), "rests_after_the_water_preview");

            _world.NoticeWindow(false);
            _world.NoticeWindow(true);
            SpeedExpect(ViewAsks(), "a_restored_window_is_drawn");

            // A render target made anew, at the same size: the game's own targets make one again at the next draw.
            rested = ViewQuiet();
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            object game = typeof(WorldHost).GetField("_game", hidden)!.GetValue(_world.Host);
            object targets = game!.GetType().GetField("_renderTargets", hidden)!.GetValue(game);
            ((IDisposable)targets!.GetType().GetProperty("WorldRenderTarget")!.GetValue(targets))!.Dispose();
            SpeedExpect(rested && ViewAsks(), "a_target_made_anew_is_drawn");
            SpeedExpect(ViewQuiet(), "rests_after_a_new_target");

            // A capture of a view that is loaded but behind draws it first.
            _world.Host.Invalidate();
            long draws = _world.Host.DrawCount;
            _world.FinishView();
            SpeedExpect(_world.Host.DrawCount > draws, "capture_draws_a_view_that_is_behind");

            // And of a view still loading: in real time.
            _world.GoTo(0, SpeedFarX, SpeedFarY);
            _world.DrawOnce();
            EvictAll();
            _world.GoTo(0, SpeedX, SpeedY);
            _world.FinishView();
            SpeedExpect(_world.Host.CaptureTicks == null && GUO.Time.Ticks <= (uint)Time.GetTicksMsec(), "capture_leaves_no_clock_behind");
        }));

        // A capture with a clock of its own, far ahead: once it lets go, animated art moves and nothing stays stamped ahead.
        GameObject moving = null;
        var frames = new HashSet<sbyte>();
        _steps.Add((1, () =>
        {
            moving = SpeedAnimated();
            SpeedExpect(moving != null, "animated_art_found_for_the_capture");
            if (moving != null) _world.GoTo(0, moving.X, moving.Y);
            _world.SetToggle("Animation", true);
        }));
        _steps.Add((wait, () =>
        {
            _world.Host.CaptureTicks = (uint)Time.GetTicksMsec() + 1_000_000;
            _world.DrawOnce();
            _world.Host.CaptureTicks = null;
            long latest = (long)Time.GetTicksMsec() + GUO.Game.Constants.CLEAR_TEXTURES_DELAY;
            SpeedExpect(_world.Host.World.Map.GetUsedChunks().All(c => c == null || c.IsDestroyed || c.LastAccessTime <= latest),
                "capture_stamps_are_let_go");
            SettleWithin("speed_art_after_capture", 8000, () =>
            {
                if (moving != null) frames.Add(GUO.Client.Game.UO.FileManager.Arts.File.Entries[moving.Graphic + 0x4000].AnimOffset);
                return frames.Count >= 2;
            });
        }));
        _steps.Add((1, () => SpeedExpect(frames.Count >= 2, "art_moves_after_a_capture")));

        // A place between cells, on a hillside, comes back as it was.
        (double X, double Y, Vector3 Offset) there = default;
        bool Back() => (_world.Host.CameraX, _world.Host.CameraY) == (there.X, there.Y) && _world.Host.World.Player.Offset == there.Offset;
        void Between()
        {
            _world.GoTo(0, HillX, HillY);
            _world.Host.MoveCamera(HillX + 0.4, HillY - 0.3);
            _world.Host.PanBy(3, 2);
            there = (_world.Host.CameraX, _world.Host.CameraY, _world.Host.World.Player.Offset);
        }

        _steps.Add((1, () =>
        {
            Still();
            _world.SetToggle("Minimap", true);
            float zoom = _world.Host.Scene.Camera.Zoom;
            foreach (float z in new[] { 1f, 2.5f })
            {
                _world.Host.Scene.Camera.Zoom = z;
                Between();
                SpeedExpect(there.Offset.X != 0 && there.X != _world.Host.X, $"camera_is_between_cells_{z}");
                using (var holder = new RefCounted())
                {
                    _world.LendTo(holder, out _)?.GoTo(0, SpeedX, SpeedY);
                    _world.TakeBack();
                }

                SpeedExpect(Back(), $"lending_keeps_the_place_{z}");

                var mode = new StillViewMode();
                WorldView.RegisterViewMode(mode);
                _world.EnterViewMode(mode);
                _world.EnterViewMode(null);
                WorldView.UnregisterViewMode(mode);
                SpeedExpect(Back(), $"a_view_mode_keeps_the_place_{z}");

                // A small generated map: flat ground, no statics.
                string folder = Path.Combine(_out, "generated_smoke", "map");
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, "map0.mul"), new byte[32 * 32 * 196]);
                File.WriteAllBytes(Path.Combine(folder, "staidx0.mul"), Enumerable.Repeat((byte)0xFF, 32 * 32 * 12).ToArray());
                File.WriteAllBytes(Path.Combine(folder, "statics0.mul"), Array.Empty<byte>());
                bool shown = _world.ShowGenerated(folder, "smoke", new Vector2I(256, 256), new Vector2I(128, 128));
                _world.LeaveGenerated();
                SpeedExpect(shown && Back(), $"a_generated_map_keeps_the_place_{z}");
            }

            _world.Host.Scene.Camera.Zoom = zoom;
            _world.GoTo(0, SpeedX, SpeedY);
            _world.Host.MoveCamera(SpeedX + 0.5, SpeedY);
        }));
        _steps.Add((wait, () =>
        {
            // The outline on the minimap is around the same point as the view: in radar pixels, four cells each.
            Vector2 centre = _world.Minimap.ViewPolygon.Aggregate(Vector2.Zero, (a, b) => a + b) / 4;
            var want = new Vector2((float)_world.Host.CameraX, (float)_world.Host.CameraY) / 4;
            SpeedExpect(centre.DistanceTo(want) < 0.01f, "minimap_outline_is_at_the_camera");
            _world.GoTo(0, SpeedX, SpeedY);
            _world.SetToggle("Animation", true);
        }));
    }

    // Every block that can go, gone: whatever is shown next has just arrived.
    private void EvictAll()
    {
        var map = _world.Host.World.Map;
        foreach (var chunk in map.GetUsedChunks())
        {
            if (chunk is { IsDestroyed: false }) chunk.LastAccessTime = 0;
        }

        map.ClearUnusedBlocks(int.MaxValue);
    }

    // What the switches would still let be drawn of the blocks around a cell.
    private (int Land, int Statics) ShownAround(int x, int y)
    {
        int land = 0, statics = 0;
        for (int bx = (x >> 3) - 2; bx <= (x >> 3) + 2; bx++)
        {
            for (int by = (y >> 3) - 2; by <= (y >> 3) + 2; by++)
            {
                var chunk = _world.Host.World.Map.GetChunk2(bx, by, load: false);
                for (int cell = 0; chunk != null && cell < 64; cell++)
                {
                    for (var o = chunk.GetHeadObject(cell % 8, cell / 8); o != null; o = o.TNext)
                    {
                        if (!o.AllowedToDraw) continue;
                        if (o is Land) land++;
                        else if (o is Static) statics++;
                    }
                }
            }
        }

        return (land, statics);
    }

    // The very first picture of a place whose blocks have just arrived, whoever brought them in.
    private void AddArrivalSteps(int wait)
    {
        const int FirstX = 2488, FirstY = 558, AwayX = 5400, AwayY = 600;
        _steps.Add((wait, () =>
        {
            WorldHost host = _world.Host;
            var home = (host.Facet, host.X, host.Y);
            bool was = host.LoadAhead, cutaway = host.CutawayAtCentre;

            // A jump to a place none of whose blocks are loaded, then one draw: with loading ahead, and without.
            void Arrive(int x, int y, bool ahead)
            {
                host.LoadAhead = true;
                _world.GoTo(0, AwayX, AwayY);
                _world.DrawOnce();
                EvictAll();
                host.LoadAhead = ahead;
                _world.GoTo(0, x, y);
                if (ahead) host.FinishLoading();
                _world.DrawOnce();
            }

            foreach (bool ahead in new[] { true, false })
            {
                string how = ahead ? "loading_ahead" : "loading_at_once";
                Arrive(FirstX, FirstY, ahead);
                var first = AheadDrawn();
                _world.DrawOnce();
                var next = AheadDrawn();
                _aheadReport[$"first_submission_{how}"] = $"{first.Land}/{first.Statics}, then {next.Land}/{next.Statics}";
                AheadExpect(first == next && first.Statics > 0, $"first_submission_is_complete_{how}");

                host.CutawayAtCentre = true;
                Arrive(RoofX, RoofY, ahead);
                var seen = (host.Ceiling, host.RoofsHidden);
                host.Scene.UpdateMaxDrawZ(true);
                var truth = (host.Ceiling, host.RoofsHidden);
                _aheadReport[$"first_roof_{how}"] = $"drawn with {seen}, looked up again {truth}";
                AheadExpect(seen == truth && truth.RoofsHidden, $"first_picture_has_the_roof_{how}");
                host.CutawayAtCentre = cutaway;

                host.ShowLand = host.ShowStatics = false;
                Arrive(LeavesX, LeavesY, ahead);
                var shown = ShownAround(LeavesX, LeavesY);
                _aheadReport[$"first_hidden_{how}"] = $"{shown.Land} land, {shown.Statics} statics still shown";
                AheadExpect(shown == (0, 0), $"first_picture_follows_the_switches_{how}");
                host.ShowLand = host.ShowStatics = true;
                _world.DrawOnce();
                var back = ShownAround(LeavesX, LeavesY);
                AheadExpect(back.Land > 0 && back.Statics > 0, $"switches_come_back_{how}");
            }

            host.LoadAhead = was;
            _world.GoTo(home.Facet, home.X, home.Y);
        }));
    }
}
#endif
