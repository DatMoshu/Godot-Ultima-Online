#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// What the World view shows in height: the visible Z range, the game's
/// indoor cutaway and ghost roofs. Editor session state (ADR-0015, Stable view
/// depth): mirrored into the editor's meta so an assembly reload brings it
/// back, never written to a world project, a brush preset or disk.
/// </summary>
internal sealed class WorldViewState
{
    public const int Bottom = -128, Top = 127;
    private const string Meta = "guo_world_view_state";

    private int _zMin = Bottom, _zMax = Top;
    private bool _cutaway, _ghostRoofs;

    /// <summary>Raised after any value changed.</summary>
    public event Action Changed;

    public int ZMin => _zMin;
    public int ZMax => _zMax;
    public bool IsFullRange => _zMin == Bottom && _zMax == Top;

    /// <summary>The last range that was not full, for "back to my slice".</summary>
    public (int Min, int Max)? LastCustom { get; private set; }

    // Where the view looks, for a view mode handing back to 2D (WorldViewModeSlot).
    public int Facet { get; set; }
    public int CentreX { get; set; }
    public int CentreY { get; set; }
    public float Zoom { get; set; } = 1f;

    public bool Cutaway { get => _cutaway; set { if (_cutaway != value) { _cutaway = value; Raise(); } } }
    public bool GhostRoofs { get => _ghostRoofs; set { if (_ghostRoofs != value) { _ghostRoofs = value; Raise(); } } }

    /// <summary>Sets the range, clamped to -128..127, with min never above max.</summary>
    public void SetRange(int min, int max)
    {
        min = Math.Clamp(min, Bottom, Top);
        max = Math.Clamp(max, Bottom, Top);
        if (min > max)
        {
            (min, max) = (max, min);
        }

        if (min == _zMin && max == _zMax)
        {
            return;
        }

        _zMin = min;
        _zMax = max;
        if (!IsFullRange)
        {
            LastCustom = (min, max);
        }

        Raise();
    }

    /// <summary>Moves one end, pushing the other along so min stays at or below max.</summary>
    public void SetMin(int min) { min = Math.Clamp(min, Bottom, Top); SetRange(min, Math.Max(min, _zMax)); }

    public void SetMax(int max) { max = Math.Clamp(max, Bottom, Top); SetRange(Math.Min(_zMin, max), max); }

    public void ShowAll() => SetRange(Bottom, Top);

    private void Raise()
    {
        Save();
        Changed?.Invoke();
    }

    public void Save()
    {
        if (EditorInterface.Singleton == null)
        {
            return;
        }

        var d = new Godot.Collections.Dictionary
        {
            ["min"] = _zMin, ["max"] = _zMax, ["cutaway"] = _cutaway, ["ghost"] = _ghostRoofs,
        };
        if (LastCustom is (int a, int b))
        {
            d["last_min"] = a;
            d["last_max"] = b;
        }

        EditorInterface.Singleton.SetMeta(Meta, d);
    }

    /// <summary>Reads the session's state back; a new session starts at full range.</summary>
    public void Load()
    {
        if (EditorInterface.Singleton == null || !EditorInterface.Singleton.HasMeta(Meta))
        {
            return;
        }

        Godot.Collections.Dictionary d = EditorInterface.Singleton.GetMeta(Meta).AsGodotDictionary();
        int Get(string k, int fallback) => d.ContainsKey(k) ? d[k].AsInt32() : fallback;
        _zMin = Math.Clamp(Get("min", Bottom), Bottom, Top);
        _zMax = Math.Clamp(Get("max", Top), _zMin, Top);
        _cutaway = d.ContainsKey("cutaway") && d["cutaway"].AsBool();
        _ghostRoofs = d.ContainsKey("ghost") && d["ghost"].AsBool();
        LastCustom = d.ContainsKey("last_min") ? (Get("last_min", Bottom), Get("last_max", Top)) : null;
        Changed?.Invoke();
    }
}
#endif
