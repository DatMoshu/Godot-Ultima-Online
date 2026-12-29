#if TOOLS
namespace GUO.Editor;

using System;

/// <summary>
/// How long the World tab waits, after a frame is drawn, before the editor reads the input again (WorldView.Pace.cs). The
/// screen takes a picture at every beat, and a frame that is ready too early waits for the beat with input it has already
/// read. So the pause is made so long that the frame is ready when the beat comes: the earliest of the recent frames' ends
/// marks the beats, and the next frame starts as much before the next one as a typical frame works, plus a lead.
/// The lead is learnt from the waiting itself: the time a frame took without working. Every <see cref="LateEvery"/>th frame
/// starts <see cref="LateMs"/> later on purpose, which costs nothing, and shows how long that is when nobody waits for the
/// screen. A frame that took longer has waited: the next one starts a little later, otherwise a little earlier, so that about
/// one frame in five waits, enough to keep sight of the beat. The beat may tremble and the work may vary.
/// A pause also uses up the time that hides a dear frame now and then. So when the screen misses a picture that it would have
/// had without the pause, the pause gets shorter at once, by twice as much each time, and only a long calm time gives that back.
/// Without a screen to wait for, the pause goes away.
/// </summary>
internal sealed class FramePace
{
    internal const int Frames = 16, First = 4, LateEvery = 8, Calm = 300, MostCalm = 9600;
    internal const double LateMs = 1, WaitedMs = 0.25, EarlierMs = 0.02, LaterMs = 0.08, LeastLeadMs = -1, MostLeadMs = 4;

    private readonly double[] _ends = new double[Frames + 1], _work = new double[Frames], _sorted = new double[Frames], _idle = { 0.5, 0.5, 0.5 };
    private int _count, _turn, _calm, _calmNeeded = Calm;
    private double _leadMs = 1, _offMs, _spareMs, _beat = double.NaN, _slipMs;

    public double PauseMs { get; private set; }

    /// <summary>How much earlier than a typical frame needs the next one starts; below 0, later.</summary>
    public double LeadMs => _leadMs;

    /// <summary>How much shorter the pause is because the screen missed pictures.</summary>
    public double SpareMs => _spareMs;

    /// <summary>
    /// One frame's end and the pause to take now. <paramref name="startMs"/> and <paramref name="endMs"/> are the clock when the
    /// last pause was over and now, <paramref name="workMs"/> what this thread worked in between, <paramref name="screenMs"/>
    /// the screen's beat as the system tells it (0: unknown).
    /// </summary>
    public double Next(double startMs, double endMs, double workMs, double screenMs)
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

        LearnLead(Math.Max(0, endMs - startMs - workMs), endMs - beat);

        // A frame that worked for a whole beat itself is late with or without a pause. Frames that all end a little later
        // than the one before lose a picture too, only slowly: then the beat seems to wander off.
        double last = endMs - _ends[Frames - 1];
        int passed = Math.Max(1, (int)Math.Round(last / beatMs));
        _slipMs = double.IsNaN(_beat) ? 0 : Math.Max(0, _slipMs + beat - _beat - passed * beatMs);
        _beat = beat;
        bool missed = last > 1.5 * beatMs && workMs < beatMs, slipped = told && _slipMs > beatMs / 3;
        if (missed || slipped) _slipMs = 0;
        KeepSpare(PauseMs > 0 && (missed || slipped), beatMs);

        int works = Math.Min(_count, Frames);
        Array.Copy(_work, Frames - works, _sorted, 0, works);
        double late = ++_turn % LateEvery == 0 ? LateMs : 0;
        return PauseMs = Math.Clamp(beat + aimMs - Median(works) - _leadMs - _spareMs + late - endMs, 0, beatMs);
    }

    // idle: what the frame took without working. The middle one of the last three frames that started late is what every
    // frame takes; more than that was waiting for the screen. after: how long after the beat it ended; far off learns faster.
    private void LearnLead(double idle, double after)
    {
        if (_turn > 0 && _turn % LateEvery == 0)
        {
            _idle[_turn / LateEvery % 3] = idle;
            return;
        }

        double most = Math.Max(_idle[0], Math.Max(_idle[1], _idle[2])), least = Math.Min(_idle[0], Math.Min(_idle[1], _idle[2]));
        double waited = idle - (_idle[0] + _idle[1] + _idle[2] - most - least);
        double step = waited > WaitedMs ? -Math.Clamp(waited / 4, LaterMs, 0.5) : Math.Clamp((after - 1.5) / 8, EarlierMs, 0.3);
        _leadMs = Math.Clamp(_leadMs + step, LeastLeadMs, MostLeadMs);
    }

    // missed: the screen went without a new picture, and the pause was to blame.
    private void KeepSpare(bool missed, double beatMs)
    {
        if (missed)
        {
            _spareMs = Math.Min(beatMs, Math.Max(1, _spareMs * 2));
            _calm = 0;
        }
        else if (_spareMs > 0 && ++_calm >= _calmNeeded)
        {
            _spareMs = _spareMs > 1 ? _spareMs / 2 : 0;
            _calm = 0;
            _calmNeeded = Math.Min(MostCalm, _calmNeeded * 2);
        }
    }

    /// <summary>The next frame starts a new measure. What was learnt about the frames and the screen stays.</summary>
    public void Reset()
    {
        PauseMs = _slipMs = 0;
        _beat = double.NaN;
        _count = 0;
    }

    /// <summary>Another screen: nothing learnt so far holds.</summary>
    public void Forget()
    {
        Reset();
        (_leadMs, _offMs, _spareMs) = (1, 0, 0);
        (_calm, _calmNeeded) = (0, Calm);
    }

    private double Median(int count)
    {
        Array.Sort(_sorted, 0, count);
        return _sorted[count / 2];
    }
}
#endif
