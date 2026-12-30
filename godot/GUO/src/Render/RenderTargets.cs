// SPDX-License-Identifier: BSD-2-Clause
//
// Ported from ClassicUO's ClassicUO.Renderer/RenderTargets.cs (BSD-2-Clause).
// The structure, the field names and the composition order are upstream's.
// Two things could not come across and are marked PORT DEVIATION below.

using System;
using Godot;
using GUO.Compat;

namespace GUO.Renderer
{
    public partial class RenderTargets
    {
        // PORT DEVIATION (GUO): skip LightRenderTarget SubViewport pass and
        // full-screen transparent light composite when classic lights are off
        // and no realtime/speed light override is active; GUO_SKIP_INACTIVE_LIGHT_PASS=0 disables.
        internal static readonly bool SkipInactiveLightPass =
            System.Environment.GetEnvironmentVariable("GUO_SKIP_INACTIVE_LIGHT_PASS") != "0";

        // PORT DEVIATION (GUO): skip tiled window background draw when the opaque
        // world rectangle covers the full window; GUO_SKIP_OCCLUDED_BG=0 disables.
        internal static readonly bool SkipOccludedBackground =
            System.Environment.GetEnvironmentVariable("GUO_SKIP_OCCLUDED_BG") != "0";

        private RenderTarget2D _uiRenderTarget;
        private RenderTarget2D _lightRenderTarget;
        private RenderTarget2D _worldRenderTarget;
        private RenderTarget2D _lastTrackedLightTarget;
        private bool _lightTargetDirty = true;
        private bool _classicLightsActive = true;

        private Rectangle _gameWindowOnScreen;
        private Rectangle _gameWindowAfterDPI;
        private Rectangle _gameWorldSceneOnScreen;
        private Rectangle _gameWorldSceneAfterDPI;

        private Func<Vector3> _lightsHue;
        private Func<BlendState> _lightsBlendState;

        private Texture2D _background;

        // PORT DEVIATION (GUO): true while the profile's canvas background
        // (CanvasBackground, ADR-0016) is drawing under this canvas, in
        // which case upstream's tile must not be drawn over it.
        private Func<bool> _backgroundReplaced;

        public RenderTarget2D UiRenderTarget { get => _uiRenderTarget; }
        public RenderTarget2D LightRenderTarget { get => _lightRenderTarget; }
        public RenderTarget2D WorldRenderTarget { get => _worldRenderTarget; }

        // PORT DEVIATION (GUO): Realtime lights (ADR-0039) draw their own
        // light texture; set, it is blended in place of the classic target.
        public Texture2D LightOverride { get; set; }
        // PORT DEVIATION (GUO): the realtime field's ambient, set with LightOverride.
        // Only the Glow preset reads it, to bloom local light, not the daylight floor.
        internal Vector3 LightOverrideAmbient;
        // PORT DEVIATION (GUO): ADR-0048 defers the light branch election until
        // this frame's surface/light transaction succeeds; fallback stays classic.
        internal Func<BlendState> SpeedLightBlend;
        // PORT DEVIATION (GUO) task 1150 (ADR-0023): the enhanced frame's ambient, for light-consuming PostFx passes.
        internal Vector3 SpeedLightAmbient;

        /// <summary>The world target's size in its own pixels; see GameScene.DrawWorld.</summary>
        public Rectangle GameWorldSceneAfterDPI => _gameWorldSceneAfterDPI;

        public void SetLightsConfiguration(Func<BlendState> lightsBlendState, Func<Vector3> lightsHue)
        {
            _lightsBlendState = lightsBlendState;
            _lightsHue = lightsHue;
        }

        internal void ResetScenePassState()
        {
            _classicLightsActive = true;
            _lightTargetDirty = true;
            if (_lightRenderTarget != null && !_lightRenderTarget.IsDisposed)
            {
                _lightRenderTarget.ViewportNode.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
            }

            if (_worldRenderTarget != null && !_worldRenderTarget.IsDisposed)
            {
                _worldRenderTarget.ViewportNode.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
            }

            if (_uiRenderTarget != null && !_uiRenderTarget.IsDisposed)
            {
                _uiRenderTarget.ViewportNode.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
            }
        }

        internal void ActivateClassicLights()
        {
            _classicLightsActive = true;
            _lightTargetDirty = true;
            if (_lightRenderTarget != null && !_lightRenderTarget.IsDisposed
                && _lightRenderTarget.ViewportNode.RenderTargetUpdateMode != SubViewport.UpdateMode.Always)
            {
                _lightRenderTarget.ViewportNode.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
            }
        }

        internal void DeactivateClassicLights(UltimaBatcher2D batcher)
        {
            _classicLightsActive = false;
            if (_lightRenderTarget == null || _lightRenderTarget.IsDisposed)
            {
                return;
            }

            if (_lightTargetDirty)
            {
                batcher.SetRenderTarget(_lightRenderTarget);
                batcher.Clear(new Godot.Color(0, 0, 0, 0));
                batcher.SetRenderTarget(null);
                // Render one clean transparent frame, then Godot switches UpdateMode to Disabled.
                _lightRenderTarget.ViewportNode.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                _lightTargetDirty = false;
            }
        }

        /// <remarks>
        /// PORT DEVIATION (GUO): upstream's first parameter is a
        /// <c>GraphicsDevice</c>, which is what an XNA render target is created
        /// against. A <see cref="RenderTarget2D"/> here is a
        /// <c>SubViewport</c>, which has to be in the scene tree to render at
        /// all, so what it needs instead is the node to hang under.
        /// </remarks>
        public void EnsureSizes(Node host, Rectangle gameWindowOnScreen, Rectangle gameWorldSceneAfterDPI, float dpiScale)
        {
            ClearCloudFrame(); // PORT DEVIATION (GUO): revoke before target resize.
            _gameWindowOnScreen = gameWindowOnScreen;
            _gameWindowAfterDPI = ScaleRectangle(gameWindowOnScreen, dpiScale);
            _gameWorldSceneOnScreen = ScaleRectangle(gameWorldSceneAfterDPI, 1/dpiScale);
            _gameWorldSceneAfterDPI = gameWorldSceneAfterDPI;

            // PORT DEVIATION (GUO): converting a full logical viewport back
            // through fractional DPI can leave the last row/column uncovered.
            if (gameWorldSceneAfterDPI.X == 0 && gameWorldSceneAfterDPI.Y == 0
                && gameWorldSceneAfterDPI.Width == _gameWindowAfterDPI.Width
                && gameWorldSceneAfterDPI.Height == _gameWindowAfterDPI.Height)
                _gameWorldSceneOnScreen = gameWindowOnScreen;

            EnsureSize(host, ref _uiRenderTarget, _gameWindowAfterDPI.Width, _gameWindowAfterDPI.Height);
            EnsureSize(host, ref _lightRenderTarget, _gameWorldSceneAfterDPI.Width, _gameWorldSceneAfterDPI.Height);
            EnsureSize(host, ref _worldRenderTarget, _gameWorldSceneAfterDPI.Width, _gameWorldSceneAfterDPI.Height);
            if (!ReferenceEquals(_lightRenderTarget, _lastTrackedLightTarget))
            {
                _lastTrackedLightTarget = _lightRenderTarget;
                _lightTargetDirty = true;
                _classicLightsActive = true;
            }
        }

        private static Rectangle ScaleRectangle(Rectangle gameWindowOnScreen, float dpiScale) => new(
                (int)(gameWindowOnScreen.X / dpiScale),
                (int)(gameWindowOnScreen.Y / dpiScale),
                (int)(gameWindowOnScreen.Width / dpiScale),
                (int)(gameWindowOnScreen.Height / dpiScale)
            );

        private static void EnsureSize(Node host, ref RenderTarget2D renderTarget, int width, int height)
        {
            if (width <= 0 || height <= 0)
                return;

            if (renderTarget == null || renderTarget.IsDisposed || renderTarget.Width != width || renderTarget.Height != height)
            {
                renderTarget?.Dispose();

                // Upstream copies format, depth, multisample and usage off the
                // device's PresentationParameters. A SubViewport has none of
                // those to copy: it is always the canvas format, there is no
                // depth buffer on the 2D canvas, and the client asks for no
                // multisampling. Size is the whole of what varies.
                renderTarget = new RenderTarget2D(host, width, height);
            }
        }

        /// <summary>
        /// Frees the targets and the background art.
        /// </summary>
        /// <remarks>
        /// PORT DEVIATION (GUO): upstream's render targets die with the
        /// graphics device. These are Godot objects with RIDs behind them, and
        /// anything still holding one when the rendering server shuts down is
        /// reported as a leak, which puts noise in the log where real errors
        /// go. Called from the controller's teardown.
        /// </remarks>
        public void Dispose()
        {
            ClearCloudFrame(); // PORT DEVIATION (GUO): retire borrowed target references first.
            _uiRenderTarget?.Dispose();
            _uiRenderTarget = null;
            _lightRenderTarget?.Dispose();
            _lightRenderTarget = null;
            _worldRenderTarget?.Dispose();
            _worldRenderTarget = null;

            _background?.Dispose();
            _background = null;
        }

        public void InitializeBackground(Texture2D background)
        {
            _background = background ?? throw new ArgumentNullException(nameof(background));
        }

        /// <summary>
        /// PORT DEVIATION (GUO): lets the canvas background node say when it
        /// has taken over from the tile; see the field.
        /// </summary>
        public void SetBackgroundReplaced(Func<bool> backgroundReplaced)
        {
            _backgroundReplaced = backgroundReplaced;
        }

        public void Draw(UltimaBatcher2D batcher)
        {
            // draw world
            Vector3 fullAlphaNoColor = new Vector3(0, 0, 1);

            batcher.Begin();

            // PORT DEVIATION (GUO): upstream clears the back buffer to black
            // here, through batcher.GraphicsDevice. There is no device to reach
            // for, and nothing to clear: the tiled background immediately below
            // covers the whole window, which is why upstream draws it first.

            var rect = new Rectangle(
                0,
                0,
                _gameWindowOnScreen.Width,
                _gameWindowOnScreen.Height
            );
            // PORT DEVIATION (GUO): skipped when the profile's canvas
            // background is drawing on the layer below (ADR-0016). In the
            // default builtin-grey mode this draw runs unless the opaque world
            // target completely covers the window.
            bool worldCoversWindow = WorldRenderTarget != null && !WorldRenderTarget.IsDisposed
                && _gameWorldSceneOnScreen.Width > 0 && _gameWorldSceneOnScreen.Height > 0
                && _gameWorldSceneOnScreen.X <= 0 && _gameWorldSceneOnScreen.Y <= 0
                && _gameWorldSceneOnScreen.Right >= _gameWindowOnScreen.Width
                && _gameWorldSceneOnScreen.Bottom >= _gameWindowOnScreen.Height;
            if (!(_backgroundReplaced?.Invoke() ?? false) && !(SkipOccludedBackground && worldCoversWindow))
            {
                batcher.DrawTiled(
                    _background,
                    rect,
                    new Rectangle(0, 0, _background.GetWidth(), _background.GetHeight()),
                    new Vector3(0, 0, 0.1f),
                    0f
                );
            }

            // PORT DEVIATION (GUO): the composed frame still contains bitmap
            // glyphs and native art at fractional desktop scales (ADR-0063).
            batcher.SetSampler(SamplerState.PointClamp);

            // PORT DEVIATION (GUO) task 1150: Process re-baselines Glow to the classic input; this publishes
            // the pass materials so the frame's render-thread transaction can elect the enhanced light.
            var glowOutput = PostFx.PostFxStack.Instance.Process(WorldRenderTarget, LightRenderTarget,
                SpeedLightBlend == null ? LightOverride : null, LightOverrideAmbient);
            if (SpeedLightBlend != null && PostFx.PostFxStack.Instance.TryGetLightElection(out var glowMaterials))
                batcher.PublishGlowLight(glowMaterials, SpeedLightAmbient);

            bool postFxPassthrough = WorldRenderTarget != null
                && ReferenceEquals(glowOutput, WorldRenderTarget.Texture)
                && !PostFx.PostFxStack.Instance.IdCanvas.IsValid;
            if (postFxPassthrough && batcher.TryDrawDirectOrderedWorld(WorldRenderTarget, _gameWorldSceneOnScreen, fullAlphaNoColor))
            {
                if (WorldRenderTarget.ViewportNode.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
                {
                    WorldRenderTarget.ViewportNode.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                }
            }
            else
            {
                if (WorldRenderTarget != null && !WorldRenderTarget.IsDisposed
                    && WorldRenderTarget.ViewportNode.RenderTargetUpdateMode != SubViewport.UpdateMode.Always)
                {
                    WorldRenderTarget.ViewportNode.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
                }

                batcher.Draw(
                    // PORT DEVIATION (GUO): the world goes through the post-processing
                    // stack (ADR-0023). With Classic, the default, this is the world
                    // target's own texture, drawn exactly as upstream draws it.
                    // Realtime lights (not the deferred enhanced path, whose success is only
                    // known at presentation) hand Glow their own field minus its ambient.
                    glowOutput,
                    _gameWorldSceneOnScreen,
                    fullAlphaNoColor,
                    0f
                );
            }

            // draw lights
            if (!SkipInactiveLightPass || _classicLightsActive || LightOverride != null || SpeedLightBlend != null)
            {
                batcher.SetBlendState(_lightsBlendState?.Invoke());

                var lightHue=_lightsHue?.Invoke() ?? Vector3.Up;
                if(SpeedLightBlend==null || !batcher.TryDrawSpeedLight(LightRenderTarget,LightOverride,
                    _gameWorldSceneOnScreen,lightHue,SpeedLightBlend()))
                    batcher.Draw(LightOverride ?? (Texture2D)LightRenderTarget,_gameWorldSceneOnScreen,lightHue,0f);

                batcher.SetBlendState(null);
            }

#if GUO_LABS
            if (GUO.Labs.Sparks.SparksLab.Active)
                GUO.Labs.Sparks.SparksLab.DrawPostLight(batcher, _gameWorldSceneOnScreen);
            if (GUO.Labs.Volumetrics.VolumetricsLab.Active)
                GUO.Labs.Volumetrics.VolumetricsLab.DrawPostLight(batcher, _gameWorldSceneOnScreen,
                    batcher.SpeedWeatherSurface, LightOverride, batcher.SpeedSurfaceOrigin);
#endif

            DrawCloud(batcher); // PORT DEVIATION (GUO): lit weather world -> foreground -> UI.

            // Draw UI at original window size (render target is DPI-scaled but destination is not)
            batcher.Draw(
                UiRenderTarget,
                _gameWindowOnScreen,
                fullAlphaNoColor,
                0f
            );

            // Reset sampler to default
            batcher.SetSampler(null);
            batcher.End();
        }
    }
}
