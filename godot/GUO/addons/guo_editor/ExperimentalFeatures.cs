#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>
/// Editor tools that are not finished. They are off, and out of the tabs and panels, until the user turns one on in GUO > Experimental.
/// Runs a tool started (smoke, tour, screen capture) have them all on, so their checks keep running.
/// </summary>
public static class ExperimentalFeatures
{
    public const string Pixelorama = "pixelorama", FitLab = "fit_lab", StaticStudio = "static_studio";

    public static readonly (string Id, string Label, string Tip)[] All =
    {
        (Pixelorama, "Pixelorama tab", "The pixel art editor inside its own tab. Windows only; it is downloaded separately."),
        (FitLab, "Fit Lab panel", "Fits worn items to walking bodies. Downloads about 1 GB the first time."),
        (StaticStudio, "StaticStudio panel", "Makes new artwork for one static with a local image generator."),
    };

    /// <summary>An id and whether it is on now; raised on the main thread.</summary>
    public static event Action<string, bool> Changed;

    private static string Key(string id) => $"guo/experimental/{id}";

    public static bool Scripted => EditorSmoke.OutDirFromArgs() != null || EditorTour.OutDirFromArgs() != null || EditorSmoke.ArgValue(EditorScreens.Flag) != null
        || Array.IndexOf(OS.GetCmdlineUserArgs(), "--spritemotion-smoke") >= 0 || Array.IndexOf(OS.GetCmdlineUserArgs(), "--guo-pixelorama-probe") >= 0;

    public static bool Enabled(string id)
    {
        if (Scripted) return true;
        EditorSettings settings = EditorInterface.Singleton.GetEditorSettings();
        return settings.HasSetting(Key(id)) && settings.GetSetting(Key(id)).AsBool();
    }

    public static void Set(string id, bool on)
    {
        if (!Scripted) EditorInterface.Singleton.GetEditorSettings().SetSetting(Key(id), on);
        Changed?.Invoke(id, on);
    }

    /// <summary>Shows or hides a main tab's button. A hidden tab that is in front gives way to the World tab.</summary>
    public static void ShowTab(string tab, bool show)
    {
        Button button = GodotUi.All<Button>(GodotUi.Base).FirstOrDefault(b => b.ToggleMode && b.Text == tab && b.GetParent() is HBoxContainer);
        if (button == null) return;
        bool front = button.ButtonPressed;
        button.Visible = show;
        if (!show && front) EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
    }
}
#endif
