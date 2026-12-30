// SPDX-License-Identifier: BSD-2-Clause

using GUO.Configuration;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Gumps;
using GUO.Input;
using GUO.Network;
using GUO.Network.Encryption;
using GUO.Renderer;
using GUO.Resources;
using GUO.Utility;
using GUO.Utility.Logging;
using GUO.Compat;
using Godot;
using Color = GUO.Compat.Color;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

namespace GUO
{
    /// <summary>
    /// The client's root object: it owns the scene, the audio manager, the
    /// loaded UO data, and the update/draw loop.
    /// </summary>
    /// <remarks>
    /// PORT DEVIATION (GUO): upstream derives from FNA's
    /// <c>Microsoft.Xna.Framework.Game</c>, which owns the process -- it
    /// creates the window and the graphics device, and <c>Game.Run()</c> is a
    /// loop that does not return until the client exits. Godot owns all of
    /// that, so this becomes a <see cref="Node2D"/> in Godot's tree:
    ///
    ///   * <c>Initialize</c> + <c>LoadContent</c> become <c>_Ready</c>.
    ///   * <c>Update</c> and <c>Draw</c> become one <c>_Process</c>, called in
    ///     that order so the frame is identical to FNA's.
    ///   * <c>UnloadContent</c> + <c>OnExiting</c> become <c>_ExitTree</c>.
    ///   * There is no <c>GraphicsDeviceManager</c> and no
    ///     <c>GraphicsDevice</c>; the window is <see cref="DisplayServer"/>
    ///     and the drawing surface is this node's canvas item.
    ///
    /// Node2D rather than Node because <see cref="UltimaBatcher2D"/> draws
    /// into a canvas item, and only a CanvasItem has one.
    /// </remarks>
    internal sealed partial class GameController : Node2D
    {
        private readonly float[] _intervalFixedUpdate = new float[2];
        private double _totalElapsed, _currentFpsTime;
        private uint _totalFrames;
        // PORT DEVIATION (GUO): retain UI canvas commands on an isolated UI
        // batcher and disable UiRenderTarget's SubViewport pass on unchanged UI
        // frames (idea from MUOC GameControllerUiCache; GUO_CACHE_UI_PASS=0 disables).
        internal static readonly bool CacheUiPass =
            System.Environment.GetEnvironmentVariable("GUO_CACHE_UI_PASS") != "0";

        private UltimaBatcher2D _uoSpriteBatch;
        private UltimaBatcher2D _uiSpriteBatch;
        private RenderTarget2D _lastCachedUiTarget;
        private long _lastUiAtlasUploads = -1;
        private long _lastUiMinimapUploads = -1;
        private long _lastUiClearEpoch = -1;
        private long _uiPaletteEpoch;
        private long _lastUiPaletteEpoch = -1;
        private bool _uiTargetRenderedOnce;
        private readonly RenderTargets _renderTargets = new();
        private readonly RenderLists _renderLists = new();
        private bool _suppressedDraw;
        private bool _pluginsInitialized = false;

        /// <summary>
        /// PORT DEVIATION (GUO): a window position given on the command line.
        /// It wins over the saved one and is never saved, so a scripted run
        /// that tiles four clients across a screen leaves the next ordinary
        /// launch where the user last put it.
        /// </summary>
        public static Vector2I? PinnedWindowPosition { get; set; }

        /// <summary>
        /// PORT DEVIATION (GUO): a window size given on the command line. It
        /// wins over the saved size and the saved maximised state when the
        /// game scene sizes the window, and neither is saved back.
        /// </summary>
        public static Vector2I? PinnedWindowSize { get; set; }

        /// <summary>
        /// Applies PinnedWindowSize; false when there is none, so the caller
        /// sizes the window from the settings as upstream does.
        /// </summary>
        public bool SetPinnedWindowSize()
        {
            if (!PinnedWindowSize.HasValue)
            {
                return false;
            }

            RestoreWindow();
            SetWindowSize(PinnedWindowSize.Value.X, PinnedWindowSize.Value.Y);
            SetWindowPositionBySettings();

            return true;
        }
        private float _displayScale;
        internal Texture2D WorldHueTexture => _hueTexture;
        internal Texture2D WorldLightTexture => _lightTexture;
        private Texture2D _hueTexture, _lightTexture;

        // PORT DEVIATION (GUO): FNA's GameTime. Godot hands _Process a delta
        // and keeps no running total that starts when the client does.
        private double _totalGameTime;
        private int _agentSeconds;

        public GameController(IPluginHost pluginHost)
        {
            SetVSync(false);

            Window = new GameWindow();
            Window.AllowUserResizing = true;
            SetWindowTitle(string.Empty);
            IsMouseVisible = Settings.GlobalSettings.RunMouseInASeparateThread;

            PluginHost = pluginHost;
        }

        // PORT DEVIATION (GUO): an embedded controller for the editor's World
        // tab (docs/architecture/ADR-0015-editor-world-view.md). Upstream has
        // one controller that owns the OS window; the editor needs the same
        // renderer drawing into a viewport of its own, with no window, audio,
        // socket, plugins or login. This block is the whole difference: the
        // constructor leaves the window alone, LoadEmbedded is LoadContent
        // without those, and DrawEmbedded is DrawFrame for the world only,
        // sized by the host rather than DisplayServer. The node is never
        // added to a tree, so _Ready, _Process and _Input never run.
        //
        // Window stays null on purpose. The window is the editor's, and the
        // one thing that would use it here is World's UoAssist, which then
        // publishes a UOAssist message window for Razor on the editor's
        // handle and registers a window class whose procedure is a delegate
        // in this assembly -- never unregistered, so after an assembly reload
        // the next World calls into freed code and the CLR dies. With no
        // Window, UoAssist does what it does on a non-Windows OS: nothing.
        internal GameController(bool embedded)
        {
            _embedded = embedded;
        }

        private readonly bool _embedded;
        private Rectangle _embeddedClientBounds = Rectangle.Empty;

        /// <summary>Cache the owned viewport size in local pixels; no OS window or desktop DPI.</summary>
        internal void SetEmbeddedClientBounds(Rectangle bounds)
        {
            if (!_embedded || !_embeddedOwnershipAcquired || _embeddedUnloadAttempted || !ReferenceEquals(Client.Game, this))
            {
                throw new InvalidOperationException("Embedded bounds require the current claimed controller");
            }

            if (bounds.Width < 0 || bounds.Height < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(bounds));
            }

            _embeddedClientBounds = new Rectangle(0, 0, bounds.Width, bounds.Height);
        }

        private bool _embeddedOwnershipAcquired, _embeddedUnloadAttempted;

        /// <summary>Record a successful exclusive attachment before embedded loading can mutate shared state.</summary>
        internal void ClaimEmbeddedOwnership()
        {
            if (_embeddedUnloadAttempted || !ReferenceEquals(Client.Game, this))
            {
                throw new InvalidOperationException("Embedded ownership requires the current attached controller");
            }

            _embeddedOwnershipAcquired = true;
        }

        internal void LoadEmbedded(CanvasItem host)
        {
            if (!_embeddedOwnershipAcquired || _embeddedUnloadAttempted || !ReferenceEquals(Client.Game, this))
            {
                throw new InvalidOperationException("Embedded loading requires the current claimed controller");
            }

            _uoSpriteBatch = new UltimaBatcher2D(host.GetCanvasItem());
            _displayScale = 1f;
            Fonts.Initialize();
            _renderTargets.InitializeBackground(TextureFromPng(Loader.GetBackgroundImage().ToArray()));
            UO.Load(this);
        }

        internal void SetEmbeddedScene(Scene scene) => Scene = scene;

        internal void DrawEmbedded(Node host, Rectangle bounds)
        {
            if (Scene == null || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            _renderTargets.EnsureSizes(host, bounds, Scene.Camera.Bounds, 1f);
            _uoSpriteBatch.BeginFrame();
            Scene.Draw(_uoSpriteBatch, _renderTargets);
            _uoSpriteBatch.SetRenderTarget(null);
            _renderTargets.Draw(_uoSpriteBatch);
            // PORT DEVIATION (GUO): as DrawFrame, upload what the draw decoded.
            TextureAtlas.FlushAll();
            LandPages.Sync();
        }

        internal void UnloadEmbedded()
        {
            if (_embeddedUnloadAttempted)
            {
                return;
            }

            // This records an attempt, not successful release of every resource.
            _embeddedUnloadAttempted = true;
            bool ownsSharedState = _embeddedOwnershipAcquired && ReferenceEquals(Client.Game, this);
            _embeddedOwnershipAcquired = false;
            Scene = null;
            Exception unloadError = null;
            try
            {
                if (ownsSharedState && ReferenceEquals(Client.Game, this))
                {
                    // The menu is a root sibling. Only the current claimed owner releases it.
                    GUO.Renderer.PostFx.PostFxMenu.Shutdown();
                    if (ReferenceEquals(Client.Game, this))
                    {
                        UO.Unload();
                    }
                }
            }
            catch (Exception ex)
            {
                unloadError = ex;
                throw;
            }
            finally
            {
                try
                {
                    DisposeEmbeddedResources(ownsSharedState);
                }
                catch (Exception cleanupError) when (unloadError != null)
                {
                    throw new AggregateException("Embedded unload and resource cleanup both failed", unloadError, cleanupError);
                }
            }
        }

        private void DisposeEmbeddedResources(bool ownsSharedState)
        {
            List<Exception> errors = null;
            void Release(Action release)
            {
                try
                {
                    release();
                }
                catch (Exception ex)
                {
                    (errors ??= new List<Exception>()).Add(ex);
                }
            }

            // These resources belong to this controller. Clear references before
            // attempting disposal so a repeated or reentrant teardown cannot reuse them.
            var batcher = _uoSpriteBatch;
            _uoSpriteBatch = null;
            var hues = _hueTexture;
            _hueTexture = null;
            var lights = _lightTexture;
            _lightTexture = null;
            Release(() => batcher?.Dispose());
            Release(() => hues?.Dispose());
            Release(() => lights?.Dispose());
            Release(() =>
            {
                if (ownsSharedState && ReferenceEquals(Client.Game, this))
                {
                    TextureAtlas.DisposeAll();
                }
            });
            Release(() =>
            {
                if (ownsSharedState && ReferenceEquals(Client.Game, this))
                {
                    SolidColorTextureCache.Clear();
                }
            });
            Release(_renderTargets.Dispose);

            if (errors?.Count == 1)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }
            else if (errors?.Count > 1)
            {
                throw new AggregateException("Embedded resource cleanup failed", errors);
            }
        }
        // END PORT DEVIATION (GUO)

        public Scene Scene { get; private set; }
        public AudioManager Audio { get; private set; }
        public UltimaOnline UO { get; } = new UltimaOnline();
        public IPluginHost PluginHost { get; private set; }

        /// <summary>The OS window, in the shape upstream's call sites expect.</summary>
        public GameWindow Window { get; }

        /// <summary>
        /// Whether the client has focus. Upstream reads FNA's
        /// <c>Game.IsActive</c>; the profile setting ReduceFPSWhenInactive and
        /// the audio manager both hang off it.
        /// </summary>
        /// <remarks>
        /// PORT DEVIATION (GUO): a scripted run keeps its window unfocusable
        /// (Main.NoFocus) so it cannot take the keyboard from whoever is
        /// working at the desktop. Such a window is never focused, and read
        /// literally that would put every probe on ReduceFPSWhenInactive's
        /// 5 Hz tick. The thing driving it is in-process, so it counts as
        /// active.
        /// </remarks>
        public bool IsActive => DisplayServer.WindowIsFocused() || GUO.Host.Main.NoFocus;

        /// <summary>
        /// Raised when the window takes and loses focus. Upstream gets these
        /// from FNA's <c>Game</c>; the audio manager is the only subscriber,
        /// and it uses them to duck the music.
        /// </summary>
        public event EventHandler Activated;

        /// <inheritdoc cref="Activated"/>
        public event EventHandler Deactivated;

        /// <summary>
        /// PORT DEVIATION (GUO): FNA's <c>Game.IsMouseVisible</c> hides the OS
        /// cursor so the client can draw its own. Godot's equivalent is the
        /// input mouse mode.
        /// </summary>
        // PORT DEVIATION (GUO): Windows draws one cursor and its overlays
        // with one window ownership check. See ADR-0006.
        internal bool UsesWindowSoftwareCursor => !_embedded && OperatingSystem.IsWindows();

        private bool _cursorInActiveWindow;
        private bool _cursorVisibilityChanged;

        public bool IsMouseVisible
        {
            get => Godot.Input.MouseMode == Godot.Input.MouseModeEnum.Visible;
            set
            {
                if (UsesWindowSoftwareCursor)
                    UpdateWindowCursor();
                else
                    Godot.Input.MouseMode = value
                        ? Godot.Input.MouseModeEnum.Visible
                        : Godot.Input.MouseModeEnum.Hidden;
            }
        }

        private void UpdateWindowCursor()
        {
            if (!UsesWindowSoftwareCursor || GUO.Host.Main.NoFocus)
                return;

            bool ownsPointer = DisplayServer.WindowIsFocused() && Mouse.MouseInWindow;
            if (ownsPointer != _cursorInActiveWindow)
            {
                _cursorInActiveWindow = ownsPointer;
                _cursorVisibilityChanged = true;
            }

            var mode = ownsPointer ? Godot.Input.MouseModeEnum.Hidden : Godot.Input.MouseModeEnum.Visible;
            if (Godot.Input.MouseMode != mode)
                Godot.Input.MouseMode = mode;
        }

        public Rectangle ClientBounds
        {
            get
            {
                // PORT DEVIATION (GUO): the embedded World has no Window.
                // Before layout, Empty lets profile defaults use their existing minimum.
                if (_embedded)
                {
                    return _embeddedClientBounds;
                }

                var window_rectangle = Window.ClientBounds;
                if (Area.Scale > 0)
                    return new Rectangle(window_rectangle.X, window_rectangle.Y, Area.Width, Area.Height);

                return new Rectangle(
                    window_rectangle.X,
                    window_rectangle.Y,
                    (int)((float)(window_rectangle.Width) / DpiScale),
                    (int)((float)(window_rectangle.Height) / DpiScale)
                );
            }
        }

        public readonly uint[] FrameDelay = new uint[2];

        /// <summary>
        /// PORT DEVIATION (GUO): the node that draws what is behind the world
        /// and the gumps (ADR-0016); null until LoadContent.
        /// </summary>
        internal CanvasBackground CanvasBackground { get; private set; }

        private readonly List<(uint, Action)> _queuedActions = new ();

        public void EnqueueAction(uint time, Action action)
        {
            _queuedActions.Add((Time.Ticks + time, action));
        }

        public override void _Ready()
        {
            // PORT DEVIATION (GUO): upstream learns about a resize from
            // SDL_EVENT_WINDOW_RESIZED. NotificationWMSizeChanged is Godot's
            // nearest equivalent, but it reaches the Window node, not an
            // arbitrary node in the tree, so on its own the client never heard
            // about a resize it had asked for itself -- it maximised the
            // window on entering the world and went on laying the UI out for
            // the 640x480 it started at. The viewport's size_changed signal is
            // the one that actually arrives.
            GetViewport().SizeChanged += OnViewportSizeChanged;
#if DEBUG
            RenderingServer.FramePreDraw += VerifyAtlasCleanPreDraw;
#endif

            Initialize();
            LoadContent();
        }

        private void OnViewportSizeChanged()
        {
            InvalidateDisplayScale();
            Vector2I size = DrawableSize();
            WindowOnClientSizeChanged(size.X, size.Y);
        }

        // PORT DEVIATION (GUO): Godot may deliver the size signal before the
        // native window answers. Draw and pick in the root viewport's pixels.
        internal bool DesktopLayout { get; private set; }
        internal Platform.ClientArea Area { get; private set; }

        private bool _useRootSize;
        private Vector2I DrawableSize() => _useRootSize
            ? (Vector2I)GetViewport().GetVisibleRect().Size
            : DisplayServer.WindowGetSize();

        internal void LayoutDesktop(Vector2I size)
        {
            if (!DesktopLayout || size.X <= 0 || size.Y <= 0) return;

            bool login = Scene is LoginScene && !Pregame3D.Pregame3DSettings.Enabled;
            var area = Platform.ClientArea.Measure(size.X, size.Y, RequestedScale, login,
                login ? Platform.Android.DualScreen.DesktopDockWidth : 0);
            if (area == Area) return;

            Area = area;
            if (login)
            {
                ((LoginScene)Scene).RecenterForDevice();
            }
            else if (Scene is GameScene && ProfileManager.CurrentProfile is { GameWindowFullSize: true }
                && UIManager.GetGump<WorldViewportGump>() is { } viewport)
            {
                viewport.FitClient(area);
            }
        }

        private void Initialize()
        {
            SetRefreshRate(Settings.GlobalSettings.FPS);
            _uoSpriteBatch = new UltimaBatcher2D(GetCanvasItem());
            if (CacheUiPass)
            {
                _uiSpriteBatch = new UltimaBatcher2D(GetCanvasItem(), isAuxiliaryUiBatcher: true);
            }

            // PORT DEVIATION (GUO): upstream installs an SDL event filter
            // here (SDL_SetEventFilter(HandleSdlEvent)) and does all of its
            // input in it. There is nothing to install: Godot delivers input
            // to _Input and window changes to _Notification, and
            // src/Input/GodotInput.cs replaces the filter wholesale. ADR-0006.
            // TextInputEXT.StartTextInput becomes the window's input method,
            // turned on for good (GodotInput.StartTextInput).
            GodotInput.StartTextInput();

            _displayScale = DpiScale;
        }

        private void LoadContent()
        {
            Fonts.Initialize();
            Audio = new AudioManager();

            var bytes = Loader.GetBackgroundImage().ToArray();
            _renderTargets.InitializeBackground(TextureFromPng(bytes));

            // PORT DEVIATION (GUO): the profile's canvas background, a layer
            // under this node's canvas; it tells the render targets when it
            // has replaced upstream's tile. ADR-0016.
            CanvasBackground = new CanvasBackground();
            AddChild(CanvasBackground);
            _renderTargets.SetBackgroundReplaced(() => CanvasBackground.Active);

            UO.Load(this);
            Audio.Initialize();
            // TODO: temporary fix to avoid crash when laoding plugins
            Settings.GlobalSettings.Encryption = (byte) NetClient.Socket.Load(UO.FileManager.Version, (EncryptionType) Settings.GlobalSettings.Encryption);

            Log.Trace("Loading plugins...");
            PluginHost?.Initialize();

            foreach (string p in Settings.GlobalSettings.Plugins)
            {
                Plugin.Create(p);
            }
            _pluginsInitialized = true;

            // PORT DEVIATION (GUO): packet mods from Data/Mods, when the user
            // turned "Load mods" on (ADR-0038). Off loads nothing.
            GUO.Network.Mods.ClientMods.Load(UO.FileManager.Version);

            Log.Trace("Done!");

            // PORT DEVIATION (GUO): the touch layer's whole-number screen
            // scale has to be in place before the first scene lays itself
            // out against ClientBounds, or the login screen is centred for a
            // client size that changes a frame later. Off the layer: one
            // false test. ADR-0017.
            if (GUO.Input.Touch.TouchInput.Enabled)
            {
                GUO.Input.Touch.TouchInput.ApplyScreenScale(GUO.Input.Touch.TouchInput.RequestedScale);
            }

            // PORT DEVIATION (GUO): touch, web and gamescope have their own sizing.
            DesktopLayout = !GUO.Input.Touch.TouchInput.Enabled && !OS.HasFeature("mobile")
                && !OS.HasFeature("web") && !Pregame3D.NativeKeyboard.IsGameMode;
            _useRootSize = DesktopLayout && DisplayServer.GetName() != "headless";

#if DEBUG
            // PORT DEVIATION (GUO): explicitly requested, isolated offline world fixture.
            if (Host.UohdShot.TryStart(UO.World)) return;
#endif
            SetScene(new LoginScene(UO.World));

            SetWindowPositionBySettings();
            PullWindowOntoAScreen();
        }

        /// <summary>
        /// PORT DEVIATION (GUO): upstream's <c>Texture2D.FromStream</c>, which
        /// is FNA decoding a PNG against the device.
        /// </summary>
        internal static Texture2D TextureFromPng(byte[] png)
        {
            var image = new Image();

            Error error = image.LoadPngFromBuffer(png);

            if (error != Error.Ok)
            {
                throw new InvalidDataException($"could not decode PNG: {error}");
            }

            return ImageTexture.CreateFromImage(image);
        }

        /// <summary>
        /// Hands the batcher the two palette textures UltimaOnline builds.
        /// </summary>
        /// <remarks>
        /// PORT DEVIATION (GUO): upstream binds them to device sampler slots
        /// 1 and 2, which every shader then sees. Godot has no such slots --
        /// see UltimaOnline.Load.
        /// </remarks>
        public void SetHueTextures(Texture2D hues, Texture2D lights)
        {
            // Kept so they can be freed at exit. They are set on the shader
            // materials and nothing else holds them, so without a reference
            // here they outlive the rendering server and Godot reports them
            // as leaked.
            _hueTexture = hues;
            _lightTexture = lights;

            _uoSpriteBatch.HueTexture = hues;
            _uoSpriteBatch.LightTexture = lights;
            if (_uiSpriteBatch != null)
            {
                _uiSpriteBatch.HueTexture = hues;
                _uiSpriteBatch.LightTexture = lights;
            }
            _uiPaletteEpoch++;
        }

        public override void _ExitTree()
        {
#if DEBUG
            RenderingServer.FramePreDraw -= VerifyAtlasCleanPreDraw;
#endif
            GetViewport().SizeChanged -= OnViewportSizeChanged;

            _renderTargets.ClearCloudFrame(); // PORT DEVIATION (GUO): revoke before scene/controller disposal.
            UnloadContent();

            Scene?.Dispose();

            // PORT DEVIATION (GUO): upstream has nothing here. FNA's device
            // owns every resource the batcher uses and tears them down with
            // itself; here the batcher holds RenderingServer RIDs, and Godot
            // reports each one still alive at exit as a leak. Freeing them is
            // the equivalent of the device going away.
            _uiSpriteBatch?.Dispose();
            _uiSpriteBatch = null;
            _uoSpriteBatch?.Dispose();
            _uoSpriteBatch = null;

            _hueTexture?.Dispose();
            _hueTexture = null;
            _lightTexture?.Dispose();
            _lightTexture = null;

            TextureAtlas.DisposeAll();
            SolidColorTextureCache.Clear();
            _renderTargets.Dispose();

            // PORT DEVIATION (GUO): upstream frees its SDL_Cursors in
            // GameCursor's own teardown. Godot's custom cursor is set on the
            // Input singleton, which keeps its own texture for it and still
            // holds it when the rendering server shuts down -- the client's
            // last leaked RID at exit. Putting the arrow back releases it.
            Godot.Input.SetCustomMouseCursor(null);
        }

        private void UnloadContent()
        {
            // PORT DEVIATION (GUO): upstream subtracts the window border size
            // from the window position before saving it, because SDL reports
            // the client area's position and expects the frame's back.
            // DisplayServer.WindowGetPosition is already the position that
            // WindowSetPosition takes, so there is nothing to correct for.
            if (!PinnedWindowPosition.HasValue)
            {
                Settings.GlobalSettings.WindowPosition = new Point(
                    Math.Max(0, Window.ClientBounds.X),
                    Math.Max(0, Window.ClientBounds.Y)
                );
            }

            Audio?.StopMusic();
            Settings.GlobalSettings.Save();
            Plugin.OnClosing();

            UO.Unload();
        }

        public void Exit()
        {
            GetTree().Quit();
        }

        // PORT DEVIATION (GUO): keep the desktop caption consistent across login and gameplay.
        internal const string DefaultWindowTitle = "Godot Ultima Online";

        public void SetWindowTitle(string title)
        {
            // PORT DEVIATION (GUO): an agent run or a checkout's player build keeps its own title throughout.
            string caption = GUO.Host.Main.FixedTitle
                ?? (string.IsNullOrEmpty(title) ? DefaultWindowTitle : $"{title} - {DefaultWindowTitle}");
            Window.Title = caption;

            // PORT DEVIATION (GUO): the engine's root Window re-applies its own title over the OS caption (with a
            // " (DEBUG)" suffix in debug builds), so the root keeps the same caption as the display server.
            if (IsInsideTree())
            {
                GetTree().Root.Title = caption;
            }
        }

        // PORT DEVIATION (GUO): the caption the OS window really carries, read back from the display server
        // rather than the string SetWindowTitle meant to set. tools/native_probe gates on these lines.
        public void LogWindowTitle(string stage)
        {
            // The caption the OS window carries, read back from it. Debug builds add the engine's " (DEBUG)" marker.
            string caption = GetTree().Root.Title;

            if (OperatingSystem.IsWindows())
            {
                IntPtr hwnd = (IntPtr)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);
                var buffer = new System.Text.StringBuilder(512);
                int length = GetWindowTextW(hwnd, buffer, buffer.Capacity);
                caption = buffer.ToString(0, Math.Max(0, length));
            }

            string build = OS.IsDebugBuild() ? "debug" : "release";
            GD.Print($"[GUO] window title: {caption} stage={stage} build={build}");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "GetWindowTextW")]
        private static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T GetScene<T>() where T : Scene
        {
            return Scene as T;
        }

        // PORT DEVIATION (GUO): disable 3D scene pass setup on the root window
        // viewport while GameScene is active; GUO_ROOT_2D_ONLY=0 disables.
        internal static readonly bool Root2DOnly =
            System.Environment.GetEnvironmentVariable("GUO_ROOT_2D_ONLY") != "0";

        public void SetScene(Scene scene)
        {
            Scene?.Dispose();
            _renderTargets.ResetScenePassState();
            _uiTargetRenderedOnce = false;
            if (Root2DOnly && IsInsideTree())
            {
                GetViewport().Disable3D = scene is GameScene;
            }
            // PORT DEVIATION (GUO): forget the painting's scale on entering
            // the world. Reapply the measured size even without a resize event.
            Area = default;
            Scene = scene;
            Scene?.Load();
            if (DesktopLayout)
            {
                // A signal during Load may precede the new scene's controls.
                Area = default;
                LayoutDesktop(DrawableSize());
            }
        }

#if GUO_LABS
        private bool _uncappedOpened;
#endif

        public void SetVSync(bool value)
        {
#if GUO_LABS
            if (DepthWorldProbe.Uncapped) value = false;
#endif
            DisplayServer.WindowSetVsyncMode(
                value ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled
            );
        }

        public void SetRefreshRate(int rate)
        {
            if (rate < Constants.MIN_FPS)
            {
                rate = Constants.MIN_FPS;
            }
            else if (rate > Constants.MAX_FPS)
            {
                rate = Constants.MAX_FPS;
            }

            float frameDelay;

            if (rate == Constants.MIN_FPS)
            {
                // The "real" UO framerate is 12.5. Treat "12" as "12.5" to match.
                frameDelay = 80;
            }
            else
            {
                frameDelay = 1000.0f / rate;
            }

            FrameDelay[0] = FrameDelay[1] = (uint)frameDelay;
            FrameDelay[1] = FrameDelay[1] >> 1;

            Settings.GlobalSettings.FPS = rate;

            _intervalFixedUpdate[0] = frameDelay;
            _intervalFixedUpdate[1] = 217; // 5 FPS

            // PORT DEVIATION (GUO): upstream runs the FNA loop uncapped and
            // paces itself by hand, sleeping 1ms whenever a frame arrives
            // early. Godot paces the loop, so the cap is set here and the
            // sleep is gone -- see Update for what is left of the throttle.
            Engine.MaxFps = rate;
#if GUO_LABS
            if (DepthWorldProbe.Uncapped)
            {
                // Not zero: Update wraps elapsed time with %=; x % 0 is NaN.
                Engine.MaxFps = 0;
                _intervalFixedUpdate[0] = _intervalFixedUpdate[1] = 0.001f;
            }
#endif
        }

        private void SetWindowPosition(int x, int y)
        {
            DisplayServer.WindowSetPosition(new Vector2I(x, y));
        }

        public void SetWindowSize(int width, int height)
        {
            DisplayServer.WindowSetSize(new Vector2I(width, height));
            // PORT DEVIATION (GUO): recover after native decorations settle on login resize.
            CallDeferred(nameof(PullWindowOntoAScreen));
        }

        public void SetWindowBorderless(bool borderless)
        {
            if (DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.Borderless) == borderless)
            {
                return;
            }

            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, borderless);
            GUO.Platform.WindowPlacement.KeepShown(); // PORT DEVIATION (GUO): Godot hides an unfocusable window here.

            int screen = DisplayServer.WindowGetCurrentScreen();
            Vector2I screenSize = DisplayServer.ScreenGetSize(screen);

            int width = screenSize.X;
            int height = screenSize.Y;

            if (borderless)
            {
                SetWindowSize(width, height);

                Rect2I usable = DisplayServer.ScreenGetUsableRect(screen);
                DisplayServer.WindowSetPosition(usable.Position);
            }
            else
            {
                // PORT DEVIATION (GUO): upstream shrinks the window by the
                // difference between the top and bottom border thicknesses,
                // which it gets from SDL_GetWindowBordersSize. Godot does not
                // report border sizes; the usable rect is the same fact
                // stated as a rectangle, so the window takes it directly.
                Rect2I usable = DisplayServer.ScreenGetUsableRect(screen);

                SetWindowSize(usable.Size.X, usable.Size.Y);
                SetWindowPositionBySettings();
            }

            // PORT DEVIATION (GUO): the monitor dimensions above are a request.
            if (DesktopLayout)
            {
                LayoutDesktop(DrawableSize());
                return;
            }

            WorldViewportGump viewport = UIManager.GetGump<WorldViewportGump>();

            if (viewport != null && ProfileManager.CurrentProfile.GameWindowFullSize)
            {
                viewport.ResizeGameWindow(new Point(width, height));
                viewport.X = -5;
                viewport.Y = -5;
            }
        }

        // PORT DEVIATION (GUO): a phone has one window mode that matters.
        // Godot's Android display server turns immersive mode (no system
        // bars) on for Fullscreen and off for every other mode, so the
        // maximize the game scene asks for, and the restore the login scene
        // asks for, would each bring the status bar back over the top of the
        // client. On a mobile OS both keep the window fullscreen. ADR-0017.
        private static bool KeepFullscreen => OS.HasFeature("mobile");

        public void MaximizeWindow()
        {
            DisplayServer.WindowSetMode(KeepFullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Maximized);
            GUO.Platform.WindowPlacement.KeepShown(); // PORT DEVIATION (GUO): Godot hides an unfocusable window here.
        }

        public bool IsWindowMaximized()
        {
            return DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Maximized;
        }

        public void RestoreWindow()
        {
            DisplayServer.WindowSetMode(KeepFullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
            GUO.Platform.WindowPlacement.KeepShown(); // PORT DEVIATION (GUO): Godot hides an unfocusable window here.
        }

        public void SetWindowPositionBySettings()
        {
            if (PinnedWindowPosition.HasValue)
            {
                DisplayServer.WindowSetPosition(PinnedWindowPosition.Value);

                return;
            }

            if (!Settings.GlobalSettings.WindowPosition.HasValue)
            {
                return;
            }

            // PORT DEVIATION (GUO): negative coordinates are valid on monitors
            // left of/above the primary display. Recovery checks decorated bounds.
            var saved = Settings.GlobalSettings.WindowPosition.Value;
            SetWindowPosition(saved.X, saved.Y);
            PullWindowOntoAScreen();
        }

        /// <summary>Keep a normal desktop window, including its title bar, on a usable monitor.</summary>
        public void PullWindowOntoAScreen()
        {
            // Explicit scripted placement remains authoritative. Mobile/fullscreen
            // and headless display servers are left to their window manager.
            if (PinnedWindowPosition.HasValue) return;
            if (GUO.Platform.WindowPlacement.RecoverCurrent())
                Log.Warn("Recovered off-screen window/title bar onto a usable monitor.");
        }

        /// <summary>
        /// Every input event Godot delivers, handed to the layer that
        /// replaces upstream's SDL event filter.
        /// </summary>
        /// <remarks>
        /// PORT DEVIATION (GUO): _Input rather than _UnhandledInput, because
        /// the client draws its own UI into the canvas and has no Godot
        /// Controls to consume anything first. Everything the client sees is
        /// marked handled so a Godot node cannot act on it a second time.
        /// </remarks>
        public override void _Input(InputEvent @event)
        {
            // PORT DEVIATION (GUO): which input is in use, pad or keyboard and
            // mouse or touch, switched by the event itself (ADR-0025).
            GUO.Input.InputMode.Note(@event);
            // PORT DEVIATION (GUO): UX-03 follows real fingers on a hybrid PC,
            // without changing mouse-only startup or enabling mouse emulation.
            if (@event is InputEventScreenTouch { Pressed: true } && !GUO.Input.Touch.TouchInput.Enabled)
                GUO.Input.Touch.TouchInput.Enable(this, emulateTouchFromMouse: false);

            // PORT DEVIATION (GUO): every input counts as activity for the
            // screen saver, and the one that wakes it goes no further.
            if (GUO.Game.Managers.ScreenSaver.NoteInput())
            {
                GetViewport().SetInputAsHandled();

                return;
            }

            // PORT DEVIATION (GUO): gamepads (upstream has none), in front of
            // the touch layer and GodotInput; see Input/Gamepad.
            if (GUO.Input.Gamepad.GamepadInput.Handle(@event))
            {
                GetViewport().SetInputAsHandled();

                return;
            }

            // PORT DEVIATION (GUO): the Store window (ADR-0019) is made of
            // Godot Controls, which only see an event nobody marked handled.
            // While it is open the event goes to them and not to the client:
            // a mouse click, or on a phone Godot's own touch-to-mouse events.
            if (StoreWindowOpen())
            {
                return;
            }

            // PORT DEVIATION (GUO): the screen effects menu (ADR-0023) is a
            // Godot card too; events over it go to its controls, not the client.
            // So does the change-folder screen (FirstRunScreen), which covers
            // the window. A finger reaches both as the mouse (FingerAsMouse).
            if (GUO.Renderer.PostFx.PostFxMenu.OwnsInput(@event) || GUO.Host.FirstRunScreen.OwnsInput(@event) || GUO.UI.GuoSettingsWindow.OwnsInput(@event))
            {
                return;
            }

            // PORT DEVIATION (GUO): on one screen, the second screen's panel
            // (the dock beside the login gump, the drawer in the world) takes
            // the pointer over it and its tab; see DualScreen.Panel.
            if (GUO.Platform.Android.AdaptiveLayout.HandleInput(@event)
                || GUO.Platform.Android.DualScreen.HandleMainInput(@event))
            {
                GetViewport().SetInputAsHandled();

                return;
            }

            // PORT DEVIATION (GUO): the pre-game card (a Godot card) takes the
            // keys while one of its fields is typed in, the pointer while it is
            // open over the login screen, and a tap on its Servers button.
            if (GUO.Input.Touch.Pregame.PregameCard.HandleMainInput(@event))
            {
                GetViewport().SetInputAsHandled();

                return;
            }

            // PORT DEVIATION (GUO): the pad-first pregame (docs/ui/pregame_3d.md, the
            // login painting with its own focus and keyboard) takes the keys and the
            // pointer's buttons while it is up; pointer motion goes on.
            if (GUO.Pregame3D.PregameScreen.HandleMainInput(@event))
            {
                GetViewport().SetInputAsHandled();

                return;
            }

            // PORT DEVIATION (GUO): a Modern gump (ADR-0024) and the command
            // bar's slot editor (Godot cards, modal) take the pointer and the
            // keys while open.
            if (GUO.Input.Touch.Modern.ModernScripts.HandleShortcut(@event) || GUO.Input.Touch.Modern.ModernGump.HandleInput(@event) || GUO.Input.Touch.BarEditor.HandleInput(@event))
            {
                GetViewport().SetInputAsHandled();

                return;
            }

            // PORT DEVIATION (GUO): the window menu (a Godot card) takes the
            // pointer while it is open; a press outside it closes it.
            if (GUO.Input.Touch.WindowMenu.HandleInput(@event))
            {
                GetViewport().SetInputAsHandled();

                return;
            }

            // PORT DEVIATION (GUO): on a touch screen, or under --touch, the
            // touch layer stands in front and hands GodotInput the mouse
            // events a finger amounts to. Off, it is one false test.
            // PORT DEVIATION (GUO): an explicitly opened authored gump also owns desktop input.
            if (!GUO.Input.Touch.TouchInput.Enabled && GUO.Input.Touch.Modern.ModernAuthoredGump.HandleDesktopInput(@event))
            {
                GetViewport().SetInputAsHandled();
                return;
            }
            if (!(GUO.Input.Touch.TouchInput.Enabled && GUO.Input.Touch.TouchInput.Handle(@event)))
            {
                GodotInput.Handle(@event);
            }

            GetViewport().SetInputAsHandled();
        }

        /// <summary>Whether a Store window is up: it is added as a child of this node.</summary>
        private bool StoreWindowOpen()
        {
            foreach (Node child in GetChildren())
            {
                if (child is GUO.Store.StoreWindow && !child.IsQueuedForDeletion())
                {
                    return true;
                }
            }

            return false;
        }

        // PORT DEVIATION (GUO): warm additive, darkness, and aura blend pipelines
        // once offscreen after palette setup; GUO_WARM_BLEND=0 disables.
        private bool _lightingWarmupStarted;
        private uint _poolTrimTick;
#if DEBUG
        private bool _verifyAtlasAtPreDraw;

        private void VerifyAtlasCleanPreDraw()
        {
            if (!_verifyAtlasAtPreDraw)
            {
                return;
            }

            _verifyAtlasAtPreDraw = false;
            System.Diagnostics.Debug.Assert(TextureAtlas.PendingPages == 0, "Pending atlas pages remained unuploaded at FramePreDraw.");
        }
#endif

        public override void _Process(double delta)
        {
            if (!_lightingWarmupStarted && !_embedded && _hueTexture != null && _uoSpriteBatch != null)
            {
                _lightingWarmupStarted = true;
                _uoSpriteBatch.WarmLightingMaterials(this);
            }

            // PORT DEVIATION (GUO): optional main-thread wall-time attribution.
            long processAt = RuntimeTimings.Now();
#if GUO_LABS
            // Task 1155 (Labs only): the competition bench drives simulation time with a fixed
            // step per rendered frame. Inert (one static bool read) unless the bench is running.
            if (GUO.Labs.CompetitionBench.CompetitionBenchClock.Active)
                delta = GUO.Labs.CompetitionBench.CompetitionBenchClock.Step(ref _totalGameTime);
#endif
            double elapsedMilliseconds = delta * 1000.0;

            _totalGameTime += delta;

            if (GUO.Input.Touch.TouchInput.Enabled)
            {
                // A finger that does not move raises no event; the hold timer
                // has to be looked at once a frame.
                GUO.Input.Touch.TouchInput.Update();
            }

            // PORT DEVIATION (GUO): a tilted right stick moves the pointer
            // every frame, as a held finger is looked at every frame.
            GUO.Input.Gamepad.GamepadInput.Update(delta);
            RuntimeTimings.Add(RuntimeTimings.Stage.Input, processAt);

            UpdateWindowCursor();
            Update(elapsedMilliseconds);

            // Remove stale cursor pixels even when inactive frame pacing skips a draw.
            if (!_suppressedDraw || _cursorVisibilityChanged)
            {
                _cursorVisibilityChanged = false;
                long drawAt = RuntimeTimings.Now();
                DrawFrame();
                RuntimeTimings.Add(RuntimeTimings.Stage.Draw, drawAt);
            }
            RuntimeTimings.Add(RuntimeTimings.Stage.Process, processAt);
        }

        private void Update(double elapsedMilliseconds)
        {
            RefreshDisplayScale(); // PORT DEVIATION (GUO): ADR-0063.
            // A late answer, a missed notification or a change of screen zoom.
            if (DesktopLayout) LayoutDesktop(DrawableSize());

            long runtimeAt = RuntimeTimings.Now();
            if (Profiler.InContext(Profiler.ProfilerContext.OUT_OF_CONTEXT))
            {
                Profiler.ExitContext(Profiler.ProfilerContext.OUT_OF_CONTEXT);
            }

            Time.Ticks = (uint)(_totalGameTime * 1000.0);
            Time.Delta = (float)(elapsedMilliseconds / 1000.0);

            if (GUO.Utility.Buffers.BufferPool.Enabled && Time.Ticks - _poolTrimTick >= 5000)
            {
                _poolTrimTick = Time.Ticks;
                GUO.Utility.Buffers.LargeBufferPool.TrimIdle(GUO.Utility.Buffers.LargeBufferPool.DefaultIdleMs);
            }

            Mouse.Refresh();
            runtimeAt = RuntimeTimings.Add(RuntimeTimings.Stage.Input, runtimeAt);

            // PORT DEVIATION (GUO): opt-in diagnostics for work outside UPDATE_WORLD.
            // Receive and parse are inclusive; nested network stages must not be added.
            var packetsCount = NetClient.Socket.Drain(UO.World);
            long networkStage = PerfStages.Now();

            NetClient.Socket.Statistics.TotalPacketsReceived += (uint)packetsCount;
            NetClient.Socket.Flush();
            networkStage = PerfStages.Add(PerfStages.Stage.NetworkFlush, networkStage);
            runtimeAt = RuntimeTimings.Add(RuntimeTimings.Stage.Packets, runtimeAt);

            Plugin.Tick();
            PerfStages.Add(PerfStages.Stage.PluginTick, networkStage);
            runtimeAt = RuntimeTimings.Add(RuntimeTimings.Stage.Plugins, runtimeAt);

            if (Scene != null && Scene.IsLoaded && !Scene.IsDestroyed)
            {
                Profiler.EnterContext(Profiler.ProfilerContext.UPDATE_WORLD);
                Scene.Update();
                Profiler.ExitContext(Profiler.ProfilerContext.UPDATE_WORLD);
            }
            runtimeAt = RuntimeTimings.Add(RuntimeTimings.Stage.SceneUpdate, runtimeAt);

#if GUO_LABS
            if (DepthWorldProbe.Uncapped && !_uncappedOpened && Scene is GameScene && UO?.World?.Player != null)
            {
                _uncappedOpened = true;
                SetVSync(false);
                SetRefreshRate(Settings.GlobalSettings.FPS);
                Profiler.Enabled = true;
                var debug = UIManager.GetGump<Game.UI.Gumps.DebugGump>();
                if (debug == null) UIManager.Add(debug = new Game.UI.Gumps.DebugGump(UO.World, 100, 100));
                debug.IsMinimized = true; // upstream's name for the detailed view
            }
#endif
            long uiStage = PerfStages.Now();
            UIManager.Update();
            PerfStages.Add(PerfStages.Stage.UiUpdate, uiStage);
            runtimeAt = RuntimeTimings.Add(RuntimeTimings.Stage.UiUpdate, runtimeAt);

            _totalElapsed += elapsedMilliseconds;
            _currentFpsTime += elapsedMilliseconds;

            if (_currentFpsTime >= 1000)
            {
                CUOEnviroment.CurrentRefreshRate = _totalFrames;

                // PORT DEVIATION (GUO): an agent run says how fast it draws, every five seconds in the world.
                if (GUO.Host.Main.ReduceFpsWhenInactive != null && UO.World?.InGame == true && ++_agentSeconds % 5 == 0
                    && DisplayServer.GetName() != "headless")
                {
                    GD.Print($"[GUO] agent: client draws {_totalFrames}/s, focused={DisplayServer.WindowIsFocused()}");
                }

                _totalFrames = 0;
                _currentFpsTime = 0;
            }

            // PORT DEVIATION (GUO): an agent run ignores ReduceFPSWhenInactive (Main.ReduceFpsWhenInactive
            // false), or with --reduce-fps applies it by the window's real focus, which IsActive hides there.
            bool slow = GUO.Host.Main.ReduceFpsWhenInactive switch
            {
                false => false,
                true => !DisplayServer.WindowIsFocused(),
                null => !IsActive,
            };
            double x = _intervalFixedUpdate[
                slow
                && ProfileManager.CurrentProfile != null
                && ProfileManager.CurrentProfile.ReduceFPSWhenInactive
                    ? 1
                    : 0
            ];
            _suppressedDraw = false;

            if (_totalElapsed > x)
            {
                _totalElapsed %= x;
            }
            else
            {
                // PORT DEVIATION (GUO): upstream also calls SuppressDraw() and
                // sleeps a millisecond here. _Process is Godot's main thread;
                // sleeping in it stalls the engine, not just the client. The
                // flag alone still does the job it is here for -- skipping the
                // draw when the window is inactive and the profile asks for a
                // slower frame -- and Engine.MaxFps does the pacing.
                _suppressedDraw = true;
            }

            runtimeAt = RuntimeTimings.Add(RuntimeTimings.Stage.Pacing, runtimeAt);
            UO.GameCursor?.Update();
            runtimeAt = RuntimeTimings.Add(RuntimeTimings.Stage.Cursor, runtimeAt);
            Audio?.Update();
            runtimeAt = RuntimeTimings.Add(RuntimeTimings.Stage.Audio, runtimeAt);


            for (var i = _queuedActions.Count - 1; i >= 0; i--)
            {
                (var time, var fn) = _queuedActions[i];

                if (Time.Ticks > time)
                {
                    fn();
                    _queuedActions.RemoveAt(i);
                    break;
                }
            }
            RuntimeTimings.Add(RuntimeTimings.Stage.QueuedActions, runtimeAt);
        }

        /// <remarks>
        /// PORT DEVIATION (GUO): upstream calls this Draw. A CanvasItem
        /// already has a Draw -- the C# event for Godot's draw signal -- and
        /// a method of that name would hide it.
        /// </remarks>
        private void DrawFrame()
        {
            _renderTargets.ClearCloudFrame(); // PORT DEVIATION (GUO): EVERY frame, including early return.
            // PORT DEVIATION (GUO): upstream reads Window.ClientBounds; only its
            // size is used, and the position is a costly OS query every frame.
            Vector2I windowSize = DrawableSize();
            Rectangle windowBounds = new Rectangle(0, 0, windowSize.X, windowSize.Y);

            if (windowBounds.Width <= 0 || windowBounds.Height <= 0)
            {
                // PORT DEVIATION (GUO): upstream has no such case -- FNA does
                // not run without a device. Godot does: --headless reports a
                // zero-size window, no render target can be made for it, and
                // the first Clear then has nothing to clear and throws, once
                // per frame. The client still boots, loads and updates this
                // way, which is what the smoke test uses it for. It just does
                // not draw.
                return;
            }

            _renderTargets.EnsureSizes(
                this,
                new Rectangle(0, 0, windowBounds.Width, windowBounds.Height),
                Scene.Camera.Bounds,
                DpiScale
            );

            _renderTargets.BeginCloudFrame(Scene, _uoSpriteBatch); // PORT DEVIATION (GUO): current scene/world identity.
            Profiler.EndFrame();
            Profiler.BeginFrame();

            if (Profiler.InContext(Profiler.ProfilerContext.OUT_OF_CONTEXT))
            {
                Profiler.ExitContext(Profiler.ProfilerContext.OUT_OF_CONTEXT);
            }

            Profiler.EnterContext(Profiler.ProfilerContext.RENDER_FRAME);

            _totalFrames++;

            // PORT DEVIATION (GUO): upstream clears the back buffer to black
            // here. There is no back buffer -- the batcher's canvas items are
            // discarded and rebuilt each frame, which is the same fact, and
            // RenderTargets.Draw covers the window with the tiled background
            // before anything else lands on it.
            // PORT DEVIATION (GUO): only the main complete frame opts into
            // deferred retained hiding. The final composite is the last producer.
            bool canvasFrameCompleted = false;
            bool uiFrameOpen = false;
            try
            {
                _uoSpriteBatch.BeginFrame(
                    deferRetainedHiding: true,
                    deferAtlasFlush: UltimaBatcher2D.SingleAtlasFlush
                );

                if (Scene != null && Scene.IsLoaded && !Scene.IsDestroyed)
                {
                    Scene.Draw(_uoSpriteBatch, _renderTargets);
                }

                bool useUiBatcher = CacheUiPass && _uiSpriteBatch != null && !_embedded
                    && !GUO.Platform.Android.DualScreen.Active
                    && !UltimaBatcher2D.MultiMeshSprites && !UltimaBatcher2D.BatchedWorld;
                if (!useUiBatcher && _uiSpriteBatch != null && _uiTargetRenderedOnce)
                {
                    _uiSpriteBatch.BeginFrame(deferRetainedHiding: true, deferAtlasFlush: true);
                    _uiSpriteBatch.EndFrame(completed: true);
                    _uiTargetRenderedOnce = false;
                }

                UltimaBatcher2D uiBatcher = useUiBatcher ? _uiSpriteBatch : _uoSpriteBatch;
                long uiMutBefore = 0, uiSubBefore = 0, uiClrBefore = 0, uiUncBefore = 0;
                if (useUiBatcher)
                {
                    uiMutBefore = _uiSpriteBatch.LocalNativeMutations;
                    uiSubBefore = RetainedCanvasCommands.Submitted;
                    uiClrBefore = RetainedCanvasCommands.Clears;
                    uiUncBefore = RetainedCanvasCommands.Uncached;
                    _uiSpriteBatch.BeginFrame(deferRetainedHiding: true, deferAtlasFlush: true);
                    uiFrameOpen = true;
                }

                uiBatcher.SetRenderTarget(_renderTargets.UiRenderTarget, discardClear: !useUiBatcher);
                uiBatcher.Clear(Godot.Colors.Transparent);

                if ((UO.World?.InGame ?? false) && SelectedObject.Object is TextObject t)
                {
                    if (t.IsTextGump)
                    {
                        t.ToTopD();
                    }
                    else
                    {
                        UO.World.WorldTextManager?.MoveToTop(t);
                    }
                }

                SelectedObject.HealthbarObject = null;
                SelectedObject.SelectedContainer = null;

                uiBatcher.Begin();
                if (Scene != null && Scene.IsLoaded && !Scene.IsDestroyed)
                {
                    Scene.DrawUI(uiBatcher);
                }
                uiBatcher.End();

                UIManager.Draw(uiBatcher);

                // PORT DEVIATION (GUO): the same gumps again for the second
                // screen of a dual-screen device; a no-op without one. ADR-0009.
                GUO.Platform.Android.DualScreen.Draw(uiBatcher, _renderTargets.UiRenderTarget);

                // PORT DEVIATION (GUO): the idle screen saver, over everything
                // but the cursor. A no-op unless the profile turns it on.
                uiBatcher.Begin();
                // PORT DEVIATION (GUO): ClientBounds' size, without its window-position query.
                GUO.Game.Managers.ScreenSaver.Draw(uiBatcher, _embedded
                    ? new Rectangle(0, 0, _embeddedClientBounds.Width, _embeddedClientBounds.Height)
                    : new Rectangle(0, 0, (int)((float)windowBounds.Width / DpiScale), (int)((float)windowBounds.Height / DpiScale)));
                uiBatcher.End();

                uiBatcher.Begin();
                // PORT DEVIATION (GUO): no cursor while a pad is in use and its
                // pointer idle (ADR-0025, Input.InputMode.PointerHidden), or
                // while the UI is hidden for a clean shot (Renderer.CleanShots).
                bool manageWindowCursor = UsesWindowSoftwareCursor && !GUO.Host.Main.NoFocus;
                bool useWindowPointer = manageWindowCursor
                    && GUO.Input.InputMode.Current == GUO.Input.InputKind.KeyboardMouse;
                if (!GUO.Input.InputMode.PointerHidden && !GUO.Renderer.CleanShots.Hidden
                    && (!manageWindowCursor || (useWindowPointer ? _cursorInActiveWindow : IsActive)))
                {
                    Point position = useWindowPointer
                        ? Mouse.ToLogicalPosition(GetViewport().GetMousePosition())
                        : Mouse.Position;
                    UO.GameCursor?.Draw(uiBatcher, position);
                }
                // PORT DEVIATION (GUO): with the pointer on a dual-screen device's
                // second screen, a badge of the held item on this one. ADR-0009.
                GUO.Platform.Android.DualScreen.DrawMainBadge(uiBatcher);
                uiBatcher.End();

                uiBatcher.SetRenderTarget(null, discardClear: false);

                bool uiItemsChanged = true, uiCommandsChanged = true;
                if (uiFrameOpen)
                {
                    _uiSpriteBatch.EndFrame(completed: true);
                    uiFrameOpen = false;
                    _uoSpriteBatch.IncludeAuxiliaryFrameStats(_uiSpriteBatch);
                    uiItemsChanged = _uiSpriteBatch.LocalNativeMutations != uiMutBefore;
                    uiCommandsChanged = RetainedCanvasCommands.Submitted != uiSubBefore
                        || RetainedCanvasCommands.Clears != uiClrBefore
                        || RetainedCanvasCommands.Uncached != uiUncBefore;
                }

                _renderTargets.Draw(_uoSpriteBatch);

                // PORT DEVIATION (GUO): BeginFrame uploads what Update decoded;
                // sprites first decoded while drawing (a mobile's equipment for
                // a new action or direction, a new gump or glyph) would show as
                // blank this frame. Upload them before the frame is rendered.
                TextureAtlas.FlushAll();

                RenderTarget2D uiTarget = _renderTargets.UiRenderTarget;
                if (useUiBatcher && uiTarget != null && !uiTarget.IsDisposed)
                {
                    long atlasUploads = TextureAtlas.PageUploads + TextureAtlas.PageCreations;
                    long minimapUploads = GUO.Game.UI.Gumps.MiniMapGump.OwnTextureUploads;
                    long clearEpoch = uiTarget.ClearEpoch;
                    bool uiTexturesChanged = atlasUploads != _lastUiAtlasUploads || minimapUploads != _lastUiMinimapUploads;
                    bool canSkipUiViewport = _uiTargetRenderedOnce && !uiItemsChanged && !uiCommandsChanged && !uiTexturesChanged
                        && LastUiPictureWasDrawn
                        && !GUO.Game.Managers.ScreenSaver.Active
                        && ReferenceEquals(uiTarget, _lastCachedUiTarget)
                        && clearEpoch == _lastUiClearEpoch
                        && _uiPaletteEpoch == _lastUiPaletteEpoch;
                    CountUiPass(canSkipUiViewport, uiItemsChanged, uiCommandsChanged, uiTexturesChanged);
                    bool verifyUi = canSkipUiViewport && VerifyUiReuse(uiTarget);
                    SubViewport.UpdateMode desiredUiMode = canSkipUiViewport && !verifyUi
                        ? SubViewport.UpdateMode.Disabled
                        : SubViewport.UpdateMode.Always;
                    if (uiTarget.ViewportNode.RenderTargetUpdateMode != desiredUiMode)
                    {
                        uiTarget.ViewportNode.RenderTargetUpdateMode = desiredUiMode;
                    }

                    if (!canSkipUiViewport)
                    {
                        _uiRecordedAtFrame = Engine.GetFramesDrawn();
                        _lastCachedUiTarget = uiTarget;
                        _lastUiAtlasUploads = atlasUploads;
                        _lastUiMinimapUploads = minimapUploads;
                        _lastUiClearEpoch = clearEpoch;
                        _lastUiPaletteEpoch = _uiPaletteEpoch;
                        _uiTargetRenderedOnce = true;
                    }
                }
                else if (uiTarget != null && !uiTarget.IsDisposed)
                {
                    _uiTargetRenderedOnce = false;
                    if (uiTarget.ViewportNode.RenderTargetUpdateMode != SubViewport.UpdateMode.Always)
                    {
                        uiTarget.ViewportNode.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
                    }
                }
#if DEBUG
                _verifyAtlasAtPreDraw = true;
#endif
                // The land array copies the pages as well; bring it up to date
                // for the same frame. A no-op when no page changed.
                LandPages.Sync();
                GUO.Host.MobileRenderTrace.CompleteFrame();

                canvasFrameCompleted = true;
            }
            finally
            {
                // Abort cleanup never replaces the original draw exception.
                if (!canvasFrameCompleted)
                {
                    // PORT DEVIATION (GUO): the interface it recorded was not drawn. The next frame would find
                    // nothing new in it and show the picture from before.
                    _lastCachedUiTarget = null;
                    _renderTargets.ClearCloudFrame(); // PORT DEVIATION (GUO): abort publication.
                }
                if (uiFrameOpen) _uiSpriteBatch.EndFrame(canvasFrameCompleted);
                _uoSpriteBatch.EndFrame(canvasFrameCompleted);
            }

            Profiler.ExitContext(Profiler.ProfilerContext.RENDER_FRAME);
            Profiler.EnterContext(Profiler.ProfilerContext.OUT_OF_CONTEXT);

            Plugin.ProcessDrawCmdList();
        }

        private float _screenScale = Settings.GlobalSettings.ScreenScale;
        public float ScreenScale {
            get => _screenScale;
            set {
                if (value != _screenScale) {
                    _screenScale = value;
                    UO.GameCursor?.CreateGraphic(RequestedScale);
                }
            }
        }

        /// <summary>
        /// PORT DEVIATION (GUO): upstream reads
        /// <c>SDL_GetWindowDisplayScale</c>, which is the scale of the display
        /// the window is currently on. Godot states the same fact per screen,
        /// except on Windows; see Platform.DisplayScale and ADR-0063. A change
        /// is taken up in Update, never while a button is held.
        /// </summary>
        public float DpiScale => Scene is LoginScene && Area.Scale > 0 ? Area.Scale : RequestedScale;

        internal float RequestedScale
        {
            get
            {
                if (_screenDpi <= 0)
                {
                    _screenDpi = ReadSystemScale();
                }

                return _screenDpi * ScreenScale;
            }
        }

        private float _screenDpi;
        private long _screenScaleReadAt;

        private float ReadSystemScale()
        {
            int screen = DisplayServer.WindowGetCurrentScreen();

            return !_embedded && GUO.Platform.DisplayScale.Following
                ? GUO.Platform.DisplayScale.System(screen)
                : GUO.Platform.DisplayScale.Engine(screen);
        }

        /// <summary>PORT DEVIATION (GUO): the monitor's share of DpiScale.</summary>
        public float SystemScale => RequestedScale / ScreenScale;

        /// <summary>
        /// PORT DEVIATION (GUO): how much larger a client unit is than before
        /// ADR-0063, recorded with saved window positions. 1 on touch, whose
        /// start-up sizing divides the monitor's scale out again.
        /// </summary>
        public float LayoutScale => GUO.Input.Touch.TouchInput.Enabled
            ? 1f
            : SystemScale / GUO.Platform.DisplayScale.Engine(DisplayServer.WindowGetCurrentScreen());

        /// <summary>PORT DEVIATION (GUO): read the monitor's scale at the next frame.</summary>
        public void InvalidateDisplayScale() => _screenScaleReadAt = 0;

        /// <summary>
        /// PORT DEVIATION (GUO): take up a changed scale, at most every half
        /// second (finding the window's screen enumerates the monitors) and at
        /// once after a DPI or size change.
        /// </summary>
        private void RefreshDisplayScale()
        {
            long now = System.Environment.TickCount64;

            if (_screenScaleReadAt != 0 && now - _screenScaleReadAt < 500)
            {
                return;
            }

            if (Mouse.LButtonPressed || Mouse.RButtonPressed || Mouse.MButtonPressed || UIManager.IsDragging
                || UO.GameCursor?.ItemHold.Enabled == true)
            {
                return;
            }

            _screenScaleReadAt = now;
            float scale = ReadSystemScale();

            if (_screenDpi <= 0 || Math.Abs(scale - _screenDpi) < 0.001f)
            {
                _screenDpi = scale;

                return;
            }

            float before = RequestedScale;
            _screenDpi = scale;

            if (GUO.Input.Touch.TouchInput.Enabled)
            {
                GUO.Input.Touch.TouchInput.ApplyScreenScale(GUO.Input.Touch.TouchInput.RequestedScale);
            }

            float after = RequestedScale;

            if (Math.Abs(after - before) < 0.001f)
            {
                return;
            }

            GD.Print($"[GUO] display scale: {before:0.00} -> {after:0.00}");
            // The hardware cursor follows the monitor, never every intermediate
            // painting scale during a drag. Software cursors already scale with UI.
            UO.GameCursor?.CreateGraphic(after);
            if (DesktopLayout && Scene is LoginScene desktopLogin)
            {
                // Resizing a tiled window or restoring a maximised one on
                // every DPI notification fights the window manager.
                desktopLogin.FitWindow(scaleChanged: true);
                LayoutDesktop(DrawableSize());
                return;
            }

            GUO.Platform.DisplayScale.MoveOpenWindows(before / after);

            if (Scene is LoginScene login)
            {
                login.FitWindow();
            }
            else if (Scene is GameScene)
            {
                DisplayServer.WindowSetMinSize(new Vector2I(ScaleWithDpi(640), ScaleWithDpi(480)));

                if (DesktopLayout)
                {
                    LayoutDesktop(DrawableSize());
                }
                else if (ProfileManager.CurrentProfile is { GameWindowFullSize: true }
                    && UIManager.GetGump<WorldViewportGump>() is { } viewport)
                {
                    Vector2I window = DisplayServer.WindowGetSize();
                    viewport.ResizeGameWindow(new Point(window.X, window.Y));
                    viewport.X = -5;
                    viewport.Y = -5;
                }
            }
        }

        public int ScaleWithDpi(int value, float previousDpi = 1)
        {
            return (int)Math.Round((value / previousDpi) * DpiScale);
        }

        public override void _Notification(int what)
        {
            // Godot's notification constants are long; the override takes int.
            switch ((long)what)
            {
                case NotificationWMDpiChange:
                    InvalidateDisplayScale(); // PORT DEVIATION (GUO): see DpiScale

                    break;

                case NotificationWMSizeChanged:
                    OnViewportSizeChanged();

                    break;

                case NotificationApplicationFocusIn:
                    Activated?.Invoke(this, EventArgs.Empty);
                    Plugin.OnFocusGained();

                    break;

                case NotificationApplicationFocusOut:
                    if (GUO.Input.Touch.TouchInput.Enabled) GUO.Input.Touch.TouchInput.CancelGesture();
                    // PORT DEVIATION (GUO): the key-ups SDL raises when focus goes; see GodotInput.ReleaseHeldKeys.
                    GodotInput.ReleaseHeldKeys();
                    GUO.Input.Gamepad.GamepadInput.OnFocusLost(); // PORT DEVIATION (GUO)
                    Deactivated?.Invoke(this, EventArgs.Empty);
                    Plugin.OnFocusLost();

                    break;

                // PORT DEVIATION (GUO): a phone does not close the client, it
                // pauses it and later kills it without a word, so nothing
                // upstream saves on exit would ever be saved there. On the
                // pause the profile and the settings are written as GameScene
                // .Unload and UnloadContent write them; the desktop never
                // receives this notification.
                case NotificationApplicationPaused:
                    if (GUO.Input.Touch.TouchInput.Enabled) GUO.Input.Touch.TouchInput.CancelGesture();
                    if (GUO.Input.Touch.TouchInput.Enabled)
                    {
                        SaveOnPause();
                    }

                    break;

                // PORT DEVIATION (GUO): Android's Back button. Upstream has no
                // such key; Godot would quit on it, which project.godot turns off
                // (quit_on_go_back) so BackButton can close a gump, lower the
                // keyboard or ask the upstream quit question instead.
                case NotificationWMGoBackRequest:
                    GUO.Input.Touch.BackButton.Handle();

                    break;

                // Upstream's SDL_EVENT_WINDOW_MOUSE_ENTER / _LEAVE. Godot
                // reports these as window notifications rather than events,
                // so they are here and not in the input layer.
                case NotificationWMMouseEnter:
                    Mouse.MouseInWindow = true;
                    UpdateWindowCursor();

                    break;

                case NotificationWMMouseExit:
                    Mouse.MouseInWindow = false;
                    UpdateWindowCursor();
                    break;

                case NotificationWMWindowFocusIn:
                case NotificationWMWindowFocusOut:
                    GUO.Input.Gamepad.GamepadInput.OnFocusLost(); // PORT DEVIATION (GUO)
                    UpdateWindowCursor();
                    break;
            }
        }

        /// <summary>
        /// PORT DEVIATION (GUO): what the desktop saves when the client is
        /// closed, saved when a touch device puts the client in the
        /// background instead; see the notification above.
        /// </summary>
        private void SaveOnPause()
        {
            try
            {
                if (Scene is GameScene game && UO.World != null && UO.World.InGame && ProfileManager.CurrentProfile != null)
                {
                    if (ProfileManager.CurrentProfile.SaveScaleAfterClose)
                    {
                        ProfileManager.CurrentProfile.DefaultScale = game.Camera.Zoom;
                    }

                    ProfileManager.CurrentProfile.Save(UO.World, ProfileManager.ProfilePath);
                }

                Settings.GlobalSettings.Save();
                Log.Trace("Saved on pause");
            }
            catch (Exception ex)
            {
                Log.Error($"Save on pause failed: {ex.Message}");
            }
        }

        private void WindowOnClientSizeChanged(int width, int height)
        {
            // PORT DEVIATION (GUO): folds/rotations change both available size and safe art scale.
            if (GUO.Input.Touch.TouchInput.Enabled)
            {
                GUO.Input.Touch.TouchInput.CancelGesture();
                GUO.Input.Touch.TouchInput.ApplyScreenScale(GUO.Input.Touch.TouchInput.RequestedScale);
                if (Scene is LoginScene login) login.RecenterForDevice();
            }
            if (width <= 0 || height <= 0) return;
            if (Scene is GameScene && !IsWindowMaximized() && Window.AllowUserResizing)
            {
                if (ProfileManager.CurrentProfile != null)
                    ProfileManager.CurrentProfile.WindowClientBounds = new Point(width, height);
            }

            if (DesktopLayout)
            {
                LayoutDesktop(new Vector2I(width, height));
                return;
            }

            WorldViewportGump viewport = UIManager.GetGump<WorldViewportGump>();

            if (viewport != null && ProfileManager.CurrentProfile != null && ProfileManager.CurrentProfile.GameWindowFullSize)
            {
                viewport.ResizeGameWindow(new Point(width, height));
                viewport.X = -5;
                viewport.Y = -5;
            }
        }

        /// <summary>
        /// PORT DEVIATION (GUO): internal rather than private, because the
        /// PrintScreen key reaches it from the input layer now instead of
        /// from an event filter that lived in this class.
        /// </summary>
        internal void TakeScreenshot()
        {
            string screenshotsFolder = FileSystemHelper.CreateFolderIfNotExists(
                CUOEnviroment.ExecutablePath,
                "Data",
                "Client",
                "Screenshots"
            );

            string path = Path.Combine(
                screenshotsFolder,
                $"screenshot_{DateTime.Now:yyyy-MM-dd_hh-mm-ss}.png"
            );

            // PORT DEVIATION (GUO): upstream reads the back buffer into a
            // Color[], wraps it in a Texture2D and calls SaveAsPng. Godot's
            // viewport hands back the finished frame as an Image, which saves
            // itself.
            Image image = GetViewport().GetTexture().GetImage();

            Error error = image.SavePng(path);

            if (error != Error.Ok)
            {
                Log.Error($"could not save screenshot to '{path}': {error}");

                return;
            }

            string message = string.Format(ResGeneral.ScreenshotStoredIn0, path);

            if (
                ProfileManager.CurrentProfile == null
                || ProfileManager.CurrentProfile.HideScreenshotStoredInMessage
            )
            {
                Log.Info(message);
            }
            else
            {
                GameActions.Print(UO.World, message, 0x44, MessageType.System);
            }
        }

        /// <summary>
        /// The OS window, in the shape upstream's call sites expect of FNA's
        /// <c>GameWindow</c>.
        /// </summary>
        /// <remarks>
        /// PORT DEVIATION (GUO): FNA hands the game a GameWindow object.
        /// Godot's window is <see cref="DisplayServer"/>, a static, so this is
        /// a thin front for it rather than something that owns state. It
        /// exists so the ~15 <c>Client.Game.Window.X</c> call sites across the
        /// client port unchanged.
        /// </remarks>
        internal sealed class GameWindow
        {
            /// <summary>
            /// The native HWND (or X11/Wayland equivalent). Only the plugin
            /// host and UoAssist want it, and only to hand to the OS.
            /// </summary>
            public IntPtr Handle =>
                (IntPtr)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);

            public Rectangle ClientBounds
            {
                get
                {
                    Vector2I position = DisplayServer.WindowGetPosition();
                    Vector2I size = DisplayServer.WindowGetSize();

                    return new Rectangle(position.X, position.Y, size.X, size.Y);
                }
            }

            public bool AllowUserResizing
            {
                get => !DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.ResizeDisabled);
                set
                {
                    DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.ResizeDisabled, !value);
                    GUO.Platform.WindowPlacement.KeepShown(); // PORT DEVIATION (GUO): Godot hides an unfocusable window here.
                }
            }

            public string Title
            {
                set => DisplayServer.WindowSetTitle(value);
            }
        }
    }
}
