#if TOOLS
namespace GUO.Game.Scenes;

internal partial class GameScene
{
    // A loaded object starts invisible and gets its opacity at the next fade step, up to ALPHA_TIME later. The World view
    // steps in every frame and without fading (Profile.UseObjectsFading), so whatever loads is fully there in the first frame
    // that draws it.
    internal void EditorFadeStepNow() => _alphaTimer = 0;
}
#endif
