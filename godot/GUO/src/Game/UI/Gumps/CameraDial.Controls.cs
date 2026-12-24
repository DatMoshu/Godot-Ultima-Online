// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/camera/CameraDial.Controls.cs.
using System;
#if GODOT
using GUO.Input;
using Key = GUO.Platform.Sdl.SDL.SDL_Keycode;
namespace GUO.Game.UI.Gumps
#else
using ClassicUO.Input;
using ClassicUO.Game.WorldModels;
using Camera = ClassicUO.Game.WorldModels.WorldModelDebugCamera;
using Key = SDL3.SDL.SDL_Keycode;
using Microsoft.Xna.Framework;
namespace ClassicUO.Game.UI.Gumps
#endif
{
    internal sealed partial class CameraDial
    {
        internal enum Snap { None, Line, Spot }

        internal const int Size = 252;
        private const int Centre = Size / 2;
        private const float Radius = 73;
        private const float CompassTilt = 45;
        private const float Sector = 45;
        private static readonly float[] Pitches = { MaxPitch, 45, MathF.Atan(.5f) * (180f / MathF.PI), 8 };

        private bool _dragging;

        private void InitializeDial()
        {
            Width = Height = Size;
            AcceptMouseInput = true;
            CanMove = false;
            SetTooltip("Alt + Left/Right turns the camera. Alt + Up/Down tilts Perspective. Alt + Home restores the original angle.");
        }

        protected override void OnMouseDown(int x, int y, MouseButtonType button)
        {
            if (button != MouseButtonType.Left) return;
#if GODOT
            if (View == null) return;
#endif
            _dragging = true;
            Pick(x, y);
        }

        protected override void OnMouseUp(int x, int y, MouseButtonType button)
        {
            if (button == MouseButtonType.Left) _dragging = false;
        }

        public override void Update()
        {
            base.Update();
            if (!_dragging) return;
            if (!Mouse.LButtonPressed) { _dragging = false; return; }
#if GODOT
            var pointer = GUO.Input.Touch.GumpPresentation.ToLocal(this, Mouse.Position);
#else
            var pointer = Mouse.Position;
#endif
            Pick(pointer.X - ScreenCoordinateX, pointer.Y - ScreenCoordinateY);
        }

        protected override void OnMouseWheel(MouseEventType delta)
        {
            bool up = delta == MouseEventType.WheelScrollUp;
            if (!up && delta != MouseEventType.WheelScrollDown) return;
#if GODOT
            if (View == null) return;
#else
            if (Camera.Perspective)
            {
                WorldModelCameraInput.Wheel(_world, up);
                return;
            }
#endif
            if (up) Client.Game.Scene.Camera.ZoomIn();
            else Client.Game.Scene.Camera.ZoomOut();
        }

        public override bool Contains(int x, int y)
        {
            // Include the minimap's diagonal letter mounts and the four crystal tips.
            // The parent checks the actual case alpha before routing input here.
            int dx = Math.Abs(x - Centre), dy = Math.Abs(y - Centre);
            return base.Contains(x, y) && (dx * dx + dy * dy <= 116 * 116
                || (dx >= 70 && dy >= 70 && dx <= 113 && dy <= 113)
                || dx + dy <= Centre);
        }

        // Equal spacing gives the three stops distinct hit areas. Interpolate between
        // them for free motion, including the shallow band beyond the outer ring.
        private static float RingForPitch(float pitch)
        {
            int i = 0;
            while (i < Pitches.Length - 2 && pitch < Pitches[i + 1]) i++;
            return i + (Pitches[i] - pitch) / (Pitches[i] - Pitches[i + 1]);
        }

        internal static Vector2 MarkerOffset(float yaw, float pitch)
        {
            float angle = (yaw + CompassTilt) * (MathF.PI / 180f);
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * (RingForPitch(pitch) * Radius / 3);
        }

        internal static (float Yaw, float Pitch) Read(Vector2 offset, float yaw, float pitch, bool perspective, Snap snap)
        {
            float distance = offset.Length();
            if (distance > 2)
                yaw = MathF.Atan2(offset.Y, offset.X) * (180f / MathF.PI) - CompassTilt;
            if (snap == Snap.Spot) yaw = MathF.Round(yaw / Sector) * Sector;

            if (perspective)
            {
                float ring = distance * 3 / Radius;
                if (snap != Snap.None) ring = Math.Min(3, MathF.Round(ring));
                int i = Math.Min(2, (int)ring);
                pitch = Math.Max(0, Pitches[i] + (Pitches[i + 1] - Pitches[i]) * (ring - i));
            }
            return ((yaw % 360 + 360) % 360, pitch);
        }

        // A tap advances one stop on a snapped axis. Free axes can also turn continuously.
        internal static (float Yaw, float Pitch) KeyAngles(Key key, float yaw, float pitch,
            bool perspective, Snap snap, float degrees, bool held)
        {
            switch (key)
            {
                case Key.SDLK_LEFT:
                case Key.SDLK_RIGHT:
                    int turn = key == Key.SDLK_LEFT ? -1 : 1;
                    if (snap != Snap.Spot)
                        yaw += turn * degrees;
                    else if (!held)
                        yaw = (MathF.Round(yaw / Sector) + turn) * Sector;
                    break;
                case Key.SDLK_UP when perspective:
                case Key.SDLK_DOWN when perspective:
                    int tilt = key == Key.SDLK_UP ? 1 : -1;
                    if (snap == Snap.None)
                        pitch = Math.Clamp(pitch + tilt * degrees, 0, MaxPitch);
                    else if (!held)
                        pitch = Pitches[Math.Clamp((int)MathF.Round(RingForPitch(pitch)) - tilt, 0, Pitches.Length - 1)];
                    break;
                case Key.SDLK_HOME:
                    yaw = 45;
                    if (perspective)
                        pitch = snap == Snap.None ? 35 : Pitches[(int)MathF.Round(RingForPitch(35))];
                    break;
            }
            return ((yaw % 360 + 360) % 360, pitch);
        }
    }
}
