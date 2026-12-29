#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using Godot;

/// <summary>
/// Map blocks load ahead of the World view within a budget per frame: a jump draws what has loaded and fills in, at rest
/// nothing loads, the one finishing call loads the rest, and the finished view draws what loading at once draws. Part of
/// the whole walk, and alone with <c>--world-ahead</c> (a scratch world project).
/// </summary>
public partial class EditorSmoke
{
    public const string AheadFlag = "--guo-editor-world-ahead";

    private const int NearX = 1496, NearY = 1628, AheadAX = 2500, AheadAY = 560, AheadBX = 3650, AheadBY = 2650;
    private const int LeavesX = 4444, LeavesY = 3700; // thick forest
    // Open ground whose next cell down the screen lies in another block, under a roof.
    private const int RoofX = 1505, RoofY = 1559;
    private readonly Dictionary<string, object> _aheadReport = new();

    private void AheadExpect(bool ok, string what)
    {
        _aheadReport[what] = ok;
        Expect(ok, $"ahead_{what}");
    }

    private bool AheadAllLoaded()
    {
        var (all, loaded) = _world.Host.ViewBlocks();
        return all > 0 && loaded == all;
    }

    private (int Land, int Statics) AheadDrawn()
    {
        _world.Host.Scene.MapBenchCount(out int land, out int statics);
        return (land, statics);
    }

    // How many statics of the view the last frame left at full opacity, and how many somewhere on the way there.
    private (int Full, int Partly) AheadOpacity()
    {
        int full = 0, partly = 0;
        var (x0, y0, x1, y1) = _world.Host.Scene.GatherBlockRange();
        for (int bx = x0; bx <= x1; bx++)
        {
            for (int by = y0; by <= y1; by++)
            {
                var chunk = _world.Host.World.Map.GetChunk2(bx, by, load: false);
                for (int cell = 0; chunk != null && cell < 64; cell++)
                {
                    for (var o = chunk.GetHeadObject(cell % 8, cell / 8); o != null; o = o.TNext)
                    {
                        if (o is not GUO.Game.GameObjects.Static) continue;
                        if (o.AlphaHue == byte.MaxValue) full++;
                        // Not drawn, translucent by its data, or a tree over the view's centre.
                        else if (o.AlphaHue is not (0 or 178 or GUO.Game.Constants.FOLIAGE_ALPHA)) partly++;
                    }
                }
            }
        }

        return (full, partly);
    }

    // Draws a frame each time it is asked. The check does not rely on the editor drawing the view: a hidden view, or a view
    // mode in front, stops that, and then nothing loads and no block ages.
    private void AheadWait(string name, ulong limit, Func<bool> done) => SettleWithin(name, limit, () =>
    {
        _world.DrawOnce();
        return done();
    });

    // Loaded and faded in: nothing left to load, and the fade has had its time.
    private void AheadSettle(string name)
    {
        ulong done = 0;
        AheadWait(name, 30_000, () =>
        {
            if (_world.Host.AheadPending > 0 || _world.Host.Loading) return false;
            if (done == 0) done = Time.GetTicksMsec();
            return Time.GetTicksMsec() - done > 800;
        });
    }

    // Only these checks: boot the World tab on a scratch project, run the steps, report.
    private void StepWorldAheadOnly()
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

            if (_elapsed > TimeoutSeconds) { _failures.Add("world ahead: the World tab did not boot"); Finish(); return; }
            if (!_world.IsBooted || _frames < 10) return;
            _world.OpenProject(Path.Combine(_out, "world_project_ahead"));
            AddWorldAheadSteps(Headless ? 3 : 20);
            _frames = 0;
        }

        if (_step >= _steps.Count)
        {
            _world.ForcedMouse = null;
            _report["world_ahead"] = _aheadReport;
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
        catch (Exception ex) { _failures.Add($"world ahead step {_step} threw {ex.GetType().Name}: {ex.Message}"); }
        _step++;
        _frames = 0;
    }

    private void AddWorldAheadSteps(int wait)
    {
        _editReport["ahead"] = _aheadReport;
        (int Land, int Statics) atOnce = default;
        int loaded = 0;
        bool was = true;
        (int Facet, int X, int Y) home = default;

        // The reference: a place drawn with every block loaded at once, as before.
        _steps.Add((1, () =>
        {
            home = (_world.Host.Facet, _world.Host.X, _world.Host.Y);
            was = _world.Host.LoadAhead;
            _world.Host.LoadAhead = false;
            _world.GoTo(0, AheadAX, AheadAY);
            _world.DrawOnce();
            var (full, partly) = AheadOpacity();
            _aheadReport["first_frame_opacity"] = $"{full} full, {partly} partly";
            AheadExpect(full > 0 && partly == 0, "first_frame_not_faded");
            AheadSettle("ahead_at_once");
        }));
        _steps.Add((wait, () =>
        {
            atOnce = AheadDrawn();
            _world.Host.LoadAhead = was;
            _world.GoTo(0, NearX, NearY);
            ulong left = Time.GetTicksMsec();
            AheadWait("ahead_unused", 10_000, () => Time.GetTicksMsec() - left > 3500);
        }));

        // A jump back to it, its blocks freed: the first frame draws what has loaded, then the view fills in.
        _steps.Add((wait, () =>
        {
            for (int i = 0; i < 200; i++) _world.Host.World.Map.ClearUnusedBlocks();
            _world.GoTo(0, AheadAX, AheadAY);
            _world.DrawOnce();
            var (all, first) = _world.Host.ViewBlocks();
            _aheadReport["first_frame_blocks"] = $"{first}/{all}";
            AheadExpect(first * 2 < all, "first_frame_after_jump_loads_part");
            AheadExpect(_world.Host.Loading && _world.Host.AheadPending > 0, "view_says_it_is_loading");
            AheadSettle("ahead_filled");
        }));
        _steps.Add((wait, () =>
        {
            AheadExpect(AheadAllLoaded(), "fills_in");
            var drawn = AheadDrawn();
            _aheadReport["drawn"] = $"at once {atOnce.Land}/{atOnce.Statics}, filled {drawn.Land}/{drawn.Statics}";
            AheadExpect(drawn == atOnce && drawn.Land > 0, "draws_what_loading_at_once_draws");
            loaded = _world.Host.AheadLoaded;
            int frames = 0;
            AheadWait("ahead_rest", 10_000, () => ++frames >= 30);
        }));
        _steps.Add((wait, () =>
        {
            AheadExpect(_world.Host.AheadPending == 0 && _world.Host.AheadLoaded == loaded, "at_rest_loads_nothing");
            _world.GoTo(0, AheadBX, AheadBY);
            _world.DrawOnce();
            AheadExpect(!AheadAllLoaded(), "second_jump_draws_part");
            _world.FinishView();
            AheadExpect(AheadAllLoaded() && !_world.Host.Loading, "finish_loads_the_view");
        }));

        // The first picture with every block on screen has everything: leaves too, which the game leaves out of a block's first
        // frame.
        _steps.Add((wait, () =>
        {
            for (int i = 0; i < 200; i++) _world.Host.World.Map.ClearUnusedBlocks();
            _world.GoTo(0, LeavesX, LeavesY);
            int draws = 0;
            do _world.DrawOnce(); while (_world.Host.PendingOnScreen > 0 && ++draws < 500);
            var first = AheadDrawn();
            _world.DrawOnce();
            var next = AheadDrawn();
            _aheadReport["first_full_picture"] = $"{first.Statics} statics, one frame later {next.Statics}";
            AheadExpect(first == next && first.Statics > 0, "first_full_picture_is_complete");
        }));

        // With the cutaway on, a roof over the centre counts whether its block was there at the jump or came later.
        bool cutaway = false;
        _steps.Add((wait, () =>
        {
            cutaway = _world.Host.CutawayAtCentre;
            _world.Host.CutawayAtCentre = true;
            for (int i = 0; i < 200; i++) _world.Host.World.Map.ClearUnusedBlocks();
            _world.GoTo(0, RoofX, RoofY);
            AheadSettle("ahead_roof");
        }));
        _steps.Add((wait, () =>
        {
            var cold = (_world.Host.Ceiling, _world.Host.RoofsHidden);
            _world.GoTo(0, RoofX - 1, RoofY - 1);
            _world.DrawOnce();
            _world.GoTo(0, RoofX, RoofY);
            _world.DrawOnce();
            var warm = (_world.Host.Ceiling, _world.Host.RoofsHidden);
            _aheadReport["roof"] = $"just loaded {cold}, seen before {warm}";
            AheadExpect(cold == warm && warm.RoofsHidden, "cutaway_finds_a_roof_that_loads_later");
            _world.Host.CutawayAtCentre = cutaway;
            _world.GoTo(home.Facet, home.X, home.Y); // back where the walk left the view
        }));
        AddArrivalSteps(wait); // EditorSmokeWorldDraw.cs
    }
}
#endif
