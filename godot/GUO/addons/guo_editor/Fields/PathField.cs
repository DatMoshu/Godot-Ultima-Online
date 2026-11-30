#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// A text box for a file or folder path with a browse button at its right end.
/// Typing and pressing Enter (or leaving the box) commits; the browse button
/// opens a file dialog filtered as <see cref="Filters"/> says. <see cref="Committed"/>
/// fires with the new text whenever it changes.
/// </summary>
public partial class PathField : HBoxContainer
{
    private readonly LineEdit _edit;
    private readonly Button _browse;
    private string _committed = "";

    /// <summary>Raised with the new path when a commit changes it (empty when cleared).</summary>
    public event Action<string> Committed;

    /// <summary>Folders instead of files.</summary>
    public bool Folder { get; set; }

    /// <summary>File dialog filters, as <c>"*.png"</c> or <c>"*.png;PNG images"</c>.</summary>
    public string[] Filters { get; set; } = Array.Empty<string>();

    /// <summary>The dialog's title.</summary>
    public string DialogTitle { get; set; } = "Choose a file";

    /// <summary>The last dialog opened (for the smoke check).</summary>
    internal FileDialog LastDialog { get; private set; }

    public LineEdit Edit => _edit;

    public string Text
    {
        get => _committed;
        set
        {
            _committed = value ?? "";
            _edit.Text = _committed;
        }
    }

    public string Placeholder
    {
        get => _edit.PlaceholderText;
        set => _edit.PlaceholderText = value;
    }

    public bool Editable
    {
        get => _edit.Editable;
        set
        {
            _edit.Editable = value;
            _browse.Disabled = !value;
        }
    }

    public PathField()
    {
        _edit = new LineEdit { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClearButtonEnabled = true };
        _edit.TextSubmitted += _ => Commit();
        _edit.FocusExited += Commit;
        AddChild(_edit);
        _browse = new Button { Text = "…", TooltipText = "Browse", FocusMode = FocusModeEnum.All };
        _browse.Pressed += OpenDialog;
        AddChild(_browse);
    }

    public override void _Ready()
    {
        _browse.AccessibilityName = Folder ? "Browse for a folder" : "Browse for a file";
        if (_edit.TooltipText.Length == 0) _edit.TooltipText = TooltipText;
    }

    /// <summary>Takes what is typed in the box as the path.</summary>
    public void Commit()
    {
        string now = _edit.Text.Trim();
        if (now == _committed) return;
        _committed = now;
        Committed?.Invoke(now);
    }

    /// <summary>Opens the file dialog on the current path.</summary>
    public void OpenDialog()
    {
        var dialog = new FileDialog
        {
            FileMode = Folder ? FileDialog.FileModeEnum.OpenDir : FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Title = DialogTitle,
        };
        foreach (string f in Filters)
        {
            string[] parts = f.Split(';', 2);
            dialog.AddFilter(parts[0], parts.Length > 1 ? parts[1] : "");
        }

        if (_committed.Length > 0) dialog.CurrentPath = _committed;
        void Take(string path)
        {
            _edit.Text = path;
            Commit();
            dialog.QueueFree();
        }

        dialog.FileSelected += Take;
        dialog.DirSelected += Take;
        dialog.Canceled += dialog.QueueFree;
        AddChild(dialog);
        LastDialog = dialog;
        dialog.PopupCenteredRatio(0.8f);
    }
}
#endif
