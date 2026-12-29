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
/// block once, not every frame, and blocks the view has left are freed. At map0 Britain, 1496,1628. Part of the whole walk, and alone with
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
    }
}
#endif
