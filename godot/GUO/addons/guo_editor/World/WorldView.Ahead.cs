#if TOOLS
namespace GUO.Editor;

using Godot;

/// <summary>The finished view, for whatever reads it, when blocks load ahead over several frames (WorldHost.Ahead.cs).</summary>
public partial class WorldView
{
    /// <summary>One frame now, without waiting for the editor's next one (for the checks).</summary>
    internal void DrawOnce()
    {
        if (_canvas != null && _viewport != null)
        {
            _host.Draw(_canvas, _viewport.Size, _lastDrawMouse);
        }
    }

    /// <summary>
    /// Before the view's pixels are read: load every block, draw what the picture on screen is behind on, and have the engine
    /// render it. It draws in real time, so a capture leaves no clock behind; the editor's view does not fade objects, so one
    /// step of the game shows them in full.
    /// </summary>
    internal void FinishView()
    {
        if (_canvas == null || _viewport == null)
        {
            return;
        }

        bool loaded = _host.FinishLoading();
        if (loaded || _host.NeedsDraw(_viewport.Size, _lastDrawMouse))
        {
            // What one draw brings in (a mesh, a render target) shows in the next.
            for (int i = 0; i <= WorldHost.SettleDraws; i++)
            {
                _host.Draw(_canvas, _viewport.Size, _lastDrawMouse);
            }
        }

        if (_host.DrawNotRendered)
        {
            RenderingServer.ForceDraw(swapBuffers: false);
        }
    }
}
#endif
