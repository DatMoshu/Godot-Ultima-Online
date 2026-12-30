// SPDX-License-Identifier: BSD-2-Clause
#if GUO_NO_UOHD
using System.Collections.Generic;
using Godot;
using GUO.Game.GameObjects;

namespace GUO.Renderer.Uohd.Skeletal
{
    internal sealed class AnimationClip
    {
        internal const float FPS = 24f;
        internal int FrameCount => 0;
    }

    internal sealed class BodyStub
    {
        internal readonly Dictionary<byte, AnimationClip> Clips = new();
    }

    internal static class GltfAssetManager
    {
        internal static string Root => null;
        internal static bool HasBody(ushort graphic) => false;
        internal static BodyStub GetBody(ushort graphic) => null;
    }
}

namespace GUO.Renderer.Uohd
{
    internal sealed partial class WorldView
    {
        private bool _useModels;
        private int _modelCount, _gearCount;
        private readonly Dictionary<(Texture2D Texture, bool Emitter), WorldSurface> _skins = new();
        private void BeginModels() { }
        private void FinishModels(ref float nearest, ref GameObject hit) { }
        private void RetireModels() { }
        private void DisposeModels() { }
        internal bool TryDrawModel(Mobile mobile, byte action, ushort hue) => false;
    }
}
#endif