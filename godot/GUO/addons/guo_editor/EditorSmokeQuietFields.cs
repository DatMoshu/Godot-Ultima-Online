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
            AddChild(own = new QuietFields());
            own.Sweep();
            _speedReport["fields_asleep"] = own.Quiet;
            _speedReport["fields_sweep_ms"] = own.SweepMs;
            GD.Print($"[GUO smoke] {own.Quiet} text fields sleep, looked through in {own.SweepMs:0.0} ms, awake: {Awake()}");
            SpeedExpect(own.Quiet > 500 && Awake() == 0, "text_fields_sleep");
            AddChild(field);
            SpeedExpect(field.CaretBlink && field.IsProcessingInternal(), "a_new_field_would_blink");
            own.Sweep();
            SpeedExpect(!field.CaretBlink && !field.IsProcessingInternal(), "a_new_field_is_put_to_sleep");
            field.GrabFocus();
        }));
        _steps.Add((wait, () =>
        {
            // The headless editor has no focused window, so only an editor on a screen can show the waking.
            own.Look();
            if (Window.GetFocusedWindow() != null) SpeedExpect(field.CaretBlink, "the_field_in_use_blinks");
            field.ReleaseFocus();
            own.Look();
            SpeedExpect(!field.CaretBlink, "it_sleeps_again_afterwards");
            own.Free();
            SpeedExpect(field.CaretBlink, "the_blinking_comes_back_with_the_helper_gone");
            field.Free();
        }));
    }
}
#endif
