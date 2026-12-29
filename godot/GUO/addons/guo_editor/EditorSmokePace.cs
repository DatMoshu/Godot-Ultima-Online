#if TOOLS
namespace GUO.Editor;

using System;

// The pause after a frame (World/FramePace.cs), played against a screen: it takes a picture at every beat, has two picture
// buffers, and needs some time to draw and show what it was given.
public partial class EditorSmoke
{
    private readonly record struct PacePlay(double Pause, double Waited, double Every, int Missed);

    // Averages over the last 100 frames; Missed counts the beats without a new picture after the first 100 frames.
    private static PacePlay PlayPace(double beat, double told, Func<int, double> work, double other = 0, double show = 6, Func<int, bool> limited = null, int frames = 500, double trembles = 0)
    {
        const int last = 100;
        var pace = new FramePace();
        var chance = new Random(11);
        double start = 0, end = 0, pause = 0, shown = 0, waited = 0, pauses = 0, since = 0;
        int missed = 0;
        for (int i = 0; i < frames; i++)
        {
            bool screen = limited?.Invoke(i) ?? true;
            start = end + pause + (pause > 0 ? 0.1 : 0); // a sleep ends a little late
            double ready = start + work(i) * 0.9 + other;
            double got = screen ? Math.Max(ready, shown + trembles * chance.NextDouble()) : ready;
            end = got + work(i) * 0.1;
            double due = screen ? Math.Max(Math.Ceiling((end + show) / beat) * beat, shown + beat) : end;
            if (screen && i >= last && due - shown > beat * 1.5) missed++;
            shown = due;
            pause = pace.Next(start, end, work(i), told);
            if (i == frames - last - 1) since = end;
            if (i < frames - last) continue;
            waited += (got - ready) / last;
            pauses += pause / last;
        }

        return new PacePlay(pauses, waited, (end - since) / last, missed);
    }

    private void CheckFramePace()
    {
        const double beat = 1000 / 60.0;
        PacePlay even = PlayPace(beat, beat, _ => 3);
        SpeedExpect(even is { Waited: < 0.5, Pause: > 12.5, Missed: 0 } && Math.Abs(even.Every - beat) < 0.02, "pause_ends_just_before_the_beat");

        var random = new Random(7);
        double[] uneven = new double[500];
        for (int i = 0; i < uneven.Length; i++) uneven[i] = 3 + random.NextDouble() * 1.5 + (i % 40 == 0 ? 4 : 0);
        PacePlay rough = PlayPace(beat, beat, i => uneven[i]);
        SpeedExpect(rough is { Waited: < 1.5, Pause: > 11, Missed: 0 }, "pause_copes_with_uneven_frames");

        bool covered = true;
        for (int tenths = 0; tenths <= 30; tenths++)
        {
            PacePlay steady = PlayPace(beat, beat, _ => 3, other: tenths / 10.0), shaky = PlayPace(beat, beat, i => uneven[i], other: tenths / 10.0);
            covered &= steady is { Waited: < 0.8, Missed: 0 } && Math.Abs(steady.Every - beat) < 0.02 && shaky is { Waited: < 1.8, Missed: 0 };
        }

        SpeedExpect(covered, "pause_covers_waits_that_are_not_the_screen");

        PacePlay dearer = PlayPace(beat, beat, i => i < 300 ? 3 : 7);
        SpeedExpect(dearer is { Waited: < 1, Missed: 0 } && Math.Abs(dearer.Pause - (even.Pause - 4)) < 0.7, "pause_follows_dearer_frames");

        // A dear frame now and then on a screen that needs long to show it: the pause must learn it from a miss or two, on any
        // screen, and not forget it. And waits longer than the lead can cover must not let the picture slip beat by beat.
        int most = 0;
        foreach (double hz in new[] { 40.0, 60, 120, 144 })
        {
            double t = 1000 / hz, dear = Math.Min(11, t * 0.85);
            most = Math.Max(most, PlayPace(t, t, i => i % 20 == 0 ? dear : 3, show: t * 0.7, frames: 2000).Missed);
            most = Math.Max(most, PlayPace(t, t, _ => 2, other: t * 0.4, show: t * 0.4, frames: 2000).Missed);
        }

        SpeedExpect(most <= 6, "pause_backs_off_when_pictures_are_missed");

        PacePlay slow = PlayPace(beat, beat, _ => 18);
        PacePlay again = PlayPace(beat, beat, i => i < 200 ? 28 : 3);
        SpeedExpect(slow.Pause < 0.01, "no_pause_when_frames_are_too_slow");
        SpeedExpect(again is { Waited: < 0.5, Pause: > 12.5 } && Math.Abs(again.Every - beat) < 0.02, "pause_does_not_keep_a_slow_rhythm");

        PacePlay unknown = PlayPace(beat, 0, _ => 3), free = PlayPace(beat, 0, _ => 3, limited: i => i < 50, frames: 1500);
        SpeedExpect(unknown is { Waited: < 0.7, Pause: > 12, Missed: 0 } && free.Every < 4, "pause_goes_away_without_a_screen_limit");

        PacePlay fast = PlayPace(1000 / 144.0, beat, _ => 2, show: 2), odd = PlayPace(1001 / 60.0, beat, _ => 3);
        SpeedExpect(fast is { Pause: > 3, Missed: 0 } && Math.Abs(fast.Every - 1000 / 144.0) < 0.05, "pause_fits_a_screen_faster_than_told");
        PacePlay slower = PlayPace(25, beat, _ => 3);
        SpeedExpect(odd is { Waited: < 0.7, Missed: 0 } && slower.Missed == 0 && Math.Abs(slower.Every - 25) < 0.05, "pause_fits_a_screen_slower_than_told");
    }
}
#endif
