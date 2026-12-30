#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Renderer.Water;

/// <summary>
/// The World view draws only when its picture would differ: the camera, the pointer, the map, a switch, an overlay or a frame
/// of animated art. At rest the game's render targets stop rendering and keep their last picture. Animated art (water, fire)
/// moves at the game's own pace, the same <c>AnimatedStaticsManager</c> step the game runs, unless switched off.
/// </summary>
internal sealed partial class WorldHost
{
    // Draws made after a change to the view or the world: what one draw brings in (a mesh, a render target) shows in the next.
    // The view does not fade objects (Profile.UseObjectsFading is off), so there is no fade to wait out.
    internal const int SettleDraws = 2;

    // Everything the picture is made from that can change without the view being told. The pointer only picks, so a move of
    // it alone needs one draw and no settling.
    private readonly record struct ViewLook(Vector2I Size, Vector2I Pointer, int Facet, int X, int Y, int Z, Vector3 Offset,
        float Zoom, bool Roofs, bool Cutaway, string Water, int Season, int Light, long Live, int Switches, bool Preview);

    private ViewLook _drawn;
    private long _drawnCover = -1;  // the map's block table, and the loader's count, at the last draw
    private int _drawnLoaded;
    private bool _changed = true;
    private int _settle;
    private int _drawnOnFrame;
    private bool _resting;
    private readonly List<(SubViewport View, SubViewport.UpdateMode Mode)> _paused = new();
    private readonly List<ulong> _targets = new(); // the render targets the last draw drew into
    private long _liveSeen;

    // A capture has its own art clock: the deadlines it sets lie in its own time, and the view would wait for them.
    private AnimatedStaticsManager _artClock, _captureClock;
    private readonly Dictionary<ushort, sbyte> _drawnFrames = new();
    private bool _animate = true;

    /// <summary>Draws made since the view was built, and the main thread's time in them (the smoke check).</summary>
    internal long DrawCount { get; private set; }
    internal double DrawMilliseconds { get; private set; }

    /// <summary>Water, fire and other animated art move as they do in the game; off, they stand still.</summary>
    public bool Animate
    {
        get => _animate;
        set
        {
            if (_animate == value)
            {
                return;
            }

            _animate = value;
            if (!value)
            {
                StillArt();
            }

            Invalidate();
        }
    }

    /// <summary>The world changed in a way the view cannot see by itself: draw it again.</summary>
    public void Invalidate() => _changed = true;

    /// <summary>
    /// Once a frame, before it is known whether to draw: the loaded blocks brought in line and the game's animation step.
    /// </summary>
    public void Tick()
    {
        if (_scene == null)
        {
            return;
        }

        GUO.Time.Ticks = CaptureTicks ?? (uint)Godot.Time.GetTicksMsec();
        // The live feed moved, added or took away something: what is in the blocks is looked at again, and drawn.
        if (_liveSeen != LiveObjects.Version)
        {
            _liveSeen = LiveObjects.Version;
            _changed = true;
        }

        if (SyncBlocks())
        {
            _changed = true;
        }

        StepAnimation();
    }

    /// <summary>Draw in every frame, changed or not: to measure what a frame costs. Off for everyone else.</summary>
    internal bool DrawEveryFrame { get; set; }

    /// <summary>True when a draw now would give another picture than the last one.</summary>
    public bool NeedsDraw(Vector2I size, Vector2I? mouse) =>
        _scene != null && size.X > 0 && size.Y > 0 &&
        (DrawEveryFrame || _changed || _settle > 0 || _drawnPartly || CaptureTicks != null || MovesEveryFrame || !LookNow(size, mouse).Equals(_drawn)
            || TargetsReplaced() || ArtMoved());

    /// <summary>True from a draw until the engine has rendered it.</summary>
    internal bool DrawNotRendered => Engine.GetFramesDrawn() <= _drawnOnFrame;

    /// <summary>True when what the last draw picked may be out of date: the view or the world moved since.</summary>
    public bool PickStale(Vector2I size, Vector2I? mouse) => _scene != null && (_changed || !LookNow(size, mouse).Equals(_drawn));

    /// <summary>
    /// Stops the game's render targets rendering while nothing is drawn into them; their textures keep the last picture.
    /// <see cref="Draw"/> starts them again. Only after the engine has rendered the last draw.
    /// </summary>
    public void Rest()
    {
        if (_resting || _canvas == null || !GodotObject.IsInstanceValid(_canvas) || Engine.GetFramesDrawn() <= _drawnOnFrame)
        {
            return;
        }

        _resting = true;
        Pause(_canvas);
    }

    private void Pause(Node under)
    {
        foreach (Node child in under.GetChildren())
        {
            // A target set to render once, or not at all, stays as the renderer set it.
            if (child is SubViewport { RenderTargetUpdateMode: SubViewport.UpdateMode.Always or SubViewport.UpdateMode.WhenVisible
                    or SubViewport.UpdateMode.WhenParentVisible } view)
            {
                _paused.Add((view, view.RenderTargetUpdateMode));
                view.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            }

            Pause(child);
        }
    }

    private void NoteTargets(Node under)
    {
        foreach (Node child in under.GetChildren())
        {
            if (child is SubViewport && !child.IsQueuedForDeletion())
            {
                _targets.Add(child.GetInstanceId());
            }

            NoteTargets(child);
        }
    }

    // A target made anew holds nothing, at the same size too.
    private bool TargetsReplaced()
    {
        foreach (ulong id in _targets)
        {
            if (!GodotObject.IsInstanceIdValid(id) || GodotObject.InstanceFromId(id) is not Node target || target.IsQueuedForDeletion())
            {
                return true;
            }
        }

        return false;
    }

    private void Resume()
    {
        _resting = false;
        foreach ((SubViewport view, SubViewport.UpdateMode mode) in _paused)
        {
            if (GodotObject.IsInstanceValid(view) && view.RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled)
            {
                view.RenderTargetUpdateMode = mode;
            }
        }

        _paused.Clear();
    }

    private ViewLook LookNow(Vector2I size, Vector2I? mouse)
    {
        World world = World;
        PlayerMobile player = world?.Player;
        return new ViewLook(
            size,
            mouse ?? new Vector2I(int.MinValue, int.MinValue),
            Facet,
            X,
            Y,
            Z,
            player?.Offset ?? Vector3.Zero,
            _scene.Camera.Zoom,
            ShowRoofs,
            CutawayAtCentre,
            WaterStyle,
            (int)Season,
            world == null ? 0 : (world.Light.Overall << 8) | (world.Light.Personal & 0xFF),
            LiveObjects.Version,
            _switches,
            world != null && WaterRender.EditorWorld == world); // the Water panel's preview is on
    }

    // Counted after a draw, so the next NeedsDraw compares with what is on screen.
    private void Drawn(Vector2I size, Vector2I? mouse)
    {
        ViewLook now = LookNow(size, mouse);
        // A draw that shows blocks for the first time counts as a change too: what is new in a block (leaves, a mesh, an
        // alpha) shows fully only in a later draw, and a resting view would otherwise keep the first one.
        bool broughtIn = AheadLoaded != _drawnLoaded || GUO.Game.Map.Map.CoverTableVersion != _drawnCover;
        (_drawnLoaded, _drawnCover) = (AheadLoaded, GUO.Game.Map.Map.CoverTableVersion);
        if (_changed || broughtIn || !(now with { Pointer = default }).Equals(_drawn with { Pointer = default }))
        {
            _settle = SettleDraws;
        }
        else if (_settle > 0)
        {
            _settle--;
        }

        _changed = false;
        _drawn = now;
        _drawnFrames.Clear();
        var entries = _game.UO.FileManager.Arts.File.Entries;
        foreach (ushort graphic in _animatedArt)
        {
            int i = graphic + 0x4000;
            if (i < entries.Length)
            {
                _drawnFrames[graphic] = entries[i].AnimOffset;
            }
        }

        // Asked for only while the view rests: a view that moves is drawn anyway, and must not pay for the walk.
        if (_settle == 0)
        {
            _targets.Clear();
            NoteTargets(_canvas);
        }

        _lastDrawTicks = GUO.Time.Ticks;
        _drawnOnFrame = Engine.GetFramesDrawn();
        DrawCount++;
    }

    // Art the game draws differently every frame: a water style and the water wobble (their clock), the wide-zoom overview
    // (still building, and glowing), realtime lights (they flicker), and the Water panel's preview.
    private bool MovesEveryFrame
    {
        get
        {
            Profile profile = ProfileManager.CurrentProfile;
            if (profile == null)
            {
                return false;
            }

            if (_scene.OverviewActive || profile.LightingSpeedMode || WaterRender.EditorWorld == World)
            {
                return true;
            }

            return _animate && _waterInView && (WaterRender.IsStyled(profile) || profile.AnimatedWaterEffect);
        }
    }

    // The game's own animation step (GameScene.Update), which only the game scene runs.
    private void StepAnimation()
    {
        if (!_animate || _game == null)
        {
            return;
        }

        ref AnimatedStaticsManager clock = ref _artClock;
        if (CaptureTicks != null) clock = ref _captureClock;
        if (clock == null)
        {
            clock = new AnimatedStaticsManager();
            clock.Initialize();
        }

        clock.Process();
    }

    // The capture's time was not the real one: nothing that it gave a deadline, or stamped as used, may wait for it.
    private void ReleaseCaptureClock()
    {
        _captureClock = null;
        uint now = (uint)Godot.Time.GetTicksMsec();
        GUO.Time.Ticks = now;
        _lastDrawTicks = Math.Min(_lastDrawTicks, now);
        if (World?.Map is { } map)
        {
            long latest = (long)now + Constants.CLEAR_TEXTURES_DELAY;
            foreach (GUO.Game.Map.Chunk chunk in map.GetUsedChunks())
            {
                if (chunk is { IsDestroyed: false }) chunk.LastAccessTime = Math.Min(chunk.LastAccessTime, latest);
            }
        }

        Invalidate();
    }

    private bool ArtMoved()
    {
        if (!_animate || _animatedArt.Count == 0)
        {
            return false;
        }

        var entries = _game.UO.FileManager.Arts.File.Entries;
        foreach (ushort graphic in _animatedArt)
        {
            int i = graphic + 0x4000;
            if (i < entries.Length && entries[i].AnimOffset != (_drawnFrames.TryGetValue(graphic, out sbyte drawn) ? drawn : 0))
            {
                return true;
            }
        }

        return false;
    }

    // Every animated graphic back on its first frame, as the view showed it before it animated.
    private void StillArt()
    {
        _artClock = _captureClock = null;
        if (_game == null)
        {
            return;
        }

        var entries = _game.UO.FileManager.Arts.File.Entries;
        var tiles = _game.UO.FileManager.TileData.StaticData;
        for (int i = 0; i < tiles.Length && i + 0x4000 < entries.Length; i++)
        {
            if (tiles[i].IsAnimated)
            {
                entries[i + 0x4000].AnimOffset = 0;
            }
        }
    }

    private void ForgetDrawing()
    {
        Resume();
        _blocks = new();
        _animatedArt.Clear();
        _drawnFrames.Clear();
        _syncedMap = -1;
        _anyFiltered = false;
        _waterInView = false;
        _lastDrawTicks = 0;
        _artClock = _captureClock = null;
        _targets.Clear();
        _arrived = false;
        _drawn = default;
        _changed = true;
        _settle = 0;
    }
}
#endif
