#if TOOLS
namespace GUO.Editor;

using Godot;

/// <summary>
/// Lends the game view to another tab. The editor runs one game world, so the Admin tab does not start a second one: it takes
/// this view while it is in front, and gives it back, place, zoom and layers included, when it is not.
/// </summary>
public partial class WorldView
{
    private GodotObject _lentTo;
    private (WorldHost.ViewPlace Place, float Zoom) _placeAtLend;
    private bool _objectsAtLend;

    /// <summary>True while another tab shows the game view.</summary>
    public bool Lent => _lentTo != null;

    internal Node2D Canvas => _canvas;

    /// <summary>The lent view's picture.</summary>
    internal Texture2D Picture => _viewport.GetTexture();

    /// <summary>Gives the lent view the borrower's size, in pixels.</summary>
    internal void FitTo(Vector2I size)
    {
        if (Lent && _viewport.Size != size) _viewport.Size = size;
    }

    /// <summary>
    /// Lends the game view to <paramref name="holder"/>, which draws it and shows its <see cref="Picture"/>. The view itself stays
    /// here: its render targets do not survive leaving the tree. Null, with the reason, when the world cannot start.
    /// </summary>
    internal WorldHost LendTo(GodotObject holder, out string problem)
    {
        problem = null;
        if (_lentTo == holder) return _host;
        if (Lent) TakeBack();
        if (!EnsureBooted())
        {
            problem = _host.Error ?? _data?.Error ?? "The game files are still loading.";
            return null;
        }

        LeaveGenerated();
        CancelPointer();
        _placeAtLend = (_host.Place, _host.Scene.Camera.Zoom);
        _objectsAtLend = _objects.Visible;
        _objects.Visible = false;   // the project's plans are not on the server
        _guides.Visible = _modeNode.Visible = false;
        _host.MinVisibleZ = -128;
        _host.MaxVisibleZ = 127;
        _host.GhostRoofs = false;
        _host.ShowLand = _host.ShowStatics = _host.ShowMultis = _host.ShowRoofs = true;
        _lentTo = holder;
        _container.Stretch = false;   // so the borrower sets the size
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        return _host;
    }

    /// <summary>Puts the game view back as it was. Nothing happens when it is not lent.</summary>
    internal void TakeBack()
    {
        if (!Lent) return;
        _lentTo = null;
        if (!IsInstanceValid(_viewport)) return;
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible;
        _container.Stretch = true;
        if (!_host.IsBooted) return;
        LiveObjects.Smooth = false;
        LiveObjects.Clear(_host.World);
        _host.GoTo(_placeAtLend.Place.Facet, _placeAtLend.Place.X, _placeAtLend.Place.Y);
        _host.LookBack(_placeAtLend.Place);
        _host.Scene.Camera.Zoom = _placeAtLend.Zoom;
        _host.ShowLand = GetToggle("Land") ?? true;
        _host.ShowStatics = GetToggle("Statics") ?? true;
        _host.ShowMultis = GetToggle("Multis") ?? true;
        _host.ShowRoofs = GetToggle("Roofs") ?? true;
        _objects.Visible = _objectsAtLend;
        _guides.Visible = _modeNode.Visible = true;
        ApplyViewState();
        _lastDrawMouse = null;
    }
}
#endif
