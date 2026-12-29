#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Godot;
using GUO.Game.GameObjects;

/// <summary>
/// The World view's work per frame stays bounded: the editor loads an optimised build, the layer switches are applied to a
/// block once, not every frame, blocks the view has left are freed, work that can wait runs after the draw, before a pause
/// that lets the input be read late, a picture that would not change is not drawn again, and the editor's sleep between
/// frames is lifted only while the map is dragged. At map0 Britain, 1496,1628. Part of the whole walk, and alone with
/// <c>--world-speed</c> (a scratch world project).
/// </summary>
public partial class EditorSmoke
{
    public const string SpeedFlag = "--guo-editor-world-speed";

    private const int SpeedX = 1496, SpeedY = 1628;
    private const int SpeedFarX = 5400, SpeedFarY = 600;
    private const int HillX = 1300, HillY = 1250;
    private readonly Dictionary<string, object> _speedReport = new();

    private void SpeedExpect(bool ok, string what)
    {
        _speedReport[what] = ok;
        Expect(ok, $"speed_{what}");
    }

    // The first static around the spot that matches.
    private GameObject SpeedStatic(Func<GameObject, bool> match)
    {
        for (int x = SpeedX - 8; x <= SpeedX + 8; x++)
        {
            for (int y = SpeedY - 8; y <= SpeedY + 8; y++)
            {
                var chunk = _world.Host.World.Map.GetChunk(x, y, load: true);
                for (var o = chunk?.GetHeadObject(x % 8, y % 8); o != null; o = o.TNext)
                {
                    if (o is Static && match(o))
                    {
                        return o;
                    }
                }
            }
        }

        return null;
    }

    // A block the view itself has loaded, nearest the spot first, with statics of its own and nothing a freed block
    // would lose. One the view does not load again would be loaded here, unfiltered, by the look at it.
    private (int X, int Y) SpeedBlock()
    {
        var near = from dx in Enumerable.Range(-3, 7)
                   from dy in Enumerable.Range(-3, 7)
                   orderby dx * dx + dy * dy
                   select (X: (SpeedX >> 3) + dx, Y: (SpeedY >> 3) + dy);
        foreach (var (bx, by) in near)
        {
            if (SpeedLoaded(bx, by) && _world.Host.World.Map.GetChunk2(bx, by, load: false).HasNoExternalData()
                && SpeedStatics(bx, by, false) > 0) return (bx, by);
        }

        return (-1, -1);
    }

    private int SpeedStatics(int bx, int by, bool visibleOnly)
    {
        var chunk = _world.Host.World.Map.GetChunk2(bx, by, load: true);
        int n = 0;
        for (int x = 0; x < 8; x++)
        {
            for (int y = 0; y < 8; y++)
            {
                for (var o = chunk?.GetHeadObject(x, y); o != null; o = o.TNext)
                {
                    n += o is Static && (!visibleOnly || o.AllowedToDraw) ? 1 : 0;
                }
            }
        }

        return n;
    }

    // Read without loading: a look would otherwise keep the block.
    private bool SpeedLoaded(int bx, int by) =>
        _world.Host.World.Map.GetUsedChunks().Any(c => c != null && !c.IsDestroyed && c.X == bx && c.Y == by);

    // The first animated static in the loaded blocks.
    private GameObject SpeedAnimated()
    {
        foreach (var chunk in _world.Host.World.Map.GetUsedChunks())
        {
            for (int x = 0; x < 8; x++)
            {
                for (int y = 0; y < 8; y++)
                {
                    for (var o = chunk?.GetHeadObject(x, y); o != null; o = o.TNext)
                    {
                        if (o is Static s && s.ItemData.IsAnimated) return o;
                    }
                }
            }
        }

        return null;
    }

    // Only these checks: boot the World tab on a scratch project, run the steps, report.
    private void StepWorldSpeedOnly()
    {
        if (!_world.IsBooted || _steps.Count == 0)
        {
            if (_frames == 2)
            {
                EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
                _world.Visible = true;
                _world.SetFixedSize(new Vector2I(1600, 900));
                _world.EnsureBooted();
            }

            if (_elapsed > TimeoutSeconds) { _failures.Add("world speed: the World tab did not boot"); Finish(); return; }
            if (!_world.IsBooted || _frames < 10) return;
            _world.OpenProject(Path.Combine(_out, "world_project_speed"));
            AddWorldSpeedSteps(Headless ? 3 : 20);
            _frames = 0;
        }

        if (_step >= _steps.Count)
        {
            _world.ForcedMouse = null;
            _report["world_speed"] = _speedReport;
            if (_reloadTest && !_afterReload && _failures.Count == 0)
            {
                RequestReload();
                _stage = 4;
                _elapsed = 0;
                return;
            }

            Finish();
            return;
        }

        if (_frames < _steps[_step].Wait || !Settled()) return;
        try { _steps[_step].Run(); }
        catch (Exception ex) { _failures.Add($"world speed step {_step} threw {ex.GetType().Name}: {ex.Message}"); }
        _step++;
        _frames = 0;
    }

    // The pause after a frame (FramePace): grows in small steps, the dearest frame sets it, shrinks at once, 0 after a late one.
    private void CheckFramePace()
    {
        var pace = new FramePace();
        double first = pace.Next(0, 13, false), second = pace.Next(first, 13 - first, false);
        SpeedExpect(first == FramePace.StepMs && second == 2 * FramePace.StepMs, "pause_grows_in_small_steps");
        for (int i = 0; i < 100; i++) pace.Next(pace.PauseMs, 13 - pace.PauseMs, false);
        SpeedExpect(Math.Abs(pace.PauseMs - (13 - FramePace.KeepMs)) < 0.001, "pause_leaves_a_little_waiting");

        // One dear frame (4 ms more work): shortened at once, and held for as long as that frame is remembered.
        double before = pace.PauseMs;
        pace.Next(before, 13 - before - 4 + 0.0, false);
        SpeedExpect(pace.PauseMs == 0, "pause_off_when_nothing_was_left_to_wait_for");
        for (int i = 0; i < 100; i++) pace.Next(pace.PauseMs, 13 - pace.PauseMs, false);
        before = pace.PauseMs;
        pace.Next(before, 1.0, false);
        double shortened = pace.PauseMs;
        for (int i = 0; i < FramePace.Frames - 1; i++) pace.Next(pace.PauseMs, 13 - pace.PauseMs, false);
        SpeedExpect(Math.Abs(shortened - (before - 0.5)) < 0.001 && Math.Abs(pace.PauseMs - shortened) < 0.001, "dearest_frame_sets_the_pause");
        SpeedExpect(pace.Next(pace.PauseMs, 5, true) == 0, "pause_off_after_a_late_frame");
    }

    // Loading ahead runs in the end-of-frame callback, not between the input and the picture.
    private void AddAfterDrawSteps(int wait)
    {
        long frames = 0;
        _steps.Add((1, () =>
        {
            CheckFramePace();
            frames = _world.AfterFrames;
            _world.GoTo(0, SpeedX, SpeedY);
        }));
        _steps.Add((wait, () =>
        {
            SpeedExpect(_world.AfterFrames > frames, "end_of_frame_work_runs");
            SettleWithin("speed_loaded_ahead", 8000, () => _world.Host.AheadPending == 0);
        }));
        _steps.Add((1, () =>
        {
            // Two blocks on: a few blocks of the square and the ring are new, none of them needed by the screen at once.
            _world.GoTo(0, SpeedX + 16, SpeedY);
            int loaded = _world.Host.AheadLoaded;
            _world.DrawOnce();
            int pending = _world.Host.AheadPending, atDraw = _world.Host.AheadLoaded;
            _world.Host.AfterDraw();
            _speedReport["loaded_before_draw"] = atDraw - loaded;
            _speedReport["loaded_after_draw"] = _world.Host.AheadLoaded - atDraw;
            SpeedExpect(pending > 0 && _world.Host.AheadLoaded > atDraw, "off_screen_blocks_load_after_the_draw");
            _world.GoTo(0, SpeedX, SpeedY);
        }));
    }

    // Drawn only when the picture changes: with animation off and the pointer still, not at all.
    private void AddRedrawSteps(int wait)
    {
        long draws = 0, stillAt = -1;
        double drawMs = 0;
        ulong since = 0, stillSince = 0;
        bool Rested(ulong ms)
        {
            if (_world.Host.DrawCount != stillAt)
            {
                stillAt = _world.Host.DrawCount;
                stillSince = Time.GetTicksMsec();
            }

            return Time.GetTicksMsec() - stillSince >= ms;
        }

        _steps.Add((1, () =>
        {
            _world.SetToggle("Animation", false);
            _world.GoTo(0, SpeedX, SpeedY);
            _world.ForcedMouse = _world.CanvasSize / 2;
        }));
        _steps.Add((wait, () => SettleWithin("speed_rest", 8000, () => Rested(500))));
        _steps.Add((1, () =>
        {
            draws = _world.Host.DrawCount;
            drawMs = _world.Host.DrawMilliseconds;
            since = Time.GetTicksMsec();
            SettleWithin("speed_rest_window", 3000, () => Time.GetTicksMsec() - since >= 2000);
        }));
        _steps.Add((1, () =>
        {
            double perSecond = (_world.Host.DrawMilliseconds - drawMs) * 1000 / Math.Max(1, Time.GetTicksMsec() - since);
            _speedReport["rest_draws"] = _world.Host.DrawCount - draws;
            _speedReport["rest_draw_ms_per_s"] = Math.Round(perSecond, 3);
            SpeedExpect(_world.Host.DrawCount == draws && perSecond < 1, "rest_draws_nothing");
        }));

        // What changes the picture is drawn.
        _steps.Add((1, () => { draws = _world.Host.DrawCount; _world.ForcedMouse = _world.CanvasSize / 2 + new Vector2I(90, 40); }));
        _steps.Add((wait, () => SpeedExpect(_world.Host.DrawCount > draws, "pointer_move_redraws")));
        _steps.Add((1, () => { draws = _world.Host.DrawCount; _world.Editor.Stamp(0, SpeedX + 1, SpeedY + 1, 20, Tree, 0); }));
        _steps.Add((wait, () => SpeedExpect(_world.Host.DrawCount > draws, "edit_redraws")));
        _steps.Add((1, () => { draws = _world.Host.DrawCount; _world.Editor.Undo(); }));
        _steps.Add((wait, () =>
        {
            SpeedExpect(_world.Host.DrawCount > draws, "undo_redraws");
            SettleWithin("speed_rest_again", 8000, () => Rested(500));
        }));
        _steps.Add((1, () => SpeedExpect(Rested(500), "rests_again")));
        // A draw that shows a block for the first time is followed by more: the first one may not show all of it.
        _steps.Add((1, () =>
        {
            _world.Host.World.Map.GetChunk2(30, 30, load: true);
            _world.DrawOnce();
            SpeedExpect(_world.Host.NeedsDraw(_world.CanvasSize, _world.ForcedMouse), "new_blocks_are_drawn_again");
        }));
        _steps.Add((wait, () => SettleWithin("speed_rest_after_block", 8000, () => Rested(500))));

        // Animation on: art that moves is drawn again as it changes.
        GameObject moving = null;
        _steps.Add((1, () =>
        {
            moving = SpeedAnimated();
            SpeedExpect(moving != null, "animated_art_found");
            if (moving != null) _world.GoTo(0, moving.X, moving.Y);
            _world.SetToggle("Animation", true);
            since = Time.GetTicksMsec();
            SettleWithin("speed_settle_animation", 3000, () => Time.GetTicksMsec() - since >= 1500);
        }));
        _steps.Add((1, () =>
        {
            draws = _world.Host.DrawCount;
            SettleWithin("speed_animation", 8000, () => _world.Host.DrawCount >= draws + 2);
        }));
        _steps.Add((1, () =>
        {
            SpeedExpect(_world.Host.DrawCount >= draws + 2, "animation_redraws");
            _world.SetToggle("Animation", false);
        }));
        _steps.Add((wait, () =>
        {
            int art = moving == null ? -1 : moving.Graphic + 0x4000;
            SpeedExpect(art >= 0 && GUO.Client.Game.UO.FileManager.Arts.File.Entries[art].AnimOffset == 0, "animation_off_stills_art");
            _world.SetToggle("Animation", true);
        }));
    }

    private void AddDragSteps(int wait)
    {
        void Send(InputEvent e) => _world.BenchContainer.EmitSignal(Control.SignalName.GuiInput, e);
        void Middle(bool pressed, Vector2 at) =>
            Send(new InputEventMouseButton { ButtonIndex = MouseButton.Middle, Pressed = pressed, Position = at });

        int users = 0;
        Vector2 at = default;
        _steps.Add((1, () =>
        {
            users = OS.LowProcessorUsageModeSleepUsec;
            OS.LowProcessorUsageModeSleepUsec = 6900;
            at = _world.CanvasSize / 2;
            Middle(true, at);
            Send(new InputEventMouseMotion { Position = at + new Vector2(40, 10), Relative = new Vector2(40, 10), ButtonMask = MouseButtonMask.Middle });
            SpeedExpect(OS.LowProcessorUsageModeSleepUsec <= 1000, "drag_lifts_sleep");
        }));
        _steps.Add((wait, () =>
        {
            SpeedExpect(OS.LowProcessorUsageModeSleepUsec <= 1000, "drag_keeps_sleep_lifted");
            Middle(false, at + new Vector2(40, 10));
            SpeedExpect(OS.LowProcessorUsageModeSleepUsec == 6900, "release_restores_sleep");
            Middle(true, at);
            SpeedExpect(OS.LowProcessorUsageModeSleepUsec <= 1000, "drag_lifts_sleep_again");
            EditorInterface.Singleton.SetMainScreenEditor("Script");
        }));
        _steps.Add((wait, () =>
        {
            SpeedExpect(OS.LowProcessorUsageModeSleepUsec == 6900, "leaving_the_tab_restores_sleep");
            OS.LowProcessorUsageModeSleepUsec = users;
            EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
        }));
    }

    // The pointer comes from the map's mouse events, not from asking the display server in every frame.
    private void AddPointerSteps(int wait)
    {
        Vector2 at = default;
        _steps.Add((1, () =>
        {
            _world.ForcedMouse = null;
            at = _world.CanvasSize / 3;
            _world.BenchContainer.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseMotion { Position = at });
        }));
        _steps.Add((wait, () =>
        {
            SpeedExpect(_world.PointerAt == at && _world.Host.Picked != null, "pointer_from_events_picks");
            _world.BenchContainer.EmitSignal(Control.SignalName.MouseExited);
        }));
        _steps.Add((wait, () => SpeedExpect(_world.PointerAt == null && _world.Host.Picked == null, "pointer_gone_picks_nothing")));
    }

    private void AddWorldSpeedSteps(int wait)
    {
        _editReport["speed"] = _speedReport;
        GameObject probe = null;

#if !GUO_STEP_THROUGH
        // The editor loads an optimised build (GUO.csproj), unless GuoStepThrough asked for one for a debugger.
        _steps.Add((1, () => SpeedExpect(
            typeof(WorldHost).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true,
            "build_optimised")));
#endif

        // A flag changed behind the view's back stays until its block or a switch changes: an unchanged block is not
        // walked again.
        _steps.Add((1, () =>
        {
            _world.GoTo(0, SpeedX, SpeedY);
            _world.Host.ShowStatics = false;
        }));
        _steps.Add((wait, () =>
        {
            probe = SpeedStatic(o => !o.AllowedToDraw && GameObject.CanBeDrawn(_world.Host.World, o.Graphic));
            SpeedExpect(probe != null, "switch_hides_statics");
            if (probe != null) probe.AllowedToDraw = true;
        }));
        _steps.Add((wait, () =>
        {
            SpeedExpect(probe?.AllowedToDraw == true, "unchanged_block_not_walked_again");
            _world.Host.ShowStatics = true;
            _world.Host.ShowStatics = false;
        }));
        _steps.Add((wait, () =>
        {
            SpeedExpect(probe?.AllowedToDraw == false, "switch_change_applies_again");
            _world.Host.ShowStatics = true;
        }));
        // The game gives every object its own flags again when themes are applied, as in its first world frame.
        _steps.Add((wait, () =>
        {
            SpeedExpect(probe?.AllowedToDraw == true, "switch_back_restores");
            _world.Host.ShowStatics = false;
        }));
        _steps.Add((wait, () => GUO.Game.Managers.ThemeManager.Reapply(_world.Host.World)));
        _steps.Add((wait, () =>
        {
            SpeedExpect(probe?.AllowedToDraw == false, "switch_survives_themes");
            _world.Host.ShowStatics = true;
        }));
        long syncs = 0;
        _steps.Add((wait, () =>
        {
            syncs = _world.Host.BlockSyncs;
        }));
        _steps.Add((wait, () => SpeedExpect(_world.Host.BlockSyncs == syncs, "all_shown_looks_at_no_block")));

        // A drag moves the map with the pointer, pixel by pixel, over hills too. The cell in the centre follows, and the guides
        // stay where the game draws the ground.
        _steps.Add((1, () => _world.GoTo(0, HillX, HillY)));
        _steps.Add((wait, () =>
        {
            WorldHost host = _world.Host;
            Vector2 mark = CellGeometry.From(host).Corner(HillX + 2, HillY + 1);
            bool exact = true, centred = true, same = true;
            int low = 127, high = -128;
            for (int i = 1; i <= 120; i++)
            {
                host.PanBy(-9, 5);
                CellGeometry geo = CellGeometry.From(host);
                exact &= (geo.Corner(HillX + 2, HillY + 1) - mark - new Vector2(9, -5) * i).Length() < 0.01f;
                // A cell's top corner is drawn 22 pixels above its middle.
                Vector2 ground = geo.Project((float)host.CameraX, (float)host.CameraY, (float)host.HeightAt(host.CameraX, host.CameraY));
                centred &= (ground - new Vector2(geo.Width / 2, geo.Height / 2 - 22)).Length() <= 2.5f
                    && Math.Abs(host.CameraX - host.X) <= 0.5 && Math.Abs(host.CameraY - host.Y) <= 0.5;
                var view = host.Scene.ViewOffset;
                int z = host.World.Map.GetTileZ(host.X, host.Y);
                Vector2 drawn = new((host.X - host.Y) * 22 - view.X, (host.X + host.Y) * 22 - z * 4 - view.Y - 22);
                same &= (geo.Corner(host.X, host.Y) - drawn).Length() < 0.01f;
                (low, high) = (Math.Min(low, z), Math.Max(high, z));
            }

            _speedReport["drag"] = $"to {host.CameraX:0.00},{host.CameraY:0.00}, heights {low} to {high}";
            SpeedExpect(exact && high - low >= 10, "drag_keeps_the_ground_under_the_pointer");
            SpeedExpect(centred, "drag_moves_the_centre_cell_along");
            SpeedExpect(same, "guides_follow_the_drag");

            host.MoveCamera(SpeedX + 0.5, SpeedY);
            bool half = host.World.Player.Offset.X == 11 && host.CameraX == SpeedX + 0.5;
            host.MoveCamera(SpeedX, SpeedY);
            SpeedExpect(half && host.World.Player.Offset.X == 0 && host.World.Player.Offset.Y == 0 && host.X == SpeedX && host.Y == SpeedY,
                "camera_between_cells");
        }));

        // A place the view has left stays loaded (KeepBlocks), so going back to it loads nothing. A block counts as old three
        // seconds after its last use, and old blocks are looked for twice a second.
        (int X, int Y) seen = default;
        int keep = _world.Host.KeepBlocks;
        _steps.Add((1, () =>
        {
            seen = SpeedBlock();
            _world.GoTo(0, SpeedFarX, SpeedFarY);
            ulong leftAt = Time.GetTicksMsec();
            SettleWithin("speed_place_left", 20000, () => Time.GetTicksMsec() - leftAt > 4500);
        }));
        _steps.Add((1, () =>
        {
            SpeedExpect(seen.X >= 0 && SpeedLoaded(seen.X, seen.Y), "left_place_stays_loaded");
            _world.GoTo(0, SpeedX, SpeedY);
            _world.Host.KeepBlocks = 0;   // the checks below look at the freeing itself
        }));

        // More old blocks than one pass frees: the passes follow each other at once, not twice a second (three seconds here).
        ulong firstFreed = 0, lastFreed = 0;
        _steps.Add((1, () =>
        {
            var map = _world.Host.World.Map;
            for (int i = 0; i < 300; i++) map.GetChunk2(20 + i % 20, 20 + i / 20, load: true);
            SettleWithin("speed_backlog_freed", 20000, () =>
            {
                int there = map.GetUsedChunks().Count(c => c is { IsDestroyed: false, X: >= 20 and < 40, Y: >= 20 and < 35 });
                if (there < 300 && firstFreed == 0) firstFreed = Time.GetTicksMsec();
                if (there == 0) lastFreed = Time.GetTicksMsec();
                return there == 0;
            });
        }));
        _steps.Add((1, () =>
        {
            _speedReport["backlog_ms"] = (long)(lastFreed - firstFreed);
            SpeedExpect(lastFreed > 0 && lastFreed - firstFreed < 1500, "old_blocks_freed_without_pause");
        }));

        // A block the view leaves is freed; an undo made meanwhile and the switches reach it when it is loaded again.
        (int X, int Y) left = default;
        int statics = 0;
        _steps.Add((1, () => _world.GoTo(0, SpeedX, SpeedY)));
        _steps.Add((wait, () =>
        {
            left = SpeedBlock();
            SpeedExpect(left.X >= 0, "block_to_leave_found");
            statics = SpeedStatics(left.X, left.Y, false);
            _world.Editor.Stamp(0, left.X * 8 + 3, left.Y * 8 + 3, 0, Tree, 0);
        }));
        _steps.Add((wait, () =>
        {
            SpeedExpect(SpeedStatics(left.X, left.Y, false) == statics + 1, "stamp_in_block");
            _world.GoTo(0, SpeedFarX, SpeedFarY);
            SettleWithin("speed_block_freed", 20000, () => !SpeedLoaded(left.X, left.Y));
        }));
        _steps.Add((1, () =>
        {
            SpeedExpect(!SpeedLoaded(left.X, left.Y), "left_block_freed");
            // The backlog of a whole view goes a few blocks at a time, never many in one frame.
            _speedReport["freed_blocks"] = _world.Host.FreedBlocks;
            SpeedExpect(_world.Host.FreedMostAtOnce <= WorldHost.FreeAtOnce && _world.Host.FreedBlocks > 2 * WorldHost.FreeAtOnce, "blocks_freed_a_few_at_a_time");
            _world.Editor.Undo();
            _world.Host.ShowStatics = false;
            _world.GoTo(0, SpeedX, SpeedY);
        }));
        _steps.Add((wait, () =>
        {
            // Before anything that loads it: the view must have loaded the block again by itself.
            SpeedExpect(SpeedLoaded(left.X, left.Y), "left_block_reloaded");
            SpeedExpect(SpeedStatics(left.X, left.Y, false) == statics, "undo_reaches_freed_block");
            SpeedExpect(SpeedStatics(left.X, left.Y, true) == 0, "reloaded_block_follows_switches");
            _world.Host.ShowStatics = true;
        }));
        _steps.Add((wait, () =>
        {
            SpeedExpect(SpeedStatics(left.X, left.Y, true) == statics, "reloaded_block_shown_again");
            _world.Host.KeepBlocks = keep;
        }));

        AddAfterDrawSteps(wait);
        AddRedrawSteps(wait);
        AddDragSteps(wait);
        AddPointerSteps(wait);
    }
}
#endif
