#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Map;
using GUO.Renderer;

/// <summary>
/// Map blocks are read and built ahead of the view, within a time budget per frame, instead of all at once in the frame that
/// first shows them (the gather in GameScene). After a jump the view fills in from its centre; while it moves, blocks load in
/// front of it; at rest the ring around it completes and then nothing more happens. Whatever needs the whole view (picking,
/// captures) calls <see cref="FinishLoading"/> first.
/// </summary>
/// <remarks>
/// Only the moment of reading and building moves: the blocks are loaded by the same calls (Map.GetChunk2, ChunkMesh.Build) on
/// the main thread, so the finished picture is the same. Loaded blocks count as used (GetChunk2 stamps them), so freeing
/// unused blocks leaves them. Off (the draw loads everything at once, as the game does) for the first world frame, under a
/// frozen capture clock, and with GUO_EDITOR_LOAD_AHEAD=0.
/// </remarks>
internal sealed partial class WorldHost
{
    // Processor time a frame may spend loading, in milliseconds: the first frame after a jump, each later frame while what
    // is on screen still loads, and the least and most while the view moves or rests.
    private const double FirstFrameMs = 1.0, FillMs = 48.0, MoveMs = 1.5, RestMs = 4.0, MostMs = 8.0;
    private const int RingBlocks = 2, LeadBlocks = 3;
    // This few blocks missing on screen load at once, so a slow pan never shows a hole.
    private const int AtOnce = 6;

    // Loading order: on screen at its own height, may still show there (tall things beyond the edge), the rest of the square
    // the draw walks, in front of the movement, the ring around.
    private enum Tier { OnScreen, MayShow, InView, Lead, Ring }

    private readonly record struct Pending(int X, int Y, Tier Tier, float Distance);

    private readonly List<Pending> _pending = new();
    private int _next, _pendingInView, _pendingOnScreen;
    private (Map Map, int X0, int Y0, int X1, int Y1, int Ax0, int Ay0, int Ax1, int Ay1) _planned;
    private bool _filling, _jumped, _drawnPartly;
    private int _lastTileX, _lastTileY, _leadX, _leadY;
    private ulong _movedXAt, _movedYAt, _touchedAt;
    private double _blockMs = 0.3;
    private double _laterMs; // what AfterDraw may spend on blocks that are not on screen
    private long _drawsSeen;  // DrawCount at the last AfterDraw

    /// <summary>On by default; off, the draw loads every block it needs at once, as the game does.</summary>
    internal bool LoadAhead { get; set; } = Environment.GetEnvironmentVariable("GUO_EDITOR_LOAD_AHEAD") != "0";

    /// <summary>The last frame drew a part of the view: blocks of its square were not loaded yet.</summary>
    internal bool Loading => _scene?.DrawLoadedBlocksOnly == true;

    /// <summary>Blocks still to load or build, the ring around the view included. Loading goes on only while frames are drawn.</summary>
    internal int AheadPending => _pending.Count - _next;

    /// <summary>Blocks still missing that can show on screen (for the checks).</summary>
    internal int PendingOnScreen => _pendingOnScreen;

    /// <summary>Blocks the loader has loaded or built since the world started (for the checks).</summary>
    internal int AheadLoaded { get; private set; }

    /// <summary>The blocks of the square the next draw walks: how many, and how many are loaded (for the checks).</summary>
    internal (int All, int Loaded) ViewBlocks()
    {
        if (_scene == null || World?.Map == null) return (0, 0);
        var (x0, y0, x1, y1) = ViewRange();
        int all = 0, loaded = 0;
        for (int x = x0; x <= x1; x++)
        {
            for (int y = y0; y <= y1; y++)
            {
                all++;
                if (World.Map.GetChunk2(x, y, load: false) is { IsDestroyed: false }) loaded++;
            }
        }

        return (all, loaded);
    }

    /// <summary>The blocks the gather walks, kept inside the facet.</summary>
    private (int X0, int Y0, int X1, int Y1) ViewRange()
    {
        var (x0, y0, x1, y1) = _scene.GatherBlockRange();
        var size = _game.UO.FileManager.Maps.MapBlocksSize;
        int facet = World.MapIndex;
        int w = size[facet, 0] - 1, h = size[facet, 1] - 1;
        return (Math.Clamp(x0, 0, w), Math.Clamp(y0, 0, h), Math.Clamp(x1, 0, w), Math.Clamp(y1, 0, h));
    }

    private bool Loads => LoadAhead && CaptureTicks == null && World?.Map != null && World.Player != null
        // The first world frame fills the game's object pools from what it loaded; it loads at once, as before.
        && _scene.HasDrawnWorld && !_scene.OverviewActive;

    /// <summary>
    /// Before each draw: plans what is missing and loads what the screen needs, within the frame's budget. The rest (the
    /// square's edge, ahead of the movement, the ring) waits for <see cref="AfterDraw"/>.
    /// </summary>
    private void LoadAheadStep()
    {
        _scene.DrawLoadedBlocksOnly = false;
        _drawnPartly = false;
        _laterMs = 0;
        if (!Loads)
        {
            Forget();
            return;
        }

        Plan();

        if (_jumped || _pendingOnScreen == 0) _filling = false;
        double budget;
        if (_filling)
        {
            budget = FillMs;
        }
        else if (_pendingOnScreen > AtOnce)
        {
            _filling = true;
            budget = FirstFrameMs;
        }
        else
        {
            // A few blocks missing on screen are loaded now, whatever they cost.
            while (_pendingOnScreen > 0) LoadNext();
            bool moving = Godot.Time.GetTicksMsec() - Math.Max(_movedXAt, _movedYAt) < 500;
            _laterMs = Math.Clamp(AheadPending * _blockMs / 10, moving ? MoveMs : RestMs, MostMs);
            budget = 0;
        }

        _jumped = false;
        if (budget > 0) Spend(budget, onScreenOnly: true);
        _scene.DrawLoadedBlocksOnly = _drawnPartly = _pendingInView > 0;
        Touch();
    }

    /// <summary>
    /// After the draw, before the input is read again (WorldView.Pace.cs): the work that can wait, so that it does not stand
    /// between the hand and the picture. Loads the blocks that are not on screen and frees old ones.
    /// </summary>
    internal void AfterDraw()
    {
        if (_scene == null) return;
        // A view at rest draws nothing, so no draw plans a budget: the last plan still holds, and loading goes on.
        if (DrawCount == _drawsSeen)
        {
            _laterMs = RestMs;
            // What it shows and what was loaded around it stays; only the rest grows old while nothing is drawn.
            if (Loads && ReferenceEquals(_planned.Map, World.Map))
            {
                Touch();
                _lastDrawTicks = (uint)Godot.Time.GetTicksMsec();
            }
        }

        _drawsSeen = DrawCount;
        if (_laterMs > 0 && AheadPending > 0 && Loads && ReferenceEquals(_planned.Map, World.Map))
        {
            Spend(_laterMs, onScreenOnly: false);
            LookForRoofsAfterArrivals();
        }

        _laterMs = 0;
        FreeOldBlocks();
    }

    private void Forget()
    {
        _planned = default;
        _pending.Clear();
        _next = _pendingInView = _pendingOnScreen = 0;
        _filling = false;
    }

    private void Spend(double budgetMs, bool onScreenOnly)
    {
        if (AheadPending == 0 || (onScreenOnly && _pendingOnScreen == 0)) return;
        ulong start = Stamp();
        do
        {
            LoadNext();
        }
        // While filling in (onScreenOnly), stop as soon as the screen is loaded, so the finished picture is shown at once.
        while (AheadPending > 0 && (!onScreenOnly || _pendingOnScreen > 0) && Since(start) < budgetMs);
    }

    private static ulong Stamp() => ThreadTime.UnitsPerMs > 0 ? ThreadTime.Stamp() : (ulong)Stopwatch.GetTimestamp();

    private static double Since(ulong start) => ThreadTime.UnitsPerMs > 0
        ? (ThreadTime.Stamp() - start) / ThreadTime.UnitsPerMs
        : ((ulong)Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;

    private void LoadNext()
    {
        Pending p = _pending[_next++];
        if (p.Tier <= Tier.InView) _pendingInView--;
        if (p.Tier <= Tier.MayShow) _pendingOnScreen--;
        ulong start = Stamp();
        World world = World;
        bool inStep = Map.CoverTableVersion == _syncedMap;
        Chunk chunk = world.Map.GetChunk2(p.X, p.Y, load: true); // Arrive prepares it
        if (chunk == null || chunk.IsDestroyed) return;
        if (inStep && !_anyFiltered) Notice(chunk); // known now: no walk through every block for it
        if (chunk.Mesh.IsDirty && !GpuWorld.Enabled) chunk.Mesh.Build(chunk, world);
        Decode(chunk);
        AheadLoaded++;
        _blockMs += (Since(start) - _blockMs) / 16;
    }

    // The draw decodes an object's art the first time it shows it. Decoded now, that costs the budget, not the frame.
    private void Decode(Chunk chunk)
    {
        var arts = _game.UO.Arts;
        for (int x = 0; x < 8; x++)
        {
            for (int y = 0; y < 8; y++)
            {
                for (GameObject o = chunk.GetHeadObject(x, y); o != null; o = o.TNext)
                {
                    if (o is (Static or Multi) && o.AllowedToDraw) arts.GetArt(o.Graphic);
                }
            }
        }
    }

    // A new object is transparent until the game has gone over it once. For leaves that happens after they were queued, so they
    // would be missing from the first picture of their block.
    private static void ShowAtOnce(Chunk chunk)
    {
        for (int x = 0; x < 8; x++)
        {
            for (int y = 0; y < 8; y++)
            {
                for (GameObject o = chunk.GetHeadObject(x, y); o != null; o = o.TNext)
                {
                    if (o is (Static or Multi) && o.AlphaHue == 0) o.AlphaHue = 0xFF;
                }
            }
        }
    }

    // Without loading ahead the draw's own walk loads what is missing, after the game has looked for a roof over the centre.
    // With the cutaway on, the blocks that roof may be in have to be there first.
    private void LoadAtOnce()
    {
        if (Loads || !(_cutawayAtCentre || !_depthPin.Bound) || _scene.OverviewActive || World?.Map == null) return;
        var (x0, y0, x1, y1) = ViewRange();
        for (int x = x0; x <= x1; x++)
        {
            for (int y = y0; y <= y1; y++)
            {
                World.Map.GetChunk2(x, y, load: true);
            }
        }
    }

    // A roof in a block that has only just arrived counts from now on.
    private void LookForRoofsAfterArrivals()
    {
        if (!_arrived) return;
        _arrived = false;
        if (!_cutawayAtCentre && _depthPin.Bound) return;
        var before = (Ceiling, RoofsHidden);
        LookForRoofsAgain();
        if (before != (Ceiling, RoofsHidden)) Invalidate();
    }

    // With the cutaway on, the game looks for a roof over the centre once per cell. One in a block that was not loaded then
    // would stay in the way until the view moves.
    private void LookForRoofsAgain()
    {
        if (_scene != null && World?.Player != null && (_cutawayAtCentre || !_depthPin.Bound)) _scene.UpdateMaxDrawZ(true);
    }

    private void Plan()
    {
        Map map = World.Map;
        var (x0, y0, x1, y1) = ViewRange();
        Moved(World.Player.X, World.Player.Y, (x1 - x0) * 4);

        var size = _game.UO.FileManager.Maps.MapBlocksSize;
        int facet = World.MapIndex;
        int ax0 = Math.Max(0, x0 - RingBlocks - (_leadX < 0 ? LeadBlocks : 0));
        int ay0 = Math.Max(0, y0 - RingBlocks - (_leadY < 0 ? LeadBlocks : 0));
        int ax1 = Math.Min(size[facet, 0] - 1, x1 + RingBlocks + (_leadX > 0 ? LeadBlocks : 0));
        int ay1 = Math.Min(size[facet, 1] - 1, y1 + RingBlocks + (_leadY > 0 ? LeadBlocks : 0));

        var key = (map, x0, y0, x1, y1, ax0, ay0, ax1, ay1);
        if (key == _planned) return;

        _planned = key;
        _pending.Clear();
        _next = _pendingInView = _pendingOnScreen = 0;
        for (int x = ax0; x <= ax1; x++)
        {
            for (int y = ay0; y <= ay1; y++)
            {
                bool inView = x >= x0 && x <= x1 && y >= y0 && y <= y1;
                Chunk chunk = map.GetChunk2(x, y, load: false); // touches it, so it counts as used
                // A loaded block in the view builds its own mesh in the draw, as before; one outside may as well be ready.
                if (chunk is { IsDestroyed: false } && (inView || !chunk.Mesh.IsDirty)) continue;

                var (onScreen, distance) = _scene.BlockOnScreen(x, y, map.GetTileZ((x << 3) + 4, (y << 3) + 4));
                Tier tier = !inView
                    ? (x * 2 - x0 - x1) * _leadX + (y * 2 - y0 - y1) * _leadY > 0 ? Tier.Lead : Tier.Ring
                    : onScreen ? Tier.OnScreen : _scene.BlockMayShow(x, y) ? Tier.MayShow : Tier.InView;
                _pending.Add(new Pending(x, y, tier, distance));
                if (tier <= Tier.InView) _pendingInView++;
                if (tier <= Tier.MayShow) _pendingOnScreen++;
            }
        }

        _pending.Sort(static (a, b) => a.Tier != b.Tier ? a.Tier.CompareTo(b.Tier) : a.Distance.CompareTo(b.Distance));
    }

    // The direction of travel, per axis, from the stand-in player's steps. A move of over half the square is a jump.
    private void Moved(int px, int py, int jump)
    {
        int dx = px - _lastTileX, dy = py - _lastTileY;
        (_lastTileX, _lastTileY) = (px, py);
        ulong now = Godot.Time.GetTicksMsec();
        if (Math.Abs(dx) > jump || Math.Abs(dy) > jump)
        {
            (_leadX, _leadY, _movedXAt, _movedYAt) = (0, 0, 0, 0);
            _jumped = true;
            return;
        }

        if (dx != 0) (_leadX, _movedXAt) = (Math.Sign(dx), now);
        else if (now - _movedXAt > 500) _leadX = 0;
        if (dy != 0) (_leadY, _movedYAt) = (Math.Sign(dy), now);
        else if (now - _movedYAt > 500) _leadY = 0;
    }

    // Stamps the planned blocks as used twice a second, so freeing unused blocks leaves them.
    private void Touch()
    {
        ulong now = Godot.Time.GetTicksMsec();
        if (now - _touchedAt < 500) return;
        _touchedAt = now;
        var (map, _, _, _, _, ax0, ay0, ax1, ay1) = _planned;
        if (map == null || !ReferenceEquals(map, World.Map)) return;
        for (int x = ax0; x <= ax1; x++)
        {
            for (int y = ay0; y <= ay1; y++)
            {
                map.GetChunk2(x, y, load: false);
            }
        }
    }

    /// <summary>
    /// The one call for whatever needs the whole view: loads every block the draw walks, now. True when the last frame drew
    /// only a part or a block was loaded here: the caller draws again before it reads the frame.
    /// </summary>
    internal bool FinishLoading()
    {
        if (_scene == null) return false;
        bool partly = _drawnPartly;
        _drawnPartly = false;
        _scene.DrawLoadedBlocksOnly = false;
        if (!Loads) return partly;

        _planned = default; // the view may have moved since the last draw
        Plan();
        _filling = _jumped = false;
        int before = AheadLoaded;
        while (AheadPending > 0 && _pending[_next].Tier <= Tier.InView) LoadNext();
        return partly || AheadLoaded != before;
    }
}
#endif
