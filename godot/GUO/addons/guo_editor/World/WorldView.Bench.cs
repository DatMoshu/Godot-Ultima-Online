#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// What the map benchmark (MapBench/EditorMapBench) needs of the view: its
/// viewport and input control, the workspace focus Tab gives, and the floating
/// controls it hides for a run. Nothing here changes what the view does.
/// </summary>
public partial class WorldView
{
    internal SubViewport BenchViewport => _viewport;

    internal SubViewportContainer BenchContainer => _container;

    /// <summary>The map gets the whole workspace, as Tab does, or gets it back.</summary>
    internal void BenchFocusWorkspace(bool on)
    {
        if (_focusMode != on) ToggleWorkspaceFocus();
    }

    /// <summary>
    /// Makes the controls floating over the map invisible (overlay, readout, legend; the minimap through its menu
    /// item), and returns an action that puts them back. They stay in the tree, so the view behaves as before.
    /// </summary>
    internal Action BenchHideChrome()
    {
        var hidden = new System.Collections.Generic.List<(CanvasItem Item, Color Was)>();
        foreach (CanvasItem item in new CanvasItem[] { _overlay, _readout, _chip })
        {
            if (item == null) continue;
            hidden.Add((item, item.Modulate));
            item.Modulate = new Color(1, 1, 1, 0);
        }

        bool? minimap = GetToggle("Minimap");
        if (minimap == true) SetToggle("Minimap", false);

        return () =>
        {
            foreach ((CanvasItem item, Color was) in hidden)
            {
                if (IsInstanceValid(item)) item.Modulate = was;
            }

            if (minimap == true) SetToggle("Minimap", true);
        };
    }
}
#endif
