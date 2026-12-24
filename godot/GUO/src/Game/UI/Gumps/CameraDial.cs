// SPDX-License-Identifier: BSD-2-Clause
using System;
using GUO.Configuration;
using GUO.Game.Scenes;
using GUO.Game.UI.Controls;
using GUO.Renderer;
using GUO.Compat;
using GUO.Renderer.Uohd;

namespace GUO.Game.UI.Gumps
{
    internal sealed partial class CameraDial : Control
    {
        private const float MaxPitch = 80;
        private static WorldView View => Client.Game.GetScene<GameScene>()?.WorldView;
        private static bool Perspective => WorldView.Mode(ProfileManager.CurrentProfile) == WorldProjection.Perspective;
        private readonly Texture2D _marker = UohdGumpArt.Load("Camera/orbit_marker.png");

        internal CameraDial()
        {
            InitializeDial();
        }

        private static void Pick(int x, int y)
        {
            if (View is not { } view) return;
            (view.Yaw, view.Pitch) = Read(new Vector2(x - Centre, y - Centre), view.Yaw,
                view.Pitch, Perspective, CameraPadGump.SnapMode);
        }

        internal static void SnapCurrentView()
        {
            if (CameraPadGump.SnapMode == Snap.None || View is not { } view) return;
            (view.Yaw, view.Pitch) = Read(MarkerOffset(view.Yaw, view.Pitch), view.Yaw,
                view.Pitch, Perspective, CameraPadGump.SnapMode);
        }

        public override bool AddToRenderLists(RenderLists lists, int x, int y, ref float depth)
        {
            if (View is not { } view) return false;
            float layer = depth;
            lists.AddGumpNoAtlas(batcher =>
            {
                var hue = ShaderHueTranslator.GetHueVector(0);
                float pitch = Perspective ? view.Pitch : Pitches[ProfileManager.CurrentProfile.UohdView == 2 ? 2 : 1];
                var centre = new Vector2(x + Centre, y + Centre);
                var at = centre + MarkerOffset(view.Yaw, pitch);
                if (centre.DistanceSquaredTo(at) > 4)
                    batcher.DrawLine(SolidColorTextureCache.GetTexture(new Color(255, 209, 106)), centre, at, hue, 2, layer);
                if (_marker != null)
                    batcher.Draw(_marker, new Vector2(MathF.Round(at.X - _marker.GetWidth() / 2f), MathF.Round(at.Y - _marker.GetHeight() / 2f)), hue, layer);
                else
                    batcher.Draw(SolidColorTextureCache.GetTexture(new Color(255, 209, 106)), new Rectangle((int)at.X - 4, (int)at.Y - 4, 9, 9), hue, layer);
                return true;
            });
            return base.AddToRenderLists(lists, x, y, ref depth);
        }
    }
}
