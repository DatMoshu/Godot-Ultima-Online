#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using Godot;

/// <summary>
/// Stable view depth (ADR-0015 amendment): the World view keeps its ceiling at
/// the top of the world while the centre moves, the game's cutaway is an
/// explicit switch, the pointer only changes the hover outline, and the
/// visible range is session state that presets never carry. Castle British on
/// map0, where the ceiling used to jump between centres 1318 and 1320.
/// </summary>
public partial class EditorSmoke
{
    public const string ViewDepthFlag = "--guo-editor-view-depth";

    private readonly Dictionary<string, object> _depthReport = new();
    private List<(int Wait, Action Run)> _depthSteps;
    private int _depthStep, _depthWait;
    private Image _depthCutOff, _depthHover0;
    private int _depthHoverMax;

    private void DepthExpect(bool ok, string what, object detail = null)
    {
        _depthReport[what] = ok;
        if (detail != null) _depthReport[what + "_detail"] = detail;
        if (!ok) _failures.Add("view depth: " + what + (detail != null ? $" ({detail})" : ""));
    }

    private void StepViewDepth()
    {
        if (_depthSteps == null)
        {
            if (!_world.IsBooted)
            {
                if (_frames == 2)
                {
                    EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
                    _world.Visible = true;
                    _world.SetFixedSize(new Vector2I(1600, 900));
                    _world.EnsureBooted();
                }

                if (_elapsed > TimeoutSeconds) { _failures.Add("view depth: the World tab did not boot"); Finish(); }
                return;
            }

            EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
            _world.Visible = true;
            _world.SetFixedSize(new Vector2I(1600, 900));
            _depthSteps = _afterReload ? AfterReloadDepthSteps() : DepthSteps();
            _depthStep = 0; _depthWait = 0;
        }

        if (_depthStep >= _depthSteps.Count)
        {
            _report["view_depth"] = _depthReport;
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

        if (++_depthWait < _depthSteps[_depthStep].Wait) return;
        try { _depthSteps[_depthStep].Run(); }
        catch (Exception ex) { _failures.Add($"view depth step {_depthStep} threw {ex.GetType().Name}: {ex.Message}"); }
        _depthStep++; _depthWait = 0;
    }

    private int DepthSettle => Headless ? 3 : 20;

    private List<(int, Action)> DepthSteps()
    {
        var steps = new List<(int, Action)>();
        WorldViewState state = _world.ViewState;
        steps.Add((DepthSettle, () =>
        {
            _world.Guides.Grid = false; _world.Guides.Altitude = false; _world.Guides.Blocks = false;
            state.ShowAll(); state.Cutaway = false;
            _world.GoTo(0, 1318, 1624);
            DepthExpect(_world.Host.DepthPinAvailable, "world_depth_pin_bound");
        }));

        // Pan: the ceiling stays at the top and roofs stay on at every centre.
        var ceilings = new List<string>();
        bool panOk = true;
        foreach (int x in new[] { 1318, 1320, 1322, 1326, 1330, 1336 })
        {
            int cx = x;
            steps.Add((1, () => _world.GoTo(0, cx, 1624)));
            steps.Add((DepthSettle, () =>
            {
                int c = _world.Host.Ceiling; bool roofs = !_world.Host.RoofsHidden;
                ceilings.Add($"{cx}:{c}{(roofs ? "" : " noroofs")}");
                panOk &= c == 127 && roofs;
            }));
        }
        steps.Add((1, () => DepthExpect(panOk, "pan_keeps_ceiling", string.Join(", ", ceilings))));

        // The game's cutaway, on demand.
        int cutAt1318 = 0, cutAt1320 = 0;
        steps.Add((1, () => _world.GoTo(0, 1320, 1624)));
        steps.Add((DepthSettle, () =>
        {
            _depthCutOff = _world.Capture();
            SaveDepthFrame(_depthCutOff, "cutaway_off_1320");
            state.Cutaway = true;
            _world.GoTo(0, 1318, 1624);
        }));
        steps.Add((DepthSettle, () => { cutAt1318 = _world.Host.Ceiling; _world.GoTo(0, 1320, 1624); }));
        steps.Add((DepthSettle, () =>
        {
            cutAt1320 = _world.Host.Ceiling;
            Image on = _world.Capture();
            SaveDepthFrame(on, "cutaway_on_1320");
            if (on != null && _depthCutOff != null)
            {
                _depthReport["cutaway_frames_differ_px"] = Differ(_depthCutOff, on);
                _depthReport["cutaway_frames_total_px"] = on.GetWidth() * on.GetHeight();
            }

            state.Cutaway = false;
        }));
        steps.Add((DepthSettle, () =>
        {
            int restored = _world.Host.Ceiling;
            DepthExpect(cutAt1318 == 127 && cutAt1320 < 127 && restored == 127, "cutaway_follows_centre",
                $"1318:{cutAt1318} 1320:{cutAt1320} off:{restored}");
        }));

        // Hover: at a fixed centre the pointer only moves the outline.
        if (!Headless)
        {
            var points = new List<Vector2I>();
            for (int i = 0; i < 9; i++) points.Add(new Vector2I(1600 * (2 + (i % 3) * 3) / 10, 900 * (2 + (i / 3) * 3) / 10));
            // Animated art (water, flames) runs on the clock: hold it so only the pointer differs.
            // Zoom 2, as the review measured the outline (two outlines differ per step).
            float zoom = 1f;
            steps.Add((1, () => { zoom = _world.Host.Scene.Camera.Zoom; _world.Host.Scene.Camera.Zoom = 2f; _world.Host.CaptureTicks = 1_000_000; _world.GoTo(0, 1316, 1624); _world.ForcedMouse = points[0]; }));
            steps.Add((DepthSettle, () => { _depthHover0 = _world.Capture(); SaveDepthFrame(_depthHover0, "hover_0"); _depthHoverMax = 0; }));
            for (int i = 1; i < points.Count; i++)
            {
                Vector2I p = points[i];
                steps.Add((1, () => _world.ForcedMouse = p));
                int n = i;
                steps.Add((DepthSettle, () =>
                {
                    Image f = _world.Capture();
                    SaveDepthFrame(f, $"hover_{n}");
                    _depthHoverMax = Math.Max(_depthHoverMax, Differ(_depthHover0, f));
                }));
            }

            steps.Add((1, () => { _world.Host.CaptureTicks = null; _world.Host.Scene.Camera.Zoom = zoom; }));

            steps.Add((1, () => DepthExpect(_depthHoverMax <= 600, "hover_changes_only_outline", $"max {_depthHoverMax} px")));
        }
        else
        {
            _depthReport["hover_changes_only_outline"] = "skipped headless";
        }

        // Off the view, nothing is picked.
        steps.Add((1, () => _world.ForcedMouse = null));
        steps.Add((DepthSettle, () => DepthExpect(_world.Host.Picked == null, "pointer_off_view_picks_nothing",
            _world.Host.Picked?.GetType().Name)));

        // Presets never carry the view state, and old ones that do are ignored.
        steps.Add((1, () =>
        {
            state.SetRange(0, 40);
            _world.SavePresetForSmoke("smoke_depth");
            state.ShowAll();
            _world.LoadPresetForSmoke("smoke_depth");
            bool fresh = state.IsFullRange;
            string path = _world.PresetPathForSmoke;
            using var file = new ConfigFile();
            file.Load(path);
            bool written = file.HasSectionKey("brush:smoke_depth", "Visible Z min") || file.HasSectionKey("brush:smoke_depth", "Ghost roofs");
            file.SetValue("brush:smoke_legacy", "Visible Z min", 10.0);
            file.SetValue("brush:smoke_legacy", "Visible Z max", 30.0);
            file.SetValue("brush:smoke_legacy", "Ghost roofs", true);
            file.SetValue("brush:smoke_legacy", "Lock terrain", true);
            file.Save(path);
            _world.LoadPresetForSmoke("smoke_legacy");
            bool legacy = state.IsFullRange && !state.GhostRoofs && !_world.TerrainLocked;
            DepthExpect(fresh && !written && legacy, "preset_ignores_view_state", $"fresh:{fresh} written:{written} legacy:{legacy}");
            _world.Tool = WorldTool.Select;
        }));

        if (_reloadTest)
        {
            steps.Add((1, () => state.SetRange(0, 40)));
        }

        return steps;
    }

    private List<(int, Action)> AfterReloadDepthSteps() => new()
    {
        (DepthSettle, () =>
        {
            WorldViewState s = _world.ViewState;
            DepthExpect(s.ZMin == 0 && s.ZMax == 40 && _world.Host.MinVisibleZ == 0 && _world.Host.MaxVisibleZ == 40,
                "reload_restores_view_state", $"{s.ZMin}..{s.ZMax}");
            s.ShowAll();
        }),
    };

    private void SaveDepthFrame(Image frame, string name)
    {
        if (frame == null || frame.IsEmpty()) return;
        Directory.CreateDirectory(_out);
        frame.SavePng(Path.Combine(_out, $"view_depth_{name}.png"));
    }

    private static int Differ(Image a, Image b)
    {
        if (a == null || b == null || a.GetSize() != b.GetSize()) return int.MaxValue;
        int n = 0;
        for (int y = 0; y < a.GetHeight(); y++)
            for (int x = 0; x < a.GetWidth(); x++)
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) n++;
        return n;
    }
}
#endif
