#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using Godot;

/// <summary>
/// Another way to look at the same world (ADR-0027, view-mode slot). A
/// provider is shown over the 2D view while active and owns its own picking;
/// the depth controls, layer toggles and readout keep working because they
/// only touch <see cref="WorldViewState"/> and the Layers menu. No provider
/// ships in this repository; a companion plugin may register one.
/// </summary>
internal interface IWorldViewMode
{
    /// <summary>The slot's label, e.g. "3D".</summary>
    string Name { get; }

    string Tooltip { get; }

    /// <summary>The control shown over the 2D view while this mode is active.</summary>
    Control Enter(WorldViewState state, WorldHost host);

    /// <summary>Leave the mode: write the centre and zoom back into the state first.</summary>
    void Exit(WorldViewState state);
}

public partial class WorldView
{
    private static readonly List<IWorldViewMode> ViewModes = new();

    /// <summary>Raised when the set of registered view modes changes.</summary>
    private static event Action ViewModesChanged;

    /// <summary>Adds a view mode to every World tab, now or when one is built.</summary>
    internal static void RegisterViewMode(IWorldViewMode mode)
    {
        if (mode == null || ViewModes.Contains(mode)) return;
        ViewModes.Add(mode);
        ViewModesChanged?.Invoke();
    }

    internal static void UnregisterViewMode(IWorldViewMode mode)
    {
        if (!ViewModes.Remove(mode)) return;
        ViewModesChanged?.Invoke();
    }

    internal static IReadOnlyList<IWorldViewMode> RegisteredViewModes => ViewModes;

    private IWorldViewMode _activeMode;
    private Control _activeModeControl;
    private WorldHost.ViewPlace _placeAtMode;

    /// <summary>The view mode in front, or null for the 2D view.</summary>
    internal IWorldViewMode ActiveViewMode => _activeMode;

    /// <summary>Switches to a registered mode, or back to 2D with null.</summary>
    internal void EnterViewMode(IWorldViewMode mode)
    {
        if (mode == _activeMode) return;
        if (_activeMode != null) LeaveViewMode();
        if (mode == null || !ViewModes.Contains(mode) || !_host.IsBooted) { _overlay?.SyncModes(); return; }

        CancelPointer();
        _viewState.Facet = _host.Facet;
        _viewState.CentreX = _host.X;
        _viewState.CentreY = _host.Y;
        _viewState.Zoom = _host.Scene.Camera.Zoom;
        _placeAtMode = _host.Place;
        Control control = mode.Enter(_viewState, _host);
        _activeMode = mode;
        _activeModeControl = control;
        Set2DVisible(false);
        if (control != null)
        {
            _stage.AddChild(control);
            control.SetAnchorsPreset(LayoutPreset.FullRect);
            if (_overlay != null) _stage.MoveChild(control, _overlay.GetIndex());
        }

        _overlay?.SyncModes();
    }

    private void LeaveViewMode()
    {
        IWorldViewMode mode = _activeMode;
        _activeMode = null;
        mode.Exit(_viewState);
        _activeModeControl?.QueueFree();
        _activeModeControl = null;
        Set2DVisible(true);
        GoTo(_viewState.Facet, _viewState.CentreX, _viewState.CentreY);
        // A mode that left the centre alone hands back the point between cells it was given.
        if (_viewState.Facet == _placeAtMode.Facet && _viewState.CentreX == _placeAtMode.X && _viewState.CentreY == _placeAtMode.Y)
        {
            _host.LookBack(_placeAtMode);
        }

        if (_host.IsBooted) _host.Scene.Camera.Zoom = _viewState.Zoom;
        UpdateStatus();
        _overlay?.SyncModes();
    }

    private void Set2DVisible(bool on)
    {
        _container.Visible = on;
        if (_previewLabel != null) _previewLabel.Visible = on;
        if (_chip != null && !on) _chip.Visible = false;
        if (_minimap != null) _minimap.Visible = on && GetToggle("Minimap") != false;
    }

    private void OnViewModesChanged()
    {
        if (_activeMode != null && !ViewModes.Contains(_activeMode)) LeaveViewMode();
        _overlay?.SyncModes();
    }
}
#endif
