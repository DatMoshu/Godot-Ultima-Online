#if TOOLS
namespace GUO.Editor;

using System.Linq;
using Godot;

// Text fields sleep until they are typed in (QuietFields.cs): what the editor pays for fields nobody uses.
public partial class EditorSmoke
{
    private void AddQuietFieldSteps(int wait)
    {
        var field = new LineEdit { Name = "SmokeField" };
        int Awake() => GetTree().Root.FindChildren("*", nameof(LineEdit), true, false).Count(n => n.IsProcessingInternal());
        QuietFields own = null;

        _steps.Add((wait, () =>
        {
            SpeedExpect(Awake() == 0, "text_fields_sleep");
            AddChild(own = new QuietFields());
            _speedReport["text_fields"] = own.Found;
            _speedReport["text_fields_ms"] = own.SweepMs;
            GD.Print($"[GUO smoke] {own.Found} text fields sleep, looked through in {own.SweepMs:0.0} ms");
            SpeedExpect(own.Found > 500, "text_fields_are_found");
            AddChild(field);
            SpeedExpect(!field.CaretBlink && !field.IsProcessingInternal(), "a_new_field_sleeps_at_once");
            field.GrabFocus();
        }));
        _steps.Add((wait, () =>
        {
            // The headless editor has no focused window, so only an editor on a screen can show the waking.
            own.WakeFocused();
            if (Window.GetFocusedWindow() != null) SpeedExpect(field.CaretBlink, "the_field_in_use_blinks");
            field.ReleaseFocus();
            own.WakeFocused();
            SpeedExpect(!field.CaretBlink, "it_sleeps_again_afterwards");
            own.Free();
            SpeedExpect(field.CaretBlink && Awake() == own.Found + 1, "the_blinking_comes_back_without_the_helper");
            field.Free();
            AddChild(new QuietFields()); // the plugin's own has lost its work to this check: this one stays instead
        }));
    }
}
#endif
