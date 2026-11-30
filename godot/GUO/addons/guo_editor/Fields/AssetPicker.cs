#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// The browse window behind an <see cref="AssetField"/>'s search button: the
/// UO Assets grid for the field's kind, opened on the current value. A
/// double-click or "Use selected" picks; Escape leaves the field as it was.
/// </summary>
public static class AssetPicker
{
    public static AcceptDialog Open(Node host, AssetPickKind kind, EditorData data, int current, Action<int> picked) =>
        Open(host, kind, new[] { kind }, data, current, (_, id) => picked(id));

    /// <summary>The last browse window opened, for the smoke.</summary>
    internal static AcceptDialog Last { get; private set; }

    /// <summary>The grid inside the last browse window, for the smoke.</summary>
    internal static GridPanel LastPanel { get; private set; }

    /// <summary>
    /// A browse window locked to <paramref name="kinds"/>: it opens with the
    /// search empty and focused and the current value selected; typing
    /// filters, Down enters the list, Enter picks, Escape leaves the field as
    /// it was. <paramref name="picked"/> gets the kind shown at the pick.
    /// </summary>
    public static AcceptDialog Open(Node host, AssetPickKind kind, AssetPickKind[] kinds, EditorData data, int current, Action<AssetPickKind, int> picked)
    {
        GridPanel panel = kind switch
        {
            AssetPickKind.Gump => new GumpPanel(),
            AssetPickKind.Static or AssetPickKind.Land => new ArtPanel(),
            AssetPickKind.Hue => new HuePanel(),
            AssetPickKind.Sound or AssetPickKind.Music => new SoundPanel(),
            AssetPickKind.Cliloc => new ClilocPanel(),
            _ => new MultiPanel(),
        };
        panel.MinimumGridHeight = 320;
        panel.PickerMode = true;

        string noun = AssetCatalog.Noun(kind);
        var dialog = new AcceptDialog
        {
            Title = $"Choose a {noun}",
            Size = (Vector2I)(new Vector2(860, 600) * EditorInterface.Singleton.GetEditorScale()),
            OkButtonText = "Use selected",
            DialogHideOnOk = false,
        };
        host.AddChild(dialog);
        panel.Attach(data);
        dialog.AddChild(panel);

        bool done = false;
        void Close()
        {
            if (done)
            {
                return;
            }

            done = true;
            dialog.Hide();
            panel.Shutdown();
            dialog.QueueFree();
        }

        void Choose(int id)
        {
            Close();
            AssetPickKind shown = panel.ShownKind ?? kind;
            AssetCatalog.Remember(shown, id);
            picked(shown, id);
        }

        panel.Activated += Choose;
        dialog.Confirmed += () =>
        {
            if (panel.Selected is int id)
            {
                Choose(id);
            }
        };
        dialog.Canceled += Close;
        dialog.PopupCentered();
        Last = dialog;
        LastPanel = panel;

        void Fill()
        {
            if (panel is ArtPanel art)
            {
                art.SelectKind(kind == AssetPickKind.Land);
            }
            else if (panel is SoundPanel sound)
            {
                sound.SelectKind(kind == AssetPickKind.Music);
            }

            panel.LockKinds(kinds);
            panel.OnDataLoaded();
            panel.RevealId(current);
            if (panel.SearchInput.IsVisibleInTree()) panel.SearchInput.GrabFocus();
            panel.SearchInput.CallDeferred(Control.MethodName.GrabFocus);
        }

        if (data?.IsLoaded == true)
        {
            Fill();
        }
        else if (data != null)
        {
            data.Loaded += Fill;
            dialog.TreeExiting += () => data.Loaded -= Fill;
        }

        return dialog;
    }
}
#endif
