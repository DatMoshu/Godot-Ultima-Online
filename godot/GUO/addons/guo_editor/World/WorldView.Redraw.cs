#if TOOLS
namespace GUO.Editor;

using Godot;

/// <summary>
/// The World tab's frame: draw when the picture would change, rest otherwise (WorldHost.Redraw.cs), and draw the editor's
/// own layers over it only when they change. While the map is dragged or painted, the editor's low-processor sleep is lifted.
/// </summary>
public partial class WorldView
{
    // The sleep between frames while the map is dragged or painted, in place of the editor's low-processor setting.
    private const int DragSleepUsec = 1000;
    private int _sleepBeforeDrag = -1;
    private ulong _minimapRetryAt;
    private bool _minimapStale = true;
    private bool _minimapHadLayers;
    private int _guideStamp;
    private IWorldViewMode _seenViewMode;
    private bool _wasLent;
    private bool _couldDraw = true;

    /// <summary>True while the low-processor sleep is lifted for a drag (the benchmark holds its own pace otherwise).</summary>
    internal bool DragPaceHeld => _sleepBeforeDrag >= 0;

    private bool Dragging => _pointerButton != MouseButton.None
        && (_painting || _pointerDragged || (_pointerPan && _pointerButton != MouseButton.Right));

    private void DrawIfChanged(Vector2I size, Vector2I? mouse)
    {
        _host.Tick();
        bool draw = _host.NeedsDraw(size, mouse);
        if (draw)
        {
            _host.Draw(_canvas, size, mouse);
            _lastDrawMouse = mouse;
        }
        else
        {
            _host.Rest();
        }

        RefreshMinimap(draw, size);
    }

    /// <summary>A window back from being minimised may have lost what its targets held: the view draws once.</summary>
    internal void NoticeWindow(bool canDraw)
    {
        if (canDraw && !_couldDraw) _host.Invalidate();
        _couldDraw = canDraw;
    }

    // Another view mode was in front, or another tab had the view: what is on screen may be theirs.
    private void NoticeHandBack()
    {
        if (ReferenceEquals(_activeMode, _seenViewMode) && !_wasLent) return;
        _seenViewMode = _activeMode;
        _wasLent = false;
        _host.Invalidate();
    }

    private void RefreshMinimap(bool worldDrawn, Vector2I size)
    {
        if (_minimap == null || !_minimap.Visible) return;
        bool layers = _mapLayers.AnyOn;   // a layer can change on its own (the live feed)
        ulong now = Godot.Time.GetTicksMsec();
        bool retry = !_minimap.HasImage && now >= _minimapRetryAt;   // the radar is not ready yet
        if (!(worldDrawn || layers || _minimapHadLayers || _minimapStale || retry)) return;
        _minimapHadLayers = layers;
        _minimapStale = false;
        _minimapRetryAt = now + 250;
        _minimap.Update(_host, RadarSource, size, _host.Scene.Camera.Zoom);
    }

    // The guides are drawn over the cells around the camera: again when the world was, or when their own state changed.
    private void RefreshGuides(bool worldDrawn)
    {
        int stamp = _guides.StateStamp();
        if (!worldDrawn && stamp == _guideStamp) return;
        _guideStamp = stamp;
        _guides.QueueRedraw();
    }

    private void HoldDragPace()
    {
        if (!Dragging)
        {
            RestoreDragPace();
            return;
        }

        int sleep = OS.LowProcessorUsageModeSleepUsec;
        if (_sleepBeforeDrag >= 0 || sleep <= DragSleepUsec) return;
        _sleepBeforeDrag = sleep;
        OS.LowProcessorUsageModeSleepUsec = DragSleepUsec;
    }

    // The user's own setting back. The editor sets it anew when its window loses or gains focus; that wins.
    private void RestoreDragPace()
    {
        if (_sleepBeforeDrag < 0) return;
        if (OS.LowProcessorUsageModeSleepUsec == DragSleepUsec) OS.LowProcessorUsageModeSleepUsec = _sleepBeforeDrag;
        _sleepBeforeDrag = -1;
    }

    public override void _ExitTree() => RestoreDragPace();
}
#endif
