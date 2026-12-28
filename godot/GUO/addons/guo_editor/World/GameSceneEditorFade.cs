#if TOOLS
namespace GUO.Game.Scenes;

internal partial class GameScene
{
    // A reloaded object starts invisible and is first drawn after the next fade step, up to ALPHA_TIME later.
    // After an editor edit the next frame takes that step, so the edit is in it however quick the edit was.
    internal void EditorFadeStepNow() => _alphaTimer = 0;
}
#endif
