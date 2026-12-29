#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Godot;
using GUO.Game.GameObjects;
using GUO.Game.Managers;

/// <summary>
/// What the World view shows late, or not at all: land on the top edge, objects a closed shard link left behind, a mesh
/// built from replaced art, a replaced hue, a capture right after a switch and art a theme made move. Part of
/// <c>--world-speed</c>.
/// </summary>
public partial class EditorSmoke
{
    private void AddStaleViewSteps(int wait)
    {
        void Plain()
        {
            _world.SetFixedSize(new Vector2I(1216, 624));
            _world.ForcedMouse = null;
            _world.SetToggle("Animation", false);
            _world.Host.Scene.Camera.Zoom = 1f;
            _world.GoTo(0, SpeedX, SpeedY);
        }

        _steps.Add((1, (Action)Plain));
        AddTopEdgeSteps(wait);
        _steps.Add((1, (Action)Plain));
        _steps.Add((wait, (Action)CheckSwitchAtOnce));
        _steps.Add((wait, (Action)CheckClosedLinks));
        _steps.Add((1, (Action)Plain));
        _steps.Add((wait, (Action)CheckReplacedArt));
        _steps.Add((1, (Action)Plain));
        _steps.Add((wait, (Action)CheckReplacedHue));
        _steps.Add((1, (Action)Plain));
        _steps.Add((wait, (Action)CheckThemedMovement));
        _steps.Add((1, () =>
        {
            _world.Host.Scene.Camera.Zoom = 1f;
            _world.SetToggle("Animation", true);
            _world.SetFixedSize(null);
        }));
    }

    // The gather must reach the 44 pixels a tile stands past its ground point, at every zoom; upstream's rounding does not.
    private void AddTopEdgeSteps(int wait)
    {
        _steps.Add((1, (Action)(() =>
        {
            var scene = _world.Host.Scene;
            var min = scene.GetType().GetField("_minPixel", BindingFlags.Instance | BindingFlags.NonPublic);
            float was = scene.Camera.Zoom;
            var short_ = new List<string>();
            for (int tenths = 5; tenths <= 25; tenths++)
            {
                scene.Camera.Zoom = tenths / 10f;
                _world.DrawOnce();
                var origin = scene.Camera.ScreenToWorld(new GUO.Compat.Point(0, 0));
                dynamic reach = min.GetValue(scene); // the shim's or the engine's Vector2: both have X and Y
                if (origin.X - reach.X < 44 || origin.Y - reach.Y < 44) short_.Add($"{scene.Camera.Zoom}");
            }

            scene.Camera.Zoom = was;
            _speedReport["top_edge_short_at_zoom"] = string.Join(" ", short_);
            SpeedExpect(short_.Count == 0, "gather_reaches_past_the_edge_at_every_zoom");
        })));

        // Two places the map benchmark found: one land tile each, whose ground point is on the view's top row at zoom 0.4.
        foreach ((int x, int y, int cx, int cy) in new[] { (2000, 2800, 1995, 2773), (2900, 700, 2849, 715) })
        {
            _steps.Add((1, () =>
            {
                _world.Host.Scene.Camera.Zoom = 2.5f;
                _world.GoTo(0, x, y);
                var at = _world.Host.Look;
                _world.Host.PanBy((float)((x - y) * 22 - at.X), (float)((x + y) * 22 + 22 - at.Y));
                _world.Host.FinishLoading();
            }));
            _steps.Add((wait, () =>
            {
                _world.DrawOnce();
                _world.DrawOnce();
                string why = _world.Host.Scene.MapBenchCellsShown(new[] { (cx, cy) });
                _speedReport[$"top_edge_{x}_why"] = why ?? "";
                SpeedExpect(why == null, $"top_edge_land_is_drawn_{x}_{y}");
            }));
        }
    }

    private void CheckSwitchAtOnce()
    {
        var host = _world.Host;
        SpeedExpect(ViewQuiet(), "switch_view_rests_first");
        long draws = host.DrawCount;
        var before = ShownAround(SpeedX, SpeedY);
        _world.SetToggle("Statics", false);
        _world.SetToggle("Land", false);
        SpeedExpect(host.PickStale(_world.CanvasSize, null), "switch_makes_the_pick_stale_at_once");
        _world.FinishView(); // a capture in the same event
        var shown = ShownAround(SpeedX, SpeedY); // what the objects were drawn with
        _speedReport["switch_capture"] = $"draws {host.DrawCount - draws}, shown before {before}, in the capture {shown}";
        SpeedExpect(host.DrawCount > draws && before.Land > 0 && shown == (0, 0), "switch_is_in_the_next_capture");
        _world.SetToggle("Land", true);
        _world.SetToggle("Statics", true);
    }

    // Every way a link ends, against a bridge of our own on a free port.
    private void CheckClosedLinks()
    {
        const uint serial = 0x0001_0007, next = 0x0001_0008;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var world = _world.Host.World;
            int x = SpeedX + 1, y = SpeedY + 1;
            int z = world.Map.GetTileZ(x, y);

            TcpClient Connect()
            {
                if (!_shard.Connect("127.0.0.1", port, "smoke")) throw new IOException("the smoke's own bridge refused the dock");
                return listener.AcceptTcpClient();
            }

            void Reply(TcpClient server, uint mobile)
            {
                var msg = new JsonObject
                {
                    ["op"] = "mobiles",
                    ["mobiles"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "smoke", ["facet"] = 0, ["x"] = x, ["y"] = y, ["z"] = z, ["isPlayer"] = false, ["serial"] = mobile,
                        ["body"] = 400, ["hits"] = 1, ["maxHits"] = 1, ["notoriety"] = 1,
                    }),
                };
                byte[] bytes = Encoding.UTF8.GetBytes(msg.ToJsonString() + "\n");
                server.GetStream().Write(bytes, 0, bytes.Length);
            }

            // The reader runs on its own thread: give it time, then let the dock take what is queued.
            void Take()
            {
                OS.DelayMsec(300);
                _shard._Process(0);
            }

            bool Gone(uint mobile) => LiveObjects.Find(mobile) == null;

            TcpClient server = Connect();
            Reply(server, serial);
            Take();
            SpeedExpect(!Gone(serial), "link_reply_is_shown");
            server.Close();
            Take();
            SpeedExpect(Gone(serial) && _shard.LiveMobiles.Count == 0 && !_shard.Live, "link_end_of_stream_clears_the_live_objects");

            server = Connect();
            Reply(server, serial);
            OS.DelayMsec(300); // queued, not yet taken
            _shard.Disconnect();
            _shard._Process(0);
            SpeedExpect(Gone(serial) && _shard.LiveMobiles.Count == 0, "link_disconnect_drops_queued_replies");
            server.Close();

            TcpClient old = Connect();
            Reply(old, serial);
            OS.DelayMsec(300);
            server = Connect(); // at once, with no disconnect
            old.Close();
            Take();
            SpeedExpect(Gone(serial) && _shard.Live, "link_reconnect_ignores_the_old_connection");
            Reply(server, next);
            Take();
            SpeedExpect(!Gone(next), "link_reconnect_shows_the_new_connection");
            _shard.Disconnect();
            server.Close();
        }
        finally
        {
            _shard.Disconnect();
            listener.Stop();
        }
    }

    // A block the view has left stays built. New art must not be drawn with the old art's size, nor the other way round.
    private void CheckReplacedArt()
    {
        var host = _world.Host;

        void Visit(int x, int y)
        {
            _world.GoTo(0, x, y);
            host.FinishLoading();
            for (int i = 0; i < 3; i++)
            {
                host.Tick();
                _world.DrawOnce();
            }
        }

        Visit(SpeedX, SpeedY);
        var o = SpeedStatic(s => s.InChunkMesh && s.MeshSpriteIndex >= 0 && s.AllowedToDraw
            && host.World.Map.GetChunk(s.X, s.Y, false).Mesh.Statics.Visible[s.MeshSpriteIndex]);
        SpeedExpect(o != null, "art_static_found");
        if (o == null) return;
        var chunk = host.World.Map.GetChunk(o.X, o.Y, false);
        Vector2 Size()
        {
            var v = chunk.Mesh.Statics.Vertices[o.MeshSpriteIndex];
            return new Vector2(v.Position3.X - v.Position0.X, v.Position3.Y - v.Position0.Y);
        }

        Vector2 before = Size();
        var overlay = new AssetOverlay(Path.Combine(_out, "speed_art"));
        using var image = Image.CreateEmpty(17, 23, false, Image.Format.Rgba8);
        image.Fill(Colors.Red);
        string problem = overlay.Import(AssetKind.Static, o.Graphic, image);
        Visit(SpeedFarX, SpeedFarY);
        host.ApplyAssets(overlay);
        Visit(SpeedX, SpeedY);
        Vector2 replaced = Size();
        Visit(SpeedFarX, SpeedFarY);
        host.ApplyAssets(null);
        Visit(SpeedX, SpeedY);
        Vector2 back = Size();
        _speedReport["art_sizes"] = $"{problem} before {before}, replaced {replaced}, back {back}";
        SpeedExpect(!chunk.IsDestroyed && replaced == new Vector2(17, 23), "retained_block_is_built_with_the_new_art");
        SpeedExpect(!chunk.IsDestroyed && back == before, "retained_block_is_built_again_after_undo");
    }

    // A replaced hue reaches the texture the hue shader reads, and the client's own comes back with the overlay off.
    private void CheckReplacedHue()
    {
        const int hue = 33, shade = 16;
        var host = _world.Host;
        uint Shown()
        {
            using Image image = host.HueTexture.GetImage();
            int at = (hue - 1) * 32 + shade;
            return image.GetPixel(at % image.GetWidth(), at / image.GetWidth()).ToAbgr32();
        }

        uint before = Shown();
        ushort colour = before == (GUO.Utility.HuesHelper.Color16To32(0x7C00) | 0xFF000000u) ? (ushort)0x03E0 : (ushort)0x7C00;
        uint expected = GUO.Utility.HuesHelper.Color16To32(colour) | 0xFF000000u;
        var colours = new ushort[32];
        Array.Fill(colours, colour);
        var overlay = new AssetOverlay(Path.Combine(_out, "speed_hue"));
        overlay.WriteHue(hue, "speed check", colours, colour, colour);
        int uploads = host.HueUploads;
        host.ApplyAssets(overlay);
        uint replaced = Shown();
        host.ApplyAssets(null);
        uint back = Shown();
        _speedReport["hue_pixel"] = $"before {before:X8}, replaced {replaced:X8}, back {back:X8}";
        SpeedExpect(host.HueUploads == uploads + 2, "replaced_hue_is_written_and_taken_off_again");
        // The headless renderer keeps a texture's first pixels whatever is written to it: they are read with a window.
        if (!Headless)
        {
            SpeedExpect(replaced == expected, "replaced_hue_reaches_the_shader_texture");
            SpeedExpect(back == before, "replaced_hue_goes_with_the_overlay");
        }
    }

    // A theme swaps a still static for a moving one without touching the block: it must be noticed, also when animation was off.
    private void CheckThemedMovement()
    {
        var host = _world.Host;
        host.FinishLoading();
        _world.DrawOnce();
        var o = (Static)SpeedStatic(s => s.InChunkMesh && s.AllowedToDraw && !((Static)s).ItemData.IsAnimated);
        var animated = (HashSet<ushort>)typeof(WorldHost).GetField("_animatedArt", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(host);
        var data = GUO.Client.Game.UO.FileManager.TileData.StaticData;
        ushort moving = 0;
        for (int i = 1; i < data.Length && moving == 0; i++)
        {
            if (data[i].IsAnimated && !animated.Contains((ushort)i) && GUO.Client.Game.UO.Arts.GetArt((ushort)i).UV.Width > 0) moving = (ushort)i;
        }

        SpeedExpect(o != null && moving != 0, "theme_fixture_found");
        if (o == null || moving == 0) return;
        const string name = "guo smoke moving";
        var theme = new GUO.Game.Managers.Theme { Name = name };
        theme.Entries.Add(new ThemeEntry { Match = new List<ushort> { o.OriginalGraphic }, Variant = moving });
        try
        {
            // A look with animation on first, so that the block has been looked at while it stood still.
            _world.SetToggle("Animation", true);
            host.Tick();
            _world.DrawOnce();
            _world.SetToggle("Animation", false);
            host.Tick();
            _world.DrawOnce();
            ThemeManager.Activate(theme, new List<ThemeZone> { new() { Facet = 0, X1 = o.X, Y1 = o.Y, X2 = o.X, Y2 = o.Y } });
            ThemeManager.Reapply(host.World);
            host.Tick();
            _world.DrawOnce();
            _world.SetToggle("Animation", true);
            host.Tick();
            _speedReport["theme_art"] = $"static at {o.X},{o.Y} is {o.Graphic}, wanted {moving}";
            SpeedExpect(o.Graphic == moving && animated.Contains(moving), "themed_moving_art_is_tracked");
        }
        finally
        {
            ThemeManager.Deactivate(name);
            ThemeManager.Reapply(host.World);
            host.Tick();
        }
    }
}
#endif
