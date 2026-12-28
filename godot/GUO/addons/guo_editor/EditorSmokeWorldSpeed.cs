#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using GUO.Game.GameObjects;

/// <summary>
/// The World view's work per frame stays bounded: the layer switches are applied to a block once, not every frame. At map0
/// Britain, 1496,1628. Part of the whole walk, and alone with <c>--world-speed</c> (a scratch world project).
/// </summary>
public partial class EditorSmoke
{
    public const string SpeedFlag = "--guo-editor-world-speed";

    private const int SpeedX = 1496, SpeedY = 1628;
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
        _steps.Add((wait, () => SpeedExpect(probe?.AllowedToDraw == true, "switch_back_restores")));
    }
}
#endif
