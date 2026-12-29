#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// Text fields sleep until they are typed in. The editor lets the text cursor blink in every field that enters its tree, so the
/// engine wakes each of them in every frame, the hidden ones too: about 1,400 with this plugin's panels, most of them Godot's
/// own. Only the field with the keyboard has a cursor to show. This switches the blinking off in all others, gives it to a
/// field when it gets the keyboard, and gives everything back when the plugin goes. Nothing is saved, no setting changes. A
/// field whose cursor does not blink still shows it. The fields of a scene that is open for editing are not touched: they
/// belong to that scene, and a change would be saved with it. The engine leaves them alone too.
/// </summary>
internal sealed partial class QuietFields : Node
{
    private const double LookEvery = 0.25;
    private const string BlinkSetting = "text_editor/appearance/caret/caret_blink";

    private readonly Timer _timer = new() { WaitTime = LookEvery, Autostart = true };
    private SceneTree _tree;
    // A field nobody sees. When it blinks, the engine has switched the blinking on again everywhere: a cursor setting changed.
    private readonly LineEdit _probe = new() { Visible = false };
    private LineEdit _awake;

    /// <summary>The fields that were there at the start, and what the one look through the whole tree took (the smoke check).</summary>
    internal int Found { get; private set; }
    internal double SweepMs { get; private set; }

    public override void _Ready()
    {
        _timer.Timeout += Look;
        AddChild(_timer, false, InternalMode.Front);
        _tree = GetTree();
        _tree.NodeAdded += PutToSleep; // it comes after the node's own start, which switches the blinking on
        AddChild(_probe, false, InternalMode.Front);
        ulong start = Time.GetTicksUsec();
        Found = SetAll(false);
        SweepMs = (Time.GetTicksUsec() - start) / 1000.0;
    }

    /// <summary>Four times a second: the field that has the keyboard now blinks, the one that had it sleeps.</summary>
    internal void Look()
    {
        if (_probe.CaretBlink)
        {
            _awake = null;
            SetAll(false);
        }

        LineEdit focused = Window.GetFocusedWindow()?.GuiGetFocusOwner() as LineEdit;
        if (focused != null && focused.IsPartOfEditedScene()) focused = null;
        if (ReferenceEquals(focused, _awake)) return;
        if (_awake != null && IsInstanceValid(_awake)) _awake.CaretBlink = false;
        _awake = focused;
        if (focused != null) focused.CaretBlink = Blinks;
    }

    // Not static: while one helper takes over from another, each has a signal connection of its own.
    private void PutToSleep(Node node)
    {
        if (node is LineEdit field && !field.IsPartOfEditedScene()) field.CaretBlink = false;
    }

    private int SetAll(bool blinks)
    {
        int count = 0;
        foreach (Node node in _tree.Root.FindChildren("*", nameof(LineEdit), true, false))
        {
            if (node is not LineEdit field || field.IsPartOfEditedScene()) continue;
            field.CaretBlink = blinks;
            count++;
        }

        return count;
    }

    private static bool Blinks => EditorInterface.Singleton.GetEditorSettings().GetSetting(BlinkSetting).AsBool();

    public override void _ExitTree()
    {
        _timer.Timeout -= Look;
        _tree.NodeAdded -= PutToSleep;
        SetAll(Blinks);
        _awake = null;
    }
}
#endif
