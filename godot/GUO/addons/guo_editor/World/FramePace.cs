#if TOOLS
namespace GUO.Editor;

using System;

/// <summary>
/// How long the World tab waits, after a frame is drawn, before the editor reads the input again (WorldView.Pace.cs). The
/// screen takes a picture at every beat, and a frame that is ready too early waits for the beat with input it has already
/// read. So the pause is made so long that the frame is ready when the beat comes.
/// Only a frame that waited for the screen shows where the beat is: it ended with it. How long a frame takes beside its work
/// when nobody waits for the screen is what most frames show. While many wait, every <see cref="LateEvery"/>th starts
/// <see cref="LateMs"/> later on purpose and shows it. Whoever took longer has waited. The next frame starts as much before the
/// next beat as a frame typically needs, and a little lead earlier. The lead grows while no frame waits and shrinks when one
/// does, so that one frame in six waits, enough to keep sight of the beat. The beat may tremble and the work may vary.
/// When no frame waits for long, or every one does, the screen has another rhythm or none. Then there is no pause until frames
/// have waited one after the other: they end one beat apart.
/// A pause also uses up the time that hides a dear frame now and then. When the screen misses a picture, and soon another one,
/// the pause gets shorter at once, by twice as much each time. Calm frames give that back; where this turns out to be too
/// early, the next try takes twice as long. One miss alone is a hiccup and changes nothing.
/// </summary>
internal sealed class FramePace
{
    internal const int Works = 16, Gaps = 8, LateEvery = 8, Lost = 96, Soon = 60, Calm = 300, MostCalm = 9600; // frames
    internal const double LateMs = 1, WaitedMs = 0.3, EarlierMs = 0.02, LaterMs = 0.1, ManyWait = 0.4, LeastLeadMs = -1;

    private readonly double[] _work = new double[Works], _rest = new double[Works], _gaps = new double[Gaps], _idle = new double[3], _sorted = new double[Works];
    private int _works, _gapsSeen, _idles, _turn, _alike, _sinceMiss = Soon, _calm, _calmNeeded = Calm;
    private double _beat = double.NaN, _beatMs, _end = double.NaN, _otherMs = 0.5, _leadMs, _spareMs, _waiting = 1;
    private bool _waited, _fits, _late, _gaveBack;

    public double PauseMs { get; private set; }

    /// <summary>How much earlier than a typical frame needs the next one starts; below 0, later.</summary>
    public double LeadMs => _leadMs;

    /// <summary>How much shorter the pause is because the screen missed pictures.</summary>
    public double SpareMs => _spareMs;

    /// <summary>What a frame takes beside its work when nobody waits for the screen.</summary>
    public double OtherMs => _otherMs;

    /// <summary>
    /// One frame's end and the pause to take now. <paramref name="startMs"/> and <paramref name="endMs"/> are the clock when the
    /// last pause was over and now, <paramref name="workMs"/> what this thread worked in between, <paramref name="screenMs"/>
    /// the screen's beat as the system tells it (0: unknown).
    /// </summary>
    public double Next(double startMs, double endMs, double workMs, double screenMs)
    {
        _work[_turn % Works] = workMs;
        _works = Math.Min(Works, _works + 1);
        double idle = Math.Max(0, endMs - startMs - workMs), gap = endMs - _end;
        _end = endMs;
        _rest[_turn % Works] = idle;
        if (_late) LearnOther(idle);
        else if (_works == Works) _otherMs = Math.Min(_otherMs, Typical(_rest, Works));
        double waitedMs = idle - _otherMs;
        bool waited = waitedMs > WaitedMs;
        if (waited && _waited && PauseMs == 0) LearnBeat(gap, screenMs); // a pause makes a rhythm of its own
        _waited = waited;
        _waiting += ((waited ? 1 : 0) - _waiting) / LateEvery;
        if (PauseMs > 0)
        {
            _alike = waited == _fits ? _alike + 1 : 0;
            _fits = waited;
            if (_alike > Lost && _spareMs == 0) (_beat, _gapsSeen, _alike, _leadMs) = (double.NaN, 0, 0, 0);
        }


        if (_gapsSeen < Gaps) return PauseMs = Take(0, false); // the screen's rhythm comes first
        if (waited)
        {
            // The frame ended with the beat, give or take the screen's trembling.
            double off = double.IsNaN(_beat) ? double.MaxValue : endMs - _beat - Math.Round((endMs - _beat) / _beatMs) * _beatMs;
            _beat = Math.Abs(off) > 2 ? endMs : endMs - off * 0.75;
            _leadMs = Math.Max(LeastLeadMs, _leadMs - Math.Clamp(waitedMs / 4, LaterMs, 0.3));
        }
        else if (!double.IsNaN(_beat))
        {
            // It ended after the last beat, whenever that was.
            _beat = Math.Min(endMs, _beat + Math.Floor((endMs - _beat) / _beatMs + 0.25) * _beatMs);
            _leadMs = Math.Min(_beatMs / 8, _leadMs + EarlierMs);
        }

        // Too late without its pause as well, or with a whole beat of work: not the pause's fault.
        KeepSpare(PauseMs > 0 && gap > 1.5 * _beatMs && workMs < _beatMs);
        if (double.IsNaN(_beat)) return PauseMs = Take(0, false);
        bool late = _spareMs == 0 && (_idles == 0 || (_waiting > ManyWait && (_turn + 1) % LateEvery == 0));
        return PauseMs = Take(_beat + _beatMs - Typical(_work, _works) - _otherMs - _leadMs - _spareMs + (late ? LateMs : 0) - endMs, late);
    }

    private double Take(double pauseMs, bool late)
    {
        _turn++;
        _late = late && pauseMs > 0;
        return Math.Clamp(pauseMs, 0, _beatMs > 0 ? _beatMs : 0);
    }

    // A frame that started late has most likely not waited. While the pause is cut short none does.
    private void LearnOther(double idle)
    {
        if (_idles == 0) (_idle[0], _idle[1], _idle[2]) = (idle, idle, idle);
        _idle[_idles++ % 3] = idle;
        _otherMs = Typical(_idle, 3);
    }

    // Two frames in a row that waited ended one beat apart. What the system tells is more exact, when it fits.
    private void LearnBeat(double gap, double screenMs)
    {
        if (_gapsSeen >= Gaps) return;
        _gaps[_gapsSeen] = gap;
        if (++_gapsSeen < Gaps) return;
        double seen = Typical(_gaps, Gaps);
        _beatMs = Math.Abs(seen - screenMs) < 0.05 * screenMs ? screenMs : seen;
    }

    // missed: the screen went without a new picture.
    private void KeepSpare(bool missed)
    {
        bool again = missed && _sinceMiss < Soon;
        _sinceMiss = missed ? 0 : _sinceMiss + 1;
        _calm++;
        if (again)
        {
            if (_gaveBack) _calmNeeded = Math.Min(MostCalm, _calmNeeded * 2);
            _gaveBack = false;
            _spareMs = Math.Min(_beatMs, Math.Max(1, _spareMs * 2));
            _calm = 0;
        }
        else if (_calm >= _calmNeeded && (_spareMs > 0 || _gaveBack))
        {
            if (_gaveBack) _calmNeeded = Math.Max(Calm, _calmNeeded / 2); // the last try held
            _gaveBack = _spareMs > 0;
            _spareMs = _spareMs > 1 ? _spareMs / 2 : 0;
            _calm = 0;
        }
    }

    /// <summary>The world came to rest or went out of sight: the beat is found again. What was learnt about frames and screen stays.</summary>
    public void Reset()
    {
        (PauseMs, _beat, _end) = (0, double.NaN, double.NaN);
        (_works, _alike, _waited, _late) = (0, 0, false, false);
    }

    /// <summary>Another screen: nothing learnt so far holds.</summary>
    public void Forget()
    {
        Reset();
        (_beatMs, _otherMs, _leadMs, _spareMs, _waiting) = (0, 0.5, 0, 0, 1);
        (_gapsSeen, _idles, _calm, _calmNeeded, _gaveBack) = (0, 0, 0, Calm, false);
    }

    private double Typical(double[] values, int count)
    {
        Array.Copy(values, _sorted, count);
        Array.Sort(_sorted, 0, count);
        return _sorted[count / 2];
    }
}
#endif
