#if TOOLS
namespace GUO.Editor;

using Godot;
using GUO.Game;

/// <summary>The finished view, for whatever reads it, when blocks load ahead over several frames (WorldHost.Ahead.cs).</summary>
public partial class WorldView
{
    // Objects fade in 25 alpha per step, so 11 steps reach full opacity; one spare.
    private const int FadeSteps = 12;

    /// <summary>One frame now, without waiting for the editor's next one (for the checks).</summary>
    internal void DrawOnce()
    {
        if (_canvas != null && _viewport != null)
        {
            _host.Draw(_canvas, _viewport.Size, _lastDrawMouse);
        }
    }

    /// <summary>
    /// Before the view's pixels are read: if it was still loading, load every block, draw again, and step the game clock
    /// until what just loaded has faded in.
    /// </summary>
    internal void FinishView()
    {
        if (_canvas == null || _viewport == null || !_host.FinishLoading())
        {
            return;
        }

        uint? clock = _host.CaptureTicks;
        uint now = (uint)Time.GetTicksMsec();
        for (uint step = 1; step <= FadeSteps; step++)
        {
            _host.CaptureTicks = now + step * (Constants.ALPHA_TIME + 1u);
            _host.Draw(_canvas, _viewport.Size, _lastDrawMouse);
        }

        _host.CaptureTicks = clock;
        RenderingServer.ForceDraw(swapBuffers: false);
    }
}
#endif
