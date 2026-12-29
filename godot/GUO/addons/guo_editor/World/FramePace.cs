#if TOOLS
namespace GUO.Editor;

using System;

/// <summary>
/// How long the World tab waits, after a frame is drawn, before the editor reads the input again (WorldView.Pace.cs). The
/// screen takes a picture at every beat, and no frame can end before the beat its picture had to wait for: the earliest of
/// the recent ends marks it. The next input is read so late that a typical frame ends just at the next beat. A frame that
/// ends a little later costs nothing, its picture is due one beat after that. How much earlier to start than a typical
/// frame needs is learnt: a frame that ends late adds to it, one that had to wait takes some away, so about a quarter of
/// the frames end late, and waits that are neither work nor the screen are covered too. A slip smaller than what counts as
/// late would go unseen, so every <see cref="ProbeEvery"/>th frame starts <see cref="ProbeMs"/> earlier: the screen holds it,
/// and it marks the beat anew, or it ends early and brings the beat back. Without a screen to wait for, the pause goes away.
/// </summary>
internal sealed class FramePace
{
    internal const int Frames = 16, First = 4, ProbeEvery = 12;
    internal const double LateMs = 0.3, LateAddsMs = 0.15, WaitTakesMs = 0.05, MissAddsMs = 1, MostLeadMs = 4, ProbeMs = 0.6;

    private readonly double[] _ends = new double[Frames + 1], _work = new double[Frames], _sorted = new double[Frames];
    private int _count, _turn;
    private double _leadMs = 1, _offMs;

    public double PauseMs { get; private set; }

    /// <summary>How much earlier than a typical frame needs the next one starts.</summary>
    public double LeadMs => _leadMs;

    /// <summary>
    /// One frame's end and the pause to take now. <paramref name="endMs"/> is the clock at its end, <paramref name="workMs"/>
    /// what this thread worked since the last pause, <paramref name="screenMs"/> the screen's beat as the system tells it (0: unknown).
    /// </summary>
    public double Next(double endMs, double workMs, double screenMs)
    {
        Array.Copy(_ends, 1, _ends, 0, Frames);
        Array.Copy(_work, 1, _work, 0, Frames - 1);
        _ends[Frames] = endMs;
        _work[Frames - 1] = workMs;
        _count = Math.Min(Frames + 1, _count + 1);
        int gaps = _count - 1;
        if (gaps < First) return PauseMs = 0;

        // The beat's length: what the system says, corrected by what is seen (59.94 told as 60); what is seen when frames come
        // faster than that, or when it is not known. Never longer than told, and without being told always aiming a little
        // shorter: the pause must not keep a rhythm going that only slow frames had caused.
        for (int i = 0; i < gaps; i++) _sorted[i] = _ends[Frames - i] - _ends[Frames - i - 1];
        double gap = Median(gaps);
        bool told = screenMs > 0 && gap > screenMs * 0.95;
        double beatMs = told ? screenMs + _offMs : gap, aimMs = told ? beatMs : gap * 0.97;
        if (beatMs <= 0) return PauseMs = 0;

        double beat = endMs;
        int beats = 0;
        for (int i = Frames - 1; i >= Frames - gaps; i--)
        {
            beats += Math.Max(1, (int)Math.Round((_ends[i + 1] - _ends[i]) / beatMs));
            beat = Math.Min(beat, _ends[i] + beats * beatMs);
        }

        if (told && gap < screenMs * 1.05)
        {
            double seen = (endMs - _ends[Frames - gaps]) / beats;
            _offMs = Math.Clamp(_offMs + (seen - beatMs) / 100, -0.0015 * screenMs, 0.0015 * screenMs);
        }

        bool missed = endMs - _ends[Frames - 1] > 1.5 * beatMs;
        _leadMs = Math.Clamp(_leadMs + (missed ? MissAddsMs : endMs - beat > LateMs ? LateAddsMs : -WaitTakesMs), 0, MostLeadMs);

        int works = Math.Min(_count, Frames);
        Array.Copy(_work, Frames - works, _sorted, 0, works);
        double probe = ++_turn % ProbeEvery == 0 ? ProbeMs : 0;
        return PauseMs = Math.Clamp(beat + aimMs - Median(works) - _leadMs - probe - endMs, 0, beatMs);
    }

    /// <summary>The next frame starts a new measure. What was learnt about the frames and the screen stays.</summary>
    public void Reset()
    {
        PauseMs = 0;
        _count = 0;
    }

    private double Median(int count)
    {
        Array.Sort(_sorted, 0, count);
        return _sorted[count / 2];
    }
}
#endif
