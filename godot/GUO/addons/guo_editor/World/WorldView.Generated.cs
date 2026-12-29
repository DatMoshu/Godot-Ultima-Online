#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using Godot;

/// <summary>The World tab showing a map from the map maker: look around, change nothing, go back.</summary>
public partial class WorldView
{
    private PanelContainer _generatedBar;
    private Label _generatedTitle;
    private string _projectBefore;
    private WorldHost.ViewPlace _placeBefore;
    private Func<int, Image> _radarBefore;
    private Image _generatedRadar;
    private bool _focusForGenerated;

    public bool ShowingGenerated => _host.ShowingGenerated;

    /// <summary>Goes back to the map maker's tab.</summary>
    public Action BackToMapMaker;

    /// <summary>Shows a finished map's files at a cell. False, with the reason in the status line, when it cannot.</summary>
    public bool ShowGenerated(string folder, string title, Vector2I size, Vector2I cell)
    {
        if (!EnsureBooted()) return false;
        try
        {
            if (!ShowingGenerated)
            {
                _projectBefore = _host.Project?.Root;
                _placeBefore = _host.Place;
                _radarBefore = RadarSource;
            }
            ResetMapContext();
            _editor.Clear();
            _host.OpenGenerated(folder, size.X, size.Y);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            LeaveGenerated();
            _status.Text = $"That map could not be shown: {e.Message}";
            return false;
        }
        _generatedRadar = Radar(Path.Combine(Path.GetDirectoryName(folder.TrimEnd('\\', '/')) ?? "", "preview.png"), _radarBefore?.Invoke(0));
        if (_generatedRadar != null) RadarSource = facet => facet == 0 ? _generatedRadar : _radarBefore?.Invoke(facet);
        Minimap?.Invalidate(0, new List<int> { 0 });
        BuildGeneratedBar();
        _generatedTitle.Text = title;
        _generatedBar.Visible = true;
        // Nothing can be edited here, so the brushes make room.
        if (!_focusMode) { ToggleWorkspaceFocus(); _focusForGenerated = true; }
        GoTo(0, cell.X, cell.Y);
        return true;
    }

    /// <summary>Puts the client's own map, the project and the place back.</summary>
    public void LeaveGenerated()
    {
        if (!EndGenerated()) return;
        if (_projectBefore != null) OpenProject(_projectBefore);
        GoTo(_placeBefore.Facet, _placeBefore.X, _placeBefore.Y);
        _host.LookBack(_placeBefore);
    }

    /// <summary>Takes the generated map away; opening a project does this too. False when there was none.</summary>
    private bool EndGenerated()
    {
        if (_generatedBar != null) _generatedBar.Visible = false;
        if (_focusForGenerated && _focusMode) ToggleWorkspaceFocus();
        _focusForGenerated = false;
        if (!ShowingGenerated) return false;
        ResetMapContext();
        _host.CloseGenerated();
        RadarSource = _radarBefore;
        Minimap?.Invalidate(0, new List<int> { 0 });
        return true;
    }

    // The minimap reads one pixel per few tiles of a whole facet; the rest of the facet is empty.
    private static Image Radar(string preview, Image like)
    {
        if (!File.Exists(preview)) return null;
        Image.Format format = like?.GetFormat() ?? Image.Format.Rgb8;   // the minimap reuses its texture
        using Image picture = Image.LoadFromFile(preview);
        if (picture == null || picture.IsEmpty()) return null;
        int step = MapPanel.Stride;
        picture.Convert(format);
        picture.Resize(picture.GetWidth() / step, picture.GetHeight() / step, Image.Interpolation.Nearest);
        Image whole = Image.CreateEmpty(7168 / step, 4096 / step, false, format);
        whole.BlitRect(picture, new Rect2I(Vector2I.Zero, picture.GetSize()), Vector2I.Zero);
        return whole;
    }

    private void BuildGeneratedBar()
    {
        if (_generatedBar != null) return;
        _generatedBar = new PanelContainer { Name = "GeneratedMapBar" };
        var fill = new StyleBoxFlat { BgColor = new Color("2b4a63") };
        fill.SetContentMarginAll(6);
        _generatedBar.AddThemeStyleboxOverride("panel", fill);
        var row = new HBoxContainer();
        _generatedTitle = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        row.AddChild(new Label { Text = "Generated map, view only" });
        row.AddChild(_generatedTitle);
        var back = new Button { Text = "Back to the map maker" };
        back.Pressed += () => BackToMapMaker?.Invoke();
        row.AddChild(back);
        var leave = new Button { Text = "Return to my world" };
        leave.Pressed += LeaveGenerated;
        row.AddChild(leave);
        _generatedBar.AddChild(row);
        AddChild(_generatedBar);
        MoveChild(_generatedBar, 0);
    }
}
#endif
