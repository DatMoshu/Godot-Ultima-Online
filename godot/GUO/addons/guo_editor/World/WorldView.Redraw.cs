#if TOOLS
namespace GUO.Editor;

using Godot;

/// <summary>
/// The World tab's frame: draw when the picture would change, rest otherwise (WorldHost.Redraw.cs), and draw the editor's
/// own layers over it only when they change.
/// </summary>
public partial class WorldView
{
    private ulong _minimapRetryAt;
    private bool _minimapStale = true;
    private bool _minimapHadLayers;
    private int _guideStamp;
    private IWorldViewMode _seenViewMode;
    private bool _wasLent;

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
}
#endif
