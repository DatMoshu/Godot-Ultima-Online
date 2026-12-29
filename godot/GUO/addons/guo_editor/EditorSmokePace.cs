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

    // Movements of 100 frames with rests between them, on a screen with three picture buffers: after a rest the first frames
    // find free ones and come faster than the screen. Its beat trembles, and a frame is held up now and then.
    private static (double Waited, double Spare, int Missed) PlayRests(double beat)
    {
        var pace = new FramePace();
        var chance = new Random(5);
        double end = 0, pause = 0, shown = 0, before = 0, waited = 0;
        int missed = 0, counted = 0;
        for (int i = 0; i < 3000; i++)
        {
            int frame = i % 100;
            if (frame == 0)
            {
                pace.Reset();
                (end, pause) = (end + 700, 0);
            }

            double start = end + pause + (pause > 0 ? 0.1 : 0), work = 3.3 + chance.NextDouble();
            double ready = start + work + 0.45 + (i % 500 == 250 ? 12 : 0), got = Math.Max(ready, before + chance.NextDouble());
            double due = Math.Max(Math.Ceiling((got + 6) / beat) * beat, shown + beat);
            if (frame > 0 && due - shown > beat * 1.5) missed++;
            (before, shown, end) = (shown, due, got);
            pause = pace.Next(start, end, work, beat);
            if (frame < 20) continue;
            waited += got - ready;
            counted++;
        }

        return (waited / counted, pace.SpareMs, missed);
    }

    // As recorded on a hand-held: what a frame takes beside its work varies a little, and for 20 frames in 300 the graphics
    // card is busy with something else and takes 3 ms more. What was learnt then must not stay. The first frame after a start
    // on purpose too late may be the worst of all. Returns the average wait once each of these is 80 frames past.
    private static double PlayBusyCard(double beat, double first)
    {
        var pace = new FramePace();
        var chance = new Random(3);
        double end = 0, pause = 0, shown = 0, before = 0, waited = 0;
        int counted = 0, late = 0;
        for (int i = 0; i < 6000; i++)
        {
            double start = end + pause + (pause > 0 ? 0.1 : 0), work = 3.1 + chance.NextDouble() * (i % 900 < 450 ? 0.5 : 2);
            double other = 0.35 + chance.NextDouble() * 0.3 + (i % 300 >= 280 ? 3 : 0);
            if (pause > 0 && late++ == 0) other = first;
            double ready = start + work + other, got = Math.Max(ready, before + chance.NextDouble());
            (before, end) = (shown, got);
            shown = Math.Max(Math.Ceiling((got + 6) / beat) * beat, shown + beat);
            pause = pace.Next(start, end, work, beat);
            if (i % 300 is < 80 or >= 280 || i < 300) continue;
            waited += got - ready;
            counted++;
        }

        return waited / counted;
    }

    // The first frames of an editor that is still starting, as recorded on a hand-held (when the frame started and ended, and its
    // work): they end anyhow. After them comes an even movement; returns how long its frames wait.
    private static double PlayStart(double beat)
    {
        (double Start, double End, double Work)[] first =
        {
            (0, 100, 80.7), (110, 133, 18.7), (134.2, 147.7, 11.3), (147.9, 167.6, 17.5), (560, 626, 58.9), (630.6, 641.1, 7), (642.5, 651.5, 6.8),
            (651.7, 660.1, 6.3), (660.3, 664.3, 3.4), (699.6, 737, 31), (737.3, 741.4, 2.6), (741.6, 744.7, 2.6), (932.1, 941.6, 3.6), (3449, 3589.4, 126.3),
            (3590, 3643.3, 48.9), (3647.2, 3653.1, 4.4), (3667.8, 3674.6, 4.2), (3683.1, 3690.6, 5.3), (3695, 3709.1, 12.4), (3713.9, 3719.8, 4.2),
        };
        var pace = new FramePace();
        double end = 0, pause = 0, waited = 0;
        foreach (var f in first) pause = pace.Next(f.Start, end = f.End, f.Work, beat);
        double shown = end, before = end;
        const int frames = 600, counted = 300;
        for (int i = 0; i < frames; i++)
        {
            double ready = end + pause + 3.3 + 0.45, got = Math.Max(ready, before);
            (before, shown, end) = (shown, Math.Max(Math.Ceiling((got + 6) / beat) * beat, shown + beat), got);
            pause = pace.Next(ready - 3.75, end, 3.3, beat);
            if (i >= frames - counted) waited += (got - ready) / counted;
        }

        return waited;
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

        var rests = PlayRests(beat);
        SpeedExpect(rests is { Waited: < 0.3, Spare: 0, Missed: 0 }, "pause_is_right_again_after_a_rest");

        SpeedExpect(PlayBusyCard(beat, 0.5) < 0.4 && PlayBusyCard(beat, beat) < 0.4, "pause_comes_back_after_a_busy_graphics_card");

        SpeedExpect(PlayStart(beat) < 0.4, "pause_learns_nothing_from_a_busy_start");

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
