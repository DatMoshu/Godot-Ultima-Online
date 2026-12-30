#if TOOLS
namespace GUO.Editor;

using System;
using System.IO;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Map;
using GUO.Game.Scenes;
using System.Collections.Generic;
using System.Linq;
using GUO.Input;
using Rectangle = GUO.Compat.Rectangle;
using CPoint = GUO.Compat.Point;

/// <summary>
/// The game's own world renderer, running inside the editor: an embedded
/// <c>GameController</c> (ADR-0015) with a <c>World</c>, a <c>GameScene</c>
/// and a stand-in player the camera follows. Nothing here draws on its own;
/// every frame goes through <c>GameScene.Draw</c>, as in the client.
/// </summary>
/// <remarks>
/// <para>
/// What the client would get from a server it does not get here: there is no
/// socket, so no mobiles, no items, and no server-placed multis or decoration.
/// The view shows the map files (land, statics, the client's own patches)
/// and, once a world project is open, its overlay. <c>GameObject.CanBeDrawn</c>
/// applies as in the game, because <c>Client.Game</c> is this controller.
/// </para>
/// <para>
/// The stand-in player is a <c>PlayerMobile</c> with no body: GameScene
/// centres on the player, measures roofs against its height, and gates the
/// whole draw on <c>World.InGame</c>. Moving it is how the camera moves.
/// </para>
/// </remarks>
internal sealed partial class WorldHost : IDisposable
{
    private const uint PlayerSerial = 0x0000_0001;

    private GameController _game;
    private GameScene _scene;
    private Node2D _canvas;
    private WorldProject _project;

    /// <summary>The world project laid over the map, or null.</summary>
    public WorldProject Project => _project;

    // Layer switches. Land, statics and multis go through the game's own
    // AllowedToDraw (which the chunk mesh build honours), set to what the
    // game would set when shown; roofs are the profile's own DrawRoofs.
    // Each loaded block is brought in line when _switches moves on (WorldHost.Blocks.cs).
    private bool _showLand = true, _showStatics = true, _showMultis = true;
    private int _minVisibleZ = -128, _maxVisibleZ = 127;
    private bool _ghostRoofs;
    public bool GhostRoofs { get => _ghostRoofs; set => Switch(ref _ghostRoofs, value); }
    public int MinVisibleZ { get => _minVisibleZ; set => Switch(ref _minVisibleZ, Math.Clamp(value, -128, 127)); }
    public int MaxVisibleZ { get => _maxVisibleZ; set => Switch(ref _maxVisibleZ, Math.Clamp(value, -128, 127)); }

    public bool ShowLand { get => _showLand; set => Switch(ref _showLand, value); }
    public bool ShowStatics { get => _showStatics; set => Switch(ref _showStatics, value); }
    public bool ShowMultis { get => _showMultis; set => Switch(ref _showMultis, value); }

    private void Switch<T>(ref T field, T value) where T : IEquatable<T>
    {
        if (!field.Equals(value))
        {
            field = value;
            _switches++;
        }
    }

    public WorldHost()
    {
        // An edit, undo, a neighbour's block, a project opened or closed: draw the change.
        OverlayChanged += (_, _) => Invalidate();
    }

    private readonly DepthPin _depthPin = new DepthPin();
    private bool _cutawayAtCentre;
    private bool _pointerOnView;

    /// <summary>
    /// True when the editor can hold the scene's ceiling at the top of the
    /// world (ADR-0015, Stable view depth). False only if the game's private
    /// fields changed shape; the view then cuts away at its centre as the
    /// client does.
    /// </summary>
    public bool DepthPinAvailable => _depthPin.Bound;

    /// <summary>
    /// The game's indoor cutaway: hide what stands over the view centre, as
    /// the client does over the player. Off by default in the editor, where
    /// the centre moves with every pan.
    /// </summary>
    public bool CutawayAtCentre
    {
        get => _cutawayAtCentre || !_depthPin.Bound;
        set
        {
            if (_cutawayAtCentre == value)
            {
                return;
            }

            _cutawayAtCentre = value;
            if (value)
            {
                _scene?.UpdateMaxDrawZ(true);
            }
        }
    }

    /// <summary>The scene's current draw ceiling (smoke and the overlay).</summary>
    public int Ceiling => _depthPin.Bound && _scene != null ? _depthPin.MaxZ(_scene) : 127;

    /// <summary>True when the scene skips roofs this frame.</summary>
    public bool RoofsHidden => _depthPin.Bound && _scene != null ? _depthPin.NoDrawRoofs(_scene) : !ShowRoofs;

    /// <summary>
    /// The water style the view draws (ADR-0037): the editor profile's
    /// WaterStyle, "classic" or a style id. The renderer rebuilds the meshes
    /// on its next frame.
    /// </summary>
    public string WaterStyle
    {
        get => ProfileManager.CurrentProfile?.WaterStyle ?? GUO.Renderer.Water.WaterRender.Classic;
        set
        {
            if (ProfileManager.CurrentProfile != null)
            {
                ProfileManager.CurrentProfile.WaterStyle = value;
            }
        }
    }

    public bool ShowRoofs
    {
        get => ProfileManager.CurrentProfile?.DrawRoofs ?? true;
        set
        {
            if (ProfileManager.CurrentProfile != null)
            {
                ProfileManager.CurrentProfile.DrawRoofs = value;
                // The game reads DrawRoofs when the player moves; the editor's
                // view may not move, so read it now. With the depth pinned the
                // next Draw writes the roof flag itself.
                if (_cutawayAtCentre || !_depthPin.Bound)
                {
                    _scene?.UpdateMaxDrawZ(true);
                }
            }
        }
    }

    /// <summary>
    /// The world's season, through the game's own World.ChangeSeason (which
    /// swaps seasonal graphics). A shard sends one per map; the editor has no
    /// shard, so it is chosen here. Meshes of loaded chunks are rebuilt.
    /// </summary>
    public Season Season
    {
        get => World?.Season ?? Season.Summer;
        set
        {
            World world = World;
            if (world?.Map == null || world.Season == value)
            {
                return;
            }

            world.ChangeSeason(value, 0);
            foreach (Chunk chunk in world.Map.GetUsedChunks())
            {
                chunk.Mesh.IsDirty = true;
            }

            // Seasonal graphics come with the game's own flags: apply the switches again, and look what moves.
            _switches++;
            _graphics++;
            Invalidate();
        }
    }

    /// <summary>Raised after the overlay changed blocks: facet and block numbers.</summary>
    public event Action<int, List<int>> OverlayChanged;

    public bool IsBooted => _scene != null;
    public string Error { get; private set; }
    public World World => _game?.UO.World;
    public GameScene Scene => _scene;
    public long BootMilliseconds { get; private set; }

    private uint? _captureTicks;

    // Editor smoke movie capture owns this clock while it records. Normal
    // authoring keeps using wall time; drawing and mobile updates must agree.
    internal uint? CaptureTicks
    {
        get => _captureTicks;
        set
        {
            bool released = _captureTicks != null && value == null;
            _captureTicks = value;
            if (released) ReleaseCaptureClock();
        }
    }

    public int Facet => World?.MapIndex ?? -1;
    public int X => World?.Player?.X ?? 0;
    public int Y => World?.Player?.Y ?? 0;
    public int Z => World?.Player?.Z ?? 0;

    /// <summary>
    /// Loads the install through the game's own path and builds the world.
    /// <paramref name="canvas"/> is the node whose canvas item the batcher
    /// draws into; its render targets are made under it.
    /// </summary>
    public bool Boot(Node2D canvas, int facet, int x, int y, EditorData data)
    {
        if (_scene != null)
        {
            return true;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        _canvas = canvas;
        try
        {
            // Validate before scratch settings, controller attachment or native World loading.
            string overrideFile = data.PrepareWorldOverrideFile();
            // Claim before changing process-wide settings or profiles. A refused
            // controller owns only its private allocation, never global teardown.
            _game = new GameController(embedded: true);
            Client.AttachEmbedded(_game);
            _game.ClaimEmbeddedOwnership();
            // Profile defaults read ClientBounds before LoadEmbedded. Use this
            // canvas's viewport, never the editor's OS window or desktop DPI.
            Vector2 viewportSize = canvas.GetViewport().GetVisibleRect().Size;
            _game.SetEmbeddedClientBounds(new Rectangle(0, 0, (int)viewportSize.X, (int)viewportSize.Y));
            // Settings and the profile are the client's own; they point at a
            // scratch folder under build/ so nothing the editor does touches
            // the player's settings.json or profiles.
            string scratch = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "..", "build", "editor_world"));
            Directory.CreateDirectory(scratch);

            // CUOEnviroment.ExecutablePath is a static read once from the
            // working directory, and the client writes its default tables
            // (Data/Client/*.txt) under it. The game moves the working
            // directory first for this reason (Bootstrap/Main.StartClient); in
            // the editor it would otherwise be the Godot project folder. Read
            // it here, while the directory is the scratch folder, then put the
            // editor's directory back.
            string editorCwd = System.Environment.CurrentDirectory;
            System.Environment.CurrentDirectory = scratch;
            try
            {
                _ = CUOEnviroment.ExecutablePath;
            }
            finally
            {
                System.Environment.CurrentDirectory = editorCwd;
            }
            Settings s = Settings.GlobalSettings;
            s.UltimaOnlineDirectory = data.ClientData;
            s.ClientVersion = data.ClientVersion;
            s.Language = data.ClientLanguage.ToUpperInvariant();
            s.ProfilesPath = Path.Combine(scratch, "profiles");
            ProfileManager.Load("editor", "editor", "editor");

            Profile p = ProfileManager.CurrentProfile;
            p.HighlightGameObjects = false;
            p.UseCircleOfTransparency = false;
            p.UseObjectsFading = false; // a map tool shows what is there at once, not faded in over a fifth of a second
            p.DrawRoofs = true;

            // Upstream loads chair definitions once per process. The editor can
            // reopen a client in this assembly; after claiming exclusive ownership,
            // reload the current definitions without retaining old or partial rows.
            GUO.Game.Data.ChairTable.Table.Clear();
            string previousOverride = s.OverrideFile;
            bool previousVerdata = s.UseVerdata;
            try
            {
                s.OverrideFile = overrideFile;
                s.UseVerdata = data.UseStageVerdata;
                _game.LoadEmbedded(canvas);
            }
            finally
            {
                s.OverrideFile = previousOverride;
                s.UseVerdata = previousVerdata;
            }

            World world = _game.UO.World;
            Map.Arrived = Arrive; // every block, from the first, is prepared as it arrives (WorldHost.Blocks.cs)
            world.MapIndex = facet;
            world.CreatePlayer(PlayerSerial);
            world.Player.Graphic = 0;

            _scene = new GameScene(world) { FullCullMargin = true };
            if (!_depthPin.Bind())
            {
                GD.PrintErr("[GUO editor] GameScene's draw-ceiling fields changed; stable view depth is off and the view cuts away at its centre");
            }

            _game.SetEmbeddedScene(_scene);
            // The map tool zooms far out (whole regions); the game client
            // keeps its own closer range (see Camera.SetZoomRange).
            _scene.Camera.SetZoomRange(0.5f, 10f, 0.25f);
            _scene.Camera.Zoom = 1f;

            GoTo(facet, x, y);
        }
        catch (Exception ex)
        {
            Error = $"{ex.GetType().Name}: {ex.Message}";
            GD.PrintErr($"[GUO editor] world view failed to start: {Error}\n{ex.StackTrace}");
            Dispose();
            return false;
        }

        BootMilliseconds = sw.ElapsedMilliseconds;
        GD.Print($"[GUO editor] world view up in {BootMilliseconds} ms");
        return true;
    }

    /// <summary>Moves the view to a cell, on a facet, standing on the land there.</summary>
    public bool GoTo(int facet, int x, int y)
    {
        World world = World;
        if (world == null)
        {
            return false;
        }

        if (facet != world.MapIndex)
        {
            if (_project != null && world.Map != null)
            {
                int previous = world.MapIndex;
                List<int> restored = _project.Restore(_game.UO.FileManager.Maps, previous);
                ReloadBlocks(previous, restored);
                OverlayChanged?.Invoke(previous, restored);
            }

            world.MapIndex = facet;
            ApplyOverlay();
        }

        if (world.Map == null)
        {
            return false;
        }

        var maps = _game.UO.FileManager.Maps;
        x = Math.Clamp(x, 0, maps.MapsDefaultSize[facet, 0] - 1);
        y = Math.Clamp(y, 0, maps.MapsDefaultSize[facet, 1] - 1);
        sbyte z = world.Map.GetTileZ(x, y);

        PlayerMobile player = world.Player;
        player.RemoveFromTile();
        player.SetInWorldTile((ushort)x, (ushort)y, z);
        LookAtCell();
        return true;
    }

    /// <summary>
    /// One frame: the camera sized to the viewport, the mouse where the
    /// editor's pointer is (so the game's own picking runs), then the draw.
    /// </summary>
    public void Draw(Node host, Vector2I size, Vector2I? mouse)
    {
        if (_scene == null || size.X <= 0 || size.Y <= 0)
        {
            return;
        }

        long at = System.Diagnostics.Stopwatch.GetTimestamp();
        Resume();   // render targets stopped while the view rested
        // Keep bounds current before camera update and picking consume them.
        _game.SetEmbeddedClientBounds(new Rectangle(0, 0, size.X, size.Y));
        GUO.Time.Ticks = CaptureTicks ?? (uint)Godot.Time.GetTicksMsec();
        _scene.Camera.Bounds = new Rectangle(0, 0, size.X, size.Y);

        _pointerOnView = mouse.HasValue;
        CPoint m = mouse.HasValue ? new CPoint(mouse.Value.X, mouse.Value.Y) : new CPoint(-1, -1);
        Mouse.Position = m;
        _scene.Camera.Update(true, 0.016f, m);
        SelectedObject.TranslatedMousePositionByViewport = _scene.Camera.MouseToWorldPosition();

        if (_depthPin.Bound && !_cutawayAtCentre && World?.Player != null)
        {
            PlayerMobile p = World.Player;
            _depthPin.Pin(_scene, p.X, p.Y, p.Z, !ShowRoofs);
        }

        LoadAheadStep(); // blocks load ahead within a budget (WorldHost.Ahead.cs)
        LoadAtOnce();
        LookForRoofsAfterArrivals();
        if (SyncBlocks())
        {
            _changed = true;
        }

        StepAnimation();
        _scene.EditorFadeStepNow();
        _game.DrawEmbedded(host, new Rectangle(0, 0, size.X, size.Y));
        Drawn(size, mouse);
        DrawMilliseconds += System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds;
    }

    /// <summary>
    /// Puts a multi into the world the way a server does: the calls, in
    /// order, that <c>PacketHandlers.UpdateGameObject</c> makes for a world
    /// object of type 2 (0x1A / 0xF3). Offline nothing sends those packets;
    /// this is the entry the live tier feeds from the shard, and what shows a
    /// house or boat is drawn exactly as the game draws one.
    /// </summary>
    public Item PlaceServerMulti(uint serial, ushort graphic, ushort x, ushort y, sbyte z, ushort hue = 0)
    {
        World world = World;
        Item item = world?.GetOrCreateItem(serial);
        if (item == null)
        {
            return null;
        }

        item.IsMulti = true;
        item.WantUpdateMulti = true;
        item.Graphic = (ushort)(graphic & 0x3FFF);
        item.X = x;
        item.Y = y;
        item.Z = z;
        item.FixHue(hue);
        item.Amount = 1;
        item.CheckGraphicChange(item.AnimIndex);
        if (item.OnGround)
        {
            item.SetInWorldTile(item.X, item.Y, item.Z);
        }

        Invalidate();
        return item;
    }

    /// <summary>
    /// Puts a plain item on the ground the way a server does: what
    /// <c>PacketHandlers.UpdateGameObject</c> does for a world item that is not
    /// a multi. The World tab's object layer (ADR-0014) draws decoration and
    /// spawners through it, so they look as the client will show them.
    /// </summary>
    public Item PlaceServerItem(uint serial, ushort graphic, ushort x, ushort y, sbyte z, ushort hue = 0)
    {
        World world = World;
        Item item = world?.GetOrCreateItem(serial);
        if (item == null)
        {
            return null;
        }

        item.Graphic = graphic;
        item.X = x;
        item.Y = y;
        item.Z = z;
        item.FixHue(hue);
        item.Amount = 1;
        item.CheckGraphicChange(item.AnimIndex);
        if (item.OnGround)
        {
            item.SetInWorldTile(item.X, item.Y, item.Z);
        }

        Invalidate();
        return item;
    }

    /// <summary>
    /// Takes an item out of the world the way a server's delete-object packet
    /// (0x1D) does in <c>PacketHandlers.DeleteObject</c>: a multi's house
    /// first, then the item.
    /// </summary>
    public bool RemoveServerObject(uint serial)
    {
        World world = World;
        if (world?.Get(serial) is not Item item)
        {
            return false;
        }

        if (item.IsMulti)
        {
            world.HouseManager.Remove(serial);
        }

        Invalidate();
        return world.RemoveItem(serial, forceRemove: true);
    }

    /// <summary>
    /// Opens (or creates) a world project and lays it over the current
    /// facet. Replaces any project already open.
    /// </summary>
    public WorldProject OpenProject(string root)
    {
        // A world project is data, not part of the Godot project: one made
        // inside res:// would be imported by the editor and could be committed.
        string full = System.IO.Path.GetFullPath(root).TrimEnd('/', '\\') + System.IO.Path.DirectorySeparatorChar;
        string res = System.IO.Path.GetFullPath(ProjectSettings.GlobalizePath("res://")).TrimEnd('/', '\\') + System.IO.Path.DirectorySeparatorChar;
        if (full.StartsWith(res, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"refusing a world project inside the Godot project: {root}");
        }

        CloseProject();
        _project = WorldProject.OpenOrCreate(
            root,
            EditorData.Setting("UO_CLIENT_DATA", ""),
            EditorData.Setting("UO_CLIENT_VERSION", "7.0.107.76")
        );
        ApplyOverlay();
        return _project;
    }

    // A host with no game or scene, used only with synthetic blocks. No map
    // capture, project switch or loading the install on the warm-up thread.
    internal static WorldEditor ScratchEditor(WorldProject sample) => new(new WorldHost { _project = sample });

    /// <summary>Re-reads the project from disk and lays it over the current facet.</summary>
    public int ApplyOverlay()
    {
        if (_project == null || World?.Map == null)
        {
            return 0;
        }

        var maps = _game.UO.FileManager.Maps;
        int facet = World.MapIndex;
        List<int> changed = _project.Apply(maps, facet, out int applied);
        _ = WorldEditor.PrepareEdits();
        ReloadBlocks(facet, changed);
        OverlayChanged?.Invoke(facet, changed);
        return applied;
    }

    /// <summary>
    /// Lays over the facet in view only the blocks an edit changed. Another facet's blocks are laid over when the view goes there.
    /// </summary>
    public int ApplyOverlay(int facet, IEnumerable<(int Bx, int By)> blocks)
    {
        if (_project == null || World?.Map == null || facet != World.MapIndex)
        {
            return 0;
        }

        List<int> changed = _project.Apply(_game.UO.FileManager.Maps, facet, blocks, out int applied);
        ReloadBlocks(facet, changed);
        OverlayChanged?.Invoke(facet, changed);
        return applied;
    }

    // A failed edit could not be taken off the map again: the next one reads the project anew first.
    private bool _viewStale;

    internal void CheckEdit(int facet, IEnumerable<(int, int)> reads)
    {
        if (World?.Map == null || facet != World.MapIndex) return;
        var maps = _game.UO.FileManager.Maps;
        if (_viewStale || !_project.CanApplyEdit(maps, facet))
        {
            ApplyOverlay();
            _viewStale = false;
        }
        if (_project.StaleBlocks(maps, facet, reads) is not { } changed) return;
        _viewStale = true;
        ApplyOverlay(facet, changed);
        _viewStale = false;
        throw new AreaChangedException();
    }

    /// <summary>The map has just taken over what another window changed: the edit was made for the one before.</summary>
    internal sealed class AreaChangedException : IOException
    {
        public AreaChangedException() : base("This area changed in another window. Check the refreshed map and click again.") { }
    }

    // A block file was changed past the editor, so the map, and what the next edit would start from, are out of date: read the
    // whole project again.
    internal void ReadProjectAgain()
    {
        _viewStale = true;
        if (World?.Map == null) return;
        ApplyOverlay();
        _viewStale = false;
    }

    // The whole edit or nothing: the map takes it first, then the log. No events, drawing or game callbacks until both
    // have it, and the map goes back if either fails.
    internal void ApplyOverlay(WorldProject.BlockSnapshot[] before, WorldProject.BlockSnapshot[] after)
    {
        int facet = after[0].Facet;
        if (World?.Map == null || facet != World.MapIndex)
        {
            _project.ReplaceBlocks(before, after);
            return;
        }

        var maps = _game.UO.FileManager.Maps;
        var keys = new (int Bx, int By)[after.Length];
        for (int i = 0; i < keys.Length; i++) keys[i] = (after[i].Bx, after[i].By);
        List<int> Prepare(WorldProject.BlockSnapshot[] state)
        {
            List<int> changed = _project.Apply(maps, facet, keys, out _, state);
            ReloadBlocks(facet, changed);
            return changed;
        }

        bool started = false;
        List<int> ready = null;
        try
        {
            _project.ReplaceBlocks(before, after, () =>
            {
                started = true;
                ready = Prepare(after);
            });
        }
        catch
        {
            if (started)
            {
                try
                {
                    Prepare(before);
                    Invalidate(); // its objects are new ones: draw, and pick from, those
                }
                catch (Exception ex)
                {
                    _viewStale = true;
                    GD.PushError($"[GUO editor] the World view is out of step with the project, press Reload project: {ex.Message}");
                }
            }

            throw;
        }

        try
        {
            OverlayChanged?.Invoke(facet, ready);
        }
        catch (Exception ex)
        {
            // The edit is saved and on the map: it belongs in the history whatever a listener does.
            GD.PushError($"[GUO editor] after an edit: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>What the last closed project could not save, or null.</summary>
    public string CloseWarning { get; private set; }

    /// <summary>Takes the overlay off and puts the install's blocks back.</summary>
    public void CloseProject()
    {
        if (_project == null)
        {
            return;
        }

        if (_game?.UO.FileManager.Maps != null)
        {
            int activeFacet = World?.MapIndex ?? -1;
            foreach (var (facet, restored) in _project.RestoreAll(_game.UO.FileManager.Maps))
            {
                if (facet == activeFacet)
                {
                    ReloadBlocks(facet, restored);
                    OverlayChanged?.Invoke(facet, restored);
                }
            }
        }

        _project.Dispose();
        CloseWarning = _project.SaveFailure;
        if (CloseWarning != null) GD.PushWarning($"[GUO editor] {CloseWarning}");
        _project = null;
    }

    /// <summary>
    /// Reloads loaded chunks whose block entry changed, as UltimaLive does:
    /// set aside what is not terrain (the stand-in player, multis), clear,
    /// load from the new entry, put them back. Unloaded chunks read the new
    /// entry when they are first needed.
    /// </summary>
    private void ReloadBlocks(int facet, List<int> blocks)
    {
        Map map = World?.Map;
        if (map == null || blocks.Count == 0)
        {
            return;
        }

        int height = _game.UO.FileManager.Maps.MapBlocksSize[facet, 1];
        foreach (int number in blocks)
        {
            Chunk chunk = map.GetChunk2(number / height, number % height, load: false);
            if (chunk == null)
            {
                continue;
            }

            var keep = new List<GameObject>();
            for (int x = 0; x < 8; x++)
            {
                for (int y = 0; y < 8; y++)
                {
                    for (GameObject o = chunk.GetHeadObject(x, y); o != null;)
                    {
                        GameObject next = o.TNext;
                        if (o is not Land && o is not Static)
                        {
                            keep.Add(o);
                            o.RemoveFromTile();
                        }

                        o = next;
                    }
                }
            }

            chunk.ClearForReload();
            chunk.Load(facet);
            foreach (GameObject o in keep)
            {
                chunk.AddGameObject(o, o.X % 8, o.Y % 8);
            }

            ShowAtOnce(chunk);
        }

        // The reloaded objects are invisible until the fade steps: have the next frame step it.
        Scene?.EditorFadeStepNow();
        LookForRoofsAgain();
    }

    private AssetOverlay.Applied _assets;

    /// <summary>
    /// Lays the asset overlay (ADR-0020) over the world's own loaders, and
    /// makes the renderer decode the changed art and gumps again. Null
    /// takes it off. Returns how many art and gump entries changed.
    /// </summary>
    /// <remarks>
    /// The renderer's sprite caches (<c>Renderer.Arts.Art</c>,
    /// <c>Renderer.Gumps.Gump</c>) have no public way to forget a sprite, so
    /// the editor clears the entries through reflection rather than adding a
    /// hook to ported code. Replaced and restored hues are written into the
    /// hue shader's texture again (<c>UploadHues</c>).
    /// </remarks>
    public int ApplyAssets(AssetOverlay overlay)
    {
        if (_game == null)
        {
            return 0;
        }

        var art = new HashSet<int>();
        var gumps = new HashSet<int>();
        bool hues = false;
        if (_assets != null)
        {
            art.UnionWith(_assets.ArtIndices);
            gumps.UnionWith(_assets.GumpIds);
            hues = _assets.HueIds.Any();
            _assets.Dispose();
            _assets = null;
        }

        if (overlay != null)
        {
            _assets = overlay.Apply(_game.UO.FileManager, "world");
            art.UnionWith(_assets.ArtIndices);
            gumps.UnionWith(_assets.GumpIds);
            hues |= _assets.HueIds.Any();
        }

        Forget(_game.UO.Arts, art);
        Forget(_game.UO.Gumps, gumps);
        if (hues)
        {
            UploadHues();
        }

        // Chunk meshes hold land and statics already sorted by texture;
        // reload the chunks in view so they pick the new sprites up.
        if (art.Count > 0 && World?.Map != null && World.Player != null)
        {
            int facet = World.MapIndex;
            int height = _game.UO.FileManager.Maps.MapBlocksSize[facet, 1];
            int width = _game.UO.FileManager.Maps.MapBlocksSize[facet, 0];
            int px = World.Player.X >> 3, py = World.Player.Y >> 3;
            var blocks = new List<int>();
            for (int bx = Math.Max(0, px - 12); bx <= Math.Min(width - 1, px + 12); bx++)
            {
                for (int by = Math.Max(0, py - 12); by <= Math.Min(height - 1, py + 12); by++)
                {
                    blocks.Add(bx * height + by);
                }
            }

            ReloadBlocks(facet, blocks);

            // A block the view has left stays built, with the old picture's size and place in its mesh: every one is
            // built again when next drawn.
            foreach (Chunk chunk in World.Map.GetUsedChunks())
            {
                if (chunk is { IsDestroyed: false }) chunk.Mesh.IsDirty = true;
            }
        }

        // New art, gumps or tiledata: the switches again, and another draw.
        _switches++;
        _graphics++;
        Invalidate();
        return art.Count + gumps.Count;
    }

    /// <summary>The texture the hue shader reads, and how often it has been written again (for the checks).</summary>
    internal Texture2D HueTexture => _game?.WorldHueTexture;

    internal int HueUploads { get; private set; }

    // The client builds that texture once, while it loads (UltimaOnline.Load), before any overlay is on. It is written
    // again in place, so every material that holds it shows the new colours.
    private void UploadHues()
    {
        if (_game.WorldHueTexture is not ImageTexture texture)
        {
            GD.PrintErr("[GUO editor] the hue texture cannot be written; the World tab keeps the old hues");
            return;
        }

        int width = texture.GetWidth(), height = texture.GetHeight();
        var pixels = new uint[width * height];
        _game.UO.FileManager.Hues.CreateShaderColors(pixels);
        var bytes = new byte[pixels.Length * sizeof(uint)];
        Buffer.BlockCopy(pixels, 0, bytes, 0, bytes.Length);
        using Image image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, bytes);
        texture.Update(image);
        HueUploads++;
    }

    private static void Forget(object cache, HashSet<int> indices)
    {
        if (cache == null || indices.Count == 0)
        {
            return;
        }

        var field = cache.GetType().GetField("_spriteInfos",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (field?.GetValue(cache) is not GUO.Renderer.SpriteInfo[] sprites)
        {
            GD.PrintErr($"[GUO editor] {cache.GetType().Name} has no _spriteInfos; the World tab keeps the old art until it restarts");
            return;
        }

        foreach (int i in indices)
        {
            if (i >= 0 && i < sprites.Length)
            {
                sprites[i] = default;
            }
        }
    }

    /// <summary>What the game's picking found under the pointer on the last draw.</summary>
    public BaseGameObject Picked => _pointerOnView ? SelectedObject.Object : null;

    /// <summary>
    /// Holds GameScene's draw ceiling at the top of the world. GameScene
    /// recomputes it only when the player moved (UpdateMaxDrawZ); writing the
    /// player's position into its "old" fields with the ceiling at 127 makes
    /// that call return early. Bound once; a missing or retyped field turns
    /// the pin off rather than writing the wrong thing.
    /// </summary>
    private sealed class DepthPin
    {
        private const System.Reflection.BindingFlags Flags =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

        private System.Reflection.FieldInfo _oldX, _oldY, _oldZ, _maxZ, _maxGroundZ, _noDrawRoofs;

        public bool Bound { get; private set; }

        public bool Bind()
        {
            Type t = typeof(GameScene);
            _oldX = Field(t, "_oldPlayerX", typeof(int));
            _oldY = Field(t, "_oldPlayerY", typeof(int));
            _oldZ = Field(t, "_oldPlayerZ", typeof(int));
            _maxZ = Field(t, "_maxZ", typeof(int));
            _maxGroundZ = Field(t, "_maxGroundZ", typeof(sbyte));
            _noDrawRoofs = Field(t, "_noDrawRoofs", typeof(bool));
            Bound = _oldX != null && _oldY != null && _oldZ != null && _maxZ != null && _maxGroundZ != null && _noDrawRoofs != null;
            return Bound;
        }

        private static System.Reflection.FieldInfo Field(Type t, string name, Type expected)
        {
            System.Reflection.FieldInfo f = t.GetField(name, Flags);
            return f != null && f.FieldType == expected ? f : null;
        }

        public void Pin(GameScene scene, int x, int y, int z, bool noRoofs)
        {
            _oldX.SetValue(scene, x);
            _oldY.SetValue(scene, y);
            _oldZ.SetValue(scene, z);
            _maxZ.SetValue(scene, 127);
            _maxGroundZ.SetValue(scene, (sbyte)127);
            _noDrawRoofs.SetValue(scene, noRoofs);
        }

        public int MaxZ(GameScene scene) => (int)_maxZ.GetValue(scene);

        public bool NoDrawRoofs(GameScene scene) => (bool)_noDrawRoofs.GetValue(scene);
    }

    public void Dispose()
    {
        ForgetDrawing();
        CloseGenerated();
        _assets?.Dispose();
        _assets = null;
        try
        {
            CloseProject();
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[GUO editor] closing the world project: {ex.GetType().Name}: {ex.Message}");
        }

        if (_game != null)
        {
            try
            {
                _game.UnloadEmbedded();
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[GUO editor] world view teardown: {ex.GetType().Name}: {ex.Message}");
            }

            Client.DetachEmbedded(_game);
            _game.Free();
            _game = null;
        }

        if (Map.Arrived == Arrive) Map.Arrived = null;
        _scene = null;
        _canvas = null;
    }
}
#endif
