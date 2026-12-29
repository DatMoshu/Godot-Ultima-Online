#if TOOLS
namespace GUO.Editor;

using System;
using Godot;

/// <summary>
/// Text fields sleep until they are typed in. The editor lets the text cursor blink in every field that enters its tree, so the
/// engine wakes each of them in every frame, the hidden ones too: about 1,400 with this plugin's panels, most of them Godot's
/// own. Only the field with the keyboard has a cursor to show. This switches the blinking off in all others, gives it to a
/// field when it gets the keyboard, and gives everything back when the plugin goes. Nothing is saved, no setting changes.
/// </summary>
internal sealed partial class QuietFields : Node
{
    private const double LookEvery = 0.25;
    private const string BlinkSetting = "text_editor/appearance/caret/caret_blink";

    private readonly Timer _timer = new() { WaitTime = LookEvery, Autostart = true };
    private SceneTree _tree;
    private LineEdit _awake;

    /// <summary>The fields that were there at the start, and what the one look through the whole tree took (the smoke check).</summary>
    internal int Found { get; private set; }
    internal double SweepMs { get; private set; }

    public override void _Ready()
    {
        _timer.Timeout += WakeFocused;
        AddChild(_timer, false, InternalMode.Front);
        _tree = GetTree();
        _tree.NodeAdded += PutToSleep; // it comes after the node's own start, which switches the blinking on
        ulong start = Time.GetTicksUsec();
        Found = SetAll(false);
        SweepMs = (Time.GetTicksUsec() - start) / 1000.0;
    }

    /// <summary>Four times a second: the field that has the keyboard now blinks, the one that had it sleeps.</summary>
    internal void WakeFocused()
    {
        LineEdit focused = Window.GetFocusedWindow()?.GuiGetFocusOwner() as LineEdit;
        if (ReferenceEquals(focused, _awake)) return;
        if (_awake != null && IsInstanceValid(_awake)) _awake.CaretBlink = false;
        _awake = focused;
        if (focused != null) focused.CaretBlink = Blinks;
    }

    private static void PutToSleep(Node node)
    {
        if (node is LineEdit field) field.CaretBlink = false;
    }

    private int SetAll(bool blinks)
    {
        int count = 0;
        foreach (Node node in _tree.Root.FindChildren("*", nameof(LineEdit), true, false))
        {
            if (node is not LineEdit field) continue;
            field.CaretBlink = blinks;
            count++;
        }

        return count;
    }

    private static bool Blinks => EditorInterface.Singleton.GetEditorSettings().GetSetting(BlinkSetting).AsBool();

    public override void _ExitTree()
    {
        _timer.Timeout -= WakeFocused;
        _tree.NodeAdded -= PutToSleep;
        SetAll(Blinks);
        _awake = null;
    }
}
#endif
