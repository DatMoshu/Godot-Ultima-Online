#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using Godot;

/// <summary>
/// Text fields sleep until they are typed in. The editor lets the text cursor blink in every field that enters its tree, so the
/// engine wakes each of them in every frame, the hidden ones too: about 1,400 with this plugin's panels, most of them Godot's
/// own. Only the field with the keyboard has a cursor to show. This switches the blinking off in all others, gives it to a
/// field when it gets the keyboard, and gives everything back when the plugin goes. Nothing is saved, no setting changes.
/// </summary>
internal sealed partial class QuietFields : Node
{
    private const double LookEvery = 0.25, SweepEvery = 1;
    private const string BlinkSetting = "text_editor/appearance/caret/caret_blink";

    private readonly Timer _timer = new() { WaitTime = LookEvery, Autostart = true };
    private readonly HashSet<ulong> _quiet = new();
    private double _nodesSeen = -1, _sinceSweep = SweepEvery;
    private LineEdit _awake;

    /// <summary>How many fields sleep now, and what the last look through the tree took (the smoke check).</summary>
    internal int Quiet => _quiet.Count;
    internal double SweepMs { get; private set; }

    public override void _Ready()
    {
        _timer.Timeout += Look;
        AddChild(_timer, false, InternalMode.Front);
    }

    /// <summary>Four times a second: the field with the keyboard blinks, and new nodes are looked through, never while a button is down.</summary>
    internal void Look()
    {
        WakeFocused();
        _sinceSweep += LookEvery;
        double nodes = Performance.GetMonitor(Performance.Monitor.ObjectNodeCount);
        if (nodes == _nodesSeen || _sinceSweep < SweepEvery || Input.GetMouseButtonMask() != 0) return;
        (_nodesSeen, _sinceSweep) = (nodes, 0);
        Sweep();
    }

    private void WakeFocused()
    {
        LineEdit focused = Window.GetFocusedWindow()?.GuiGetFocusOwner() as LineEdit;
        if (ReferenceEquals(focused, _awake)) return;
        if (_awake != null && IsInstanceValid(_awake)) Sleep(_awake);
        _awake = focused;
        if (focused == null) return;
        focused.CaretBlink = Blinks;
        _quiet.Remove(focused.GetInstanceId());
    }

    /// <summary>Every field in the editor but the one in use. A field that was moved in the tree blinks again and is put back to sleep.</summary>
    internal void Sweep()
    {
        ulong start = Time.GetTicksUsec();
        _quiet.Clear();
        foreach (Node node in GetTree().Root.FindChildren("*", nameof(LineEdit), true, false))
            if (node is LineEdit field && !ReferenceEquals(field, _awake)) Sleep(field);
        SweepMs = (Time.GetTicksUsec() - start) / 1000.0;
    }

    private void Sleep(LineEdit field)
    {
        if (field.CaretBlink) field.CaretBlink = false;
        _quiet.Add(field.GetInstanceId());
    }

    private static bool Blinks => EditorInterface.Singleton.GetEditorSettings().GetSetting(BlinkSetting).AsBool();

    public override void _ExitTree()
    {
        _timer.Timeout -= Look;
        bool blinks = Blinks;
        foreach (ulong id in _quiet)
            if (InstanceFromId(id) is LineEdit field && field.IsInsideTree()) field.CaretBlink = blinks;
        _quiet.Clear();
        _awake = null;
    }
}
#endif
