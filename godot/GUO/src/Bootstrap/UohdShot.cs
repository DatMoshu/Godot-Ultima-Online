// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.Scenes;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps;
using GUO.Game.UI.Controls;
using GUO.Game.GameObjects;
using GUO.Input;
using GUO.IO;
using GUO.Network;
using Uohd.Ships;
using Uohd.Physics;

namespace GUO.Host;

// A single offline case from the workspace's ClassicUO world screenshot list.
// Use --shot-after for capture or leave it running to exercise camera controls.
internal static class UohdShot
{
    internal const string WebPrefix = "--uohd-probe=";
    internal static string WebCase { get; set; }
    internal static JsonNode RoomCheck { get; set; }
    internal static bool FailView { get; set; }
    internal static string RoofCheck { get; private set; }
    internal static bool Exercise { get; private set; }
    internal static bool HidePad { get; private set; }
    internal static int Frame { get; private set; }
    internal static float? CameraYaw, CameraPitch, CameraZoom;
    internal static double? CelestialMinutes;
    internal static bool CheckClock, CheckSeams, CheckSteps;
    internal static float? RestProgress;
    private static string _expectedRest;
    private static uint _restSerial;
    internal static ShipSnapshot CrewReplay { get; private set; }

    internal static bool TryStart(World world)
    {
        string file = Environment.GetEnvironmentVariable("GUO_UOHD_SHOT");
        string name = Environment.GetEnvironmentVariable("GUO_UOHD_CASE");
        JsonNode script;
        if (OperatingSystem.IsBrowser() && Renderer.Uohd.WorldView.Offered)
        {
            // Web exports have no shell environment. Only allow bundled
            // offline scenes, never a file path from the page URL.
            if (string.IsNullOrEmpty(WebCase)) return false;
            name = WebCase;
            using var stream = typeof(UohdShot).Assembly.GetManifestResourceStream("uohd/world-probe.json");
            script = JsonNode.Parse(stream);
        }
        else
        {
            if (string.IsNullOrEmpty(file)) return false;
            script = JsonNode.Parse(File.ReadAllText(file));
        }
        if (script["offline"]?.GetValue<bool>() != true) throw new InvalidDataException("Expected offline shots.");
        var shot = script["shots"].AsArray().FirstOrDefault(s => string.IsNullOrEmpty(name) || (string)s["name"] == name);
        if (shot == null)
        {
            if (!OperatingSystem.IsBrowser()) throw new InvalidDataException($"Unknown UOHD shot '{name}'.");
            Godot.GD.PushWarning($"[UOHD] Unknown offline scene '{name}'. Continuing to login.");
            return false;
        }
        if (Missing(shot, (int?)shot["map"] ?? (int?)script["map"] ?? 0) is { } missing)
        {
            Godot.GD.Print($"[UOHD] Case '{(string)shot["name"]}' not run: it checks {missing}. {Renderer.Uohd.UohdAssets.Tool} says how to get it.");
            Client.Game.SetProcess(false); // there is no scene to draw on the way out
            Client.Game.GetTree().Quit(MissingInput);
            return true;
        }
        // The first-frame checks and captures want the pack in place, not its stand-ins.
        Renderer.Uohd.WorldModels.Synchronous = Environment.GetEnvironmentVariable("GUO_UOHD_PERF") == null && shot["pace"] == null;
        Settings.GlobalSettings.ProfilesPath = Directory.CreateTempSubdirectory("guo-shot-").FullName;
        LoginScene.Account = "offline";
        world.ServerName = "offline";
        ProfileManager.Load(world.ServerName, LoginScene.Account, "shots");
        var profile = ProfileManager.CurrentProfile;
        // Match ShotRunner's physical pixel grid even on Retina displays.
        if (script["window"] != null) Client.Game.ScreenScale /= Client.Game.DpiScale;
        profile.GameWindowFullSize = true;
        Renderer.Water.WaterRender.FrozenSeconds = 0;
        HidePad = !Flag("controls", false);
        profile.TopbarGumpIsDisabled = HidePad;
        profile.TopbarGumpIsMinimized = false;
        bool Flag(string key, bool fallback = true) => (bool?)(shot[key] ?? script[key]) ?? fallback;
        RoomCheck = shot["check_room"];
        RoofCheck = (string)shot["check_roof"];
        profile.DrawRoofs = Flag("draw_roofs");
        profile.RoomAwareRoofPeeling = Flag("room_peeling", false);
        var camera = shot["debug_camera"] as JsonObject;
        CameraYaw = (float?)(camera?["yaw"] ?? shot["yaw"]);
        CameraPitch = (float?)(camera?["pitch"] ?? shot["pitch"]);
        CameraZoom = camera == null ? null : (float?)camera["zoom"] ?? 1;
        profile.UohdView = Flag("original", false) ? 0 : ((bool?)camera?["perspective"] ?? Flag("perspective", false)) ? 3 : Flag("dimetric", false) ? 2 : 1;
        profile.UohdLighting = Flag("light3d");
        profile.UohdSmoothArt = Flag("smooth_art", false);
        CelestialMinutes = (double?)shot["celestial_hour"] * 60;
        CheckClock = Flag("check_clock", false);
        CheckSeams = Flag("check_seams", false);
        CheckSteps = Flag("check_steps", false);
        profile.UseCelestialCycle = CheckClock || CelestialMinutes.HasValue;
        profile.UohdFollowHeading = Flag("follow_heading", false);
        profile.UohdWorldModels = Flag("world_models");
        profile.UohdProps = Flag("props_models");
        profile.UohdMobileModels = Flag("mobile_models", Flag("use_3d_models"));
        profile.DefaultScale = (float?)(shot["zoom"] ?? script["zoom"]) ?? 1;
        if (shot["orbit"] is JsonArray angles && angles.Count > 0 &&
            Environment.GetEnvironmentVariable("GUO_UOHD_ORBIT_OUT") is { Length: > 0 } output)
        {
            Orbit = angles.Select(a => a.GetValue<float>()).ToArray();
            OrbitLimitPercent = (float?)shot["orbit_max_changed_pct"] ?? 100;
            if (shot["orbit_region"] is JsonArray region)
                OrbitRegion = new Godot.Rect2I((int)region[0], (int)region[1], (int)region[2], (int)region[3]);
            OrbitDirectory = Directory.CreateDirectory(output).FullName;
        }
        RestProgress = (float?)shot["rest_progress"];
        _expectedRest = (string)shot["check_rest"];
        _restSerial = Flag("bed_remote", false) ? 2u : 1u;
        int? bedIndex = (int?)shot["bed_double_click_item"];
        bool ordinary = Flag("check_ordinary", false);
        CheckingInput = bedIndex.HasValue || Flag("check_controls", false) || Flag("check_heading", false) || Flag("check_arrows", false);
        // Sub-tile steps and jumping with Space are both opt-in.
        profile.UohdSubTileMovement = profile.UohdJumpKey = CheckingInput;
        if (CheckingInput || CheckClock || shot["ship_heading"] != null)
        {
            // Beds, ships, the clock and fine steps belong to a UOHD connection: make its offer first.
            NetClient.Socket.EnableCompression();
            PacketHandlers.Handler.ParsePackets(NetClient.Socket, world,
                new byte[] { 0xBF, 0, 6, 0, 0x85, 1, 0xBF, 0, 6, 0, 0x86, 3 });
        }
        world.CreatePlayer(1);
        world.Player.Graphic = (ushort?)(shot["player_body"] ?? shot["body"] ?? script["body"]) ?? 400;
        world.Player.CheckGraphicChange();
        world.MapIndex = (int?)shot["map"] ?? (int?)script["map"] ?? 0;
        if ((shot["season"] ?? script["season"]) is { } season)
            world.ChangeSeason((Season)(int)season, -1);
        ushort x = (ushort)shot["x"], y = (ushort)shot["y"];
        world.Player.SetInWorldTile(x, y, (sbyte?)shot["z"] ?? world.Map.GetTileZ(x, y));
        world.Player.Direction = (Direction)((int?)shot["direction"] ?? (int)Direction.Down);
        world.Player.SetSubTilePosition((sbyte?)shot["player_sub_x"] ?? 0, (sbyte?)shot["player_sub_y"] ?? 0);
        if (shot["player_facing"] != null)
            world.Player.ApplyRemotePose(new Uohd.Movement.RemotePose(x, y, world.Player.Z, world.Player.SubTileX,
                world.Player.SubTileY, (byte)((int)shot["player_facing"] & 15)), false, false, true);
        world.RangeSize.X = x;
        world.RangeSize.Y = y;
        world.Light.Overall = world.Light.RealOverall = (byte?)shot["light"] ?? (script["window"] != null ? 26 : 0);
        uint npcSerial = 2;
        if ((shot["mobiles"] ?? script["mobiles"]) is JsonArray mobiles)
            foreach (var npc in mobiles)
            {
                ushort mx = (ushort)npc["x"], my = (ushort)npc["y"];
                if (Math.Abs(mx - x) > 30 || Math.Abs(my - y) > 30) continue;
                var mobile = world.GetOrCreateMobile(npcSerial++);
                mobile.Graphic = (ushort)npc["body"];
                mobile.CheckGraphicChange();
                mobile.FixHue((ushort?)npc["hue"] ?? 0);
                mobile.SetInWorldTile(mx, my, (sbyte?)npc["z"] ?? world.Map.GetTileZ(mx, my));
                mobile.Direction = (Direction)((int?)npc["direction"] ?? (shot["mobiles"] != null ? 4 : (int)Direction.Down));
                mobile.SetSubTilePosition((sbyte?)npc["sub_x"] ?? 0, (sbyte?)npc["sub_y"] ?? 0);
                // ShotRunner holds the stand animation. An NPC's first update
                // otherwise starts a randomly chosen fidget in the capture.
                mobile.SetAnimation(0xFF, forward: true);
            }
        uint serial = 0x40000001;
        Item boat = null;
        var ship = new ShipSnapshot();
        if (shot["multis"] is JsonArray multis)
            foreach (var multi in multis)
            {
                boat = world.GetOrCreateItem(serial++);
                boat.IsMulti = true;
                boat.Graphic = (ushort)multi["graphic"];
                boat.Amount = 1;
                boat.SetInWorldTile((ushort)multi["x"], (ushort)multi["y"], (sbyte)multi["z"]);
                boat.WantUpdateMulti = true;
                boat.CheckGraphicChange();
            }
        Item clickedBed = null;
        int groundIndex = 0;
        foreach (var group in new[] { shot["equipment"] ?? script["equipment"], script["items"], script["extra_items"], shot["extra_items"] })
        {
            if (group == null) continue;
            foreach (var p in group.AsArray())
            {
                if (p["map"] != null && (int)p["map"] != world.MapIndex) continue;
                if (p["x"] != null && (Math.Abs((int)p["x"] - x) > 32 || Math.Abs((int)p["y"] - y) > 32)) continue;
                var item = world.GetOrCreateItem(serial++);
                item.Graphic = (int?)p["layer"] == (int)Layer.TwoHanded && shot["carry"] != null
                    ? (ushort)shot["carry"] : (ushort)p["graphic"];
                item.LightID = (byte?)p["light_id"] ?? 0;
                item.FixHue((ushort?)p["hue"] ?? 0);
                item.Amount = 1;
                if (p["layer"] != null)
                {
                    item.Container = world.Player.Serial;
                    item.Layer = (Layer)(int)p["layer"];
                    item.CheckGraphicChange();
                    world.Player.PushToBack(item);
                }
                else
                {
                    item.CheckGraphicChange();
                    item.SetInWorldTile((ushort)p["x"], (ushort)p["y"], (sbyte?)p["z"] ?? 0);
                    if (groundIndex++ == bedIndex) clickedBed = item;
                    if (boat != null && group == shot["extra_items"])
                    {
                        ship.Members.Add(item.Serial);
                        if (ShipClientMath.IsHelmGraphic(item.Graphic)) ship.Tiller = item.Serial;
                    }
                }
            }
        }
        Client.Game.SetScene(new GameScene(world));
        if (bedIndex.HasValue && profile.UohdMobileModels)
            CheckBed(world, clickedBed, Flag("bed_exit", false));
        if (HidePad && UIManager.SystemChat != null) UIManager.SystemChat.IsVisible = false;
        if (boat != null && shot["ship_heading"] != null)
        {
            ship.Boat = boat.Serial;
            ship.X = boat.X;
            ship.Y = boat.Y;
            ship.Facing = (byte)(boat.Graphic & 3);
            ship.Heading = (ushort)shot["ship_heading"];
            ship.OffsetX = 12000;
            ship.OffsetY = -7000;
            ship.Flags = ShipFlags.Active;
            if (Flag("at_helm", false)) ship.Pilot = world.Player.Serial;
            ship.Members.Add(world.Player.Serial);
            for (uint id = 2; id < npcSerial; id++) ship.Members.Add(id);
            PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, new ShipSnapshot { Flags = ShipFlags.Enabled }.Encode());
            if (Flag("check_crew", false)) CrewReplay = ship; // start with the helm item alone
            else
            {
                PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, ship.Encode());
                ReplayShip(world, boat, ship, Flag("sail", false));
                if (shot["ship_steering"] != null)
                    world.Ships.Find(boat).PreviewSteering = Math.Clamp((int)shot["ship_steering"],
                        -ShipClientTrack.FullLock, ShipClientTrack.FullLock);
            }
        }
        if ((bool?)shot["controls"] == true)
        {
            GameActions.OpenEmotes(world);
            var tiller = world.GetOrCreateItem(serial++);
            tiller.Graphic = 0x3E4E;
            tiller.CheckGraphicChange();
            tiller.SetInWorldTile(x, (ushort)(y + 10), world.Player.Z);
            ShipHelmGump helm;
            bool check = Flag("check_controls", false);
            if (check)
            {
                // Round-trip the shared wire format through the actual fleet and helm handlers.
                void Receive(ShipSnapshot state) => PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, state.Encode());
                Receive(new ShipSnapshot { Flags = ShipFlags.Enabled });
                Receive(new ShipSnapshot
                {
                    Flags = ShipFlags.Active | ShipFlags.Anchored | ShipFlags.Open,
                    Boat = serial++, Tiller = tiller.Serial, X = x, Y = y, Members = { world.Player.Serial }
                });
                Receive(new ShipSnapshot { Flags = ShipFlags.Name, Tiller = tiller.Serial, ShipName = "Windward" });
                helm = UIManager.GetGump<ShipHelmGump>() ?? throw new InvalidDataException("No helm after ship snapshot.");
            }
            else
            {
                helm = new ShipHelmGump(world, tiller.Serial, name: "Windward");
                helm.Confirm(new ShipSnapshot { Flags = ShipFlags.Anchored }, false);
                UIManager.Add(helm);
            }
            helm.Y = Math.Min(200, Math.Max(0, Client.Game.ClientBounds.Height - helm.Height));
            helm.X = 24;
            if (check)
            {
                int frames = 0;
                void CheckOnce()
                {
                    if (++frames != 10) return;
                    Client.Game.GetTree().ProcessFrame -= CheckOnce;
                    var mouse = Mouse.Position;
                    try { CheckControls(world, helm); }
                    catch (Exception ex)
                    {
                        Godot.GD.PushError("[UOHD] Control check failed " + ex);
                        Client.Game.GetTree().Quit(1);
                    }
                    finally { Mouse.Position = mouse; }
                }
                Client.Game.GetTree().ProcessFrame += CheckOnce;
            }
        }
        if (ordinary)
        {
            CheckingInput = true; // records outgoing requests; this case never sends the offer
            UohdOrdinaryCheck.Run(world);
        }
        if (shot["weather"] is { } weather) world.Weather.Generate((WeatherType)(int)weather, 70, 0);
        if (shot["compare_walk"] is JsonNode radius) CompareWalk(world, name, (int)radius);
        if (shot["check_switch"] is JsonNode rounds) UohdSwitchCheck.Run((int)rounds);
        if (shot["pace"] is JsonArray corners) UohdWalkCost.Run(world, name, corners);
        if (Flag("check_light", false)) UohdLightCheck.Run(world);
        if (Flag("check_select", false)) UohdSelectCheck.Run(world);
        if (Flag("check_play", false)) UohdPlayCheck.Run(world);
        if (Flag("check_shapes", false)) UohdShapeCheck.Run();
        if (Flag("check_pack", false)) UohdPackCheck.Run();
        if (Flag("check_heading", false)) CheckHeadingLock(world);
        if (Flag("check_arrows", false)) CheckArrowTurns(world);
        if (shot["check_item_range"] is JsonNode offset) CheckItemRange(world, (int)offset);
        if (shot["options"] is JsonNode page) GameActions.OpenSettings(world, (int)page);
        if ((bool?)shot["exercise"] == true)
        {
            if (!Renderer.Uohd.WorldView.Offered) throw new InvalidOperationException("Enable the UOHD world for the exercise.");
            Exercise = true;
            Client.Game.GetTree().ProcessFrame += Advance;
        }
        if (int.TryParse(Environment.GetEnvironmentVariable("GUO_UOHD_PERF"), out int samples) && samples > 0)
            Measure(name, Math.Clamp(samples, 30, 10000));
        return true;
    }

    /// <summary>Exit code of a case whose files are not installed: neither a pass nor a failure.</summary>
    internal const int MissingInput = 77;

    // GUO ships none of the files these checks look at (ADR-0062), so say which one a case is waiting for.
    private static string Missing(JsonNode shot, int map)
    {
        string need = shot["check_room"] != null ? Renderer.Uohd.UohdAssets.RoomsName
            : shot["check_rest"] != null || shot["check_crew"] != null || shot["exercise"] != null ? Renderer.Uohd.UohdAssets.CharactersName
            : shot["check_seams"] != null || shot["check_roof"] is { } roof && (string)roof != "authored" ? Renderer.Uohd.UohdAssets.WorldModelsName
            : null;
        if (need == null) return null;
        var input = Renderer.Uohd.UohdAssets.Status(map).First(i => i.Name == need);
        if (!input.Present) return $"{need}, which is not installed (looked for {input.Path})";
        // The pack GUO can build has walls only. Roof checks need one with roofs.
        return need == Renderer.Uohd.UohdAssets.WorldModelsName && !Renderer.Uohd.WorldModels.HasRoofs(input.Path)
            ? "roof models, which the installed world pack does not have" : null;
    }

    // Exercise the same input and incoming packet paths as a UOHD shard.
    private static void CheckBed(World world, Item bed, bool exit)
    {
        var scene = Client.Game.GetScene<GameScene>();
        var player = world.Player;
        if (bed == null || !player.FindReachableBedPiece(bed, out var piece))
            throw new InvalidDataException("Expected a reachable bed component.");
        var start = (player.X, player.Y, player.Z, player.SubTileX, player.SubTileY);
        uint serial = piece is Item item ? item.Serial : 0;
        byte[] Message(bool request, uint mobile) => Uohd.BedPose.BedWire.LieMessage(request, mobile,
            serial, piece.Graphic, piece.X, piece.Y, piece.Z, piece.GroundSubX, piece.GroundSubY);
        void Receive(byte[] packet) => PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, packet);
        void Check(bool pass, string what)
        {
            if (!pass) throw new InvalidDataException("Bed check failed: " + what);
        }

        Check(scene.TryDoubleClickBed(bed) && LastRequest?.SequenceEqual(Message(true, 0)) == true, "lie request");
        Check(player.BedPose != BedPoseKind.Lying, "wait for server");
        Receive(Message(false, player.Serial));
        Check(player.BedPose == BedPoseKind.Lying && player.LyingBed == piece, "authoritative set");
        Check(scene.TryDoubleClickBed(player) && LastRequest?.SequenceEqual(Uohd.BedPose.BedWire.ClearMessage(true)) == true,
            "double-click sleeper to get up");
        Check(player.BedPose != BedPoseKind.Lying, "local clear");
        Receive(Message(false, player.Serial));
        Receive(Uohd.BedPose.BedWire.ClearMessage(false, player.Serial));
        Check(player.BedPose != BedPoseKind.Lying, "server clear");
        var invalid = Message(false, player.Serial);
        invalid[5]++;
        Receive(invalid);
        Check(player.BedPose != BedPoseKind.Lying, "ignore unknown version");
        if (_restSerial != player.Serial)
        {
            var other = world.Mobiles[_restSerial];
            Receive(Message(false, other.Serial));
            Check(other.BedPose == BedPoseKind.Lying && player.BedPose != BedPoseKind.Lying, "remote sleeper");
            Receive(Uohd.BedPose.BedWire.ClearMessage(false, other.Serial));
            Check(other.BedPose != BedPoseKind.Lying, "remote clear");
        }
        if (!exit) Receive(Message(false, _restSerial));
        Check(start == (player.X, player.Y, player.Z, player.SubTileX, player.SubTileY), "position unchanged");
        CheckingInput = _expectedRest == "cycle";
        Godot.GD.Print("[UOHD] Bed requests and notifications passed.");
    }

    internal static void CheckRest(Mobile mobile, byte sit, float lie, bool track)
    {
        if (_expectedRest == null || mobile.Serial != _restSerial) return;
        string pose = lie == 16 && track ? "lying" : lie > 0 ? "transition" :
            sit == 16 ? mobile.SittingBed == null ? "chair" : "edge" : sit == 0 ? "standing" : "transition";
        if (_expectedRest == "cycle")
        {
            if (pose != "lying") return;
            if (!Client.Game.GetScene<GameScene>().TryDoubleClickBed(mobile))
                throw new InvalidDataException("Could not get up from the rendered bed.");
            CheckingInput = false;
            _expectedRest = "getting-up";
            Godot.GD.Print("[UOHD] Reversing the completed lying pose.");
            return;
        }
        if (_expectedRest == "getting-up")
        {
            if (pose != "standing") return;
            _expectedRest = "standing";
        }
        if (_expectedRest != pose)
            throw new InvalidDataException($"Expected {_expectedRest}, saw {pose} (sit {sit}, lie {lie}).");
        Godot.GD.Print($"[UOHD] Rest check passed: {pose}, facing {mobile.BedPoseFacing}, offset {mobile.BedPoseOffset}.");
        _expectedRest = null;
    }

    internal static bool CheckingInput { get; private set; }
    internal static float[] Orbit { get; private set; }
    internal static float OrbitLimitPercent { get; private set; }
    internal static Godot.Rect2I? OrbitRegion { get; private set; }
    internal static string OrbitDirectory { get; private set; }
    internal static byte[] LastRequest;

    // Repeat the idle heartbeat or replay a moving hull across integer 0xF6 origins.
    private static void ReplayShip(World world, Item boat, ShipSnapshot ship, bool sail)
    {
        uint last = Time.Ticks;
        int tick = 0, start = boat.X;
        Client.Game.GetTree().ProcessFrame += () =>
        {
            if (Time.Ticks - last < ShipFrame.TickMs * (sail ? 1 : 8)) return;
            last = Time.Ticks;
            if (sail)
            {
                // A two-tile out-and-back course keeps the same map chunks in view.
                int step = 5 - Math.Abs((++tick + 6) % 20 - 10);
                int delta = start + (int)Math.Round(step / 5.0) - boat.X;
                if (delta != 0)
                {
                    int oldPlayerX = world.Player.X, oldX = boat.X;
                    int size = 18 + ship.Members.Count * 10;
                    var packet = new StackDataWriter(size);
                    packet.WriteUInt8(0xF6);
                    packet.WriteUInt16BE((ushort)size);
                    packet.WriteUInt32BE(boat.Serial);
                    packet.WriteUInt8(1);
                    packet.WriteUInt8((byte)(delta > 0 ? Direction.East : Direction.West));
                    packet.WriteUInt8((byte)(ship.Facing * 2));
                    packet.WriteUInt16BE((ushort)(boat.X + delta));
                    packet.WriteUInt16BE(boat.Y);
                    packet.WriteInt16BE(boat.Z);
                    packet.WriteUInt16BE((ushort)ship.Members.Count);
                    foreach (uint id in ship.Members)
                    {
                        var member = world.Get(id);
                        packet.WriteUInt32BE(id);
                        packet.WriteUInt16BE((ushort)(member.X + delta));
                        packet.WriteUInt16BE(member.Y);
                        packet.WriteInt16BE(member.Z);
                    }
                    PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, packet.RawBuffer[..size]);
                    packet.Dispose();
                    if (boat.X != oldX + delta || world.Player.X != oldPlayerX + delta || !world.Ships.Piloting)
                    {
                        Godot.GD.PushError("[UOHD] Sail replay lost its deck or pilot.");
                        Client.Game.GetTree().Quit(1);
                    }
                }
                ship.X = boat.X;
                ship.OffsetX = (short)Math.Round((start - boat.X + step / 5.0) * ShipFrame.Tile / 2);
                ship.Heading = (ushort)(320 + step * 15);
                ship.Flags |= ShipFlags.Moving;
            }
            PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, ship.Encode());
        };
    }

    internal static bool Measuring;
    internal static long DrawTicks;
    internal static int Draws;

    // Time actual Godot process frames including presentation. Do not use --fixed-fps here.
    // Move the acknowledged range centre out and back without respawning
    // any items. The server sends no second packet inside its item radius.
    private static void CheckItemRange(World world, int south)
    {
        NetClient.Socket.PacketsTable.UsesUohdProtocol = true;
        world.ClientViewRange = 18;
        world.RangeSize.Y += south;
        var items = world.Items.Values.Where(i => i.OnGround)
            .Select(i => (Item: i, i.Serial, i.Graphic, Distance: i.Distance, Keep: i.Distance <= (i.ItemData.IsLight ? 38 : 32))).ToArray();
        int frames = 0;
        var tree = Client.Game.GetTree();
        tree.ProcessFrame += Check;
        void Check()
        {
            if (++frames < 12) return;
            tree.ProcessFrame -= Check;
            world.RangeSize.Y -= south;
            int failed = 0;
            foreach (var (item, serial, graphic, distance, keep) in items)
            {
                if (world.Items.ContainsKey(serial) == keep && item.IsDestroyed != keep) continue;
                Godot.GD.PushError($"[UOHD] Range check failed for {graphic:X4} at {distance} tiles, expected keep={keep}.");
                failed++;
            }
            if (failed > 0 || items.Length == 0) tree.Quit(1);
            else Godot.GD.Print($"[UOHD] Item range check passed for {items.Length} objects.");
        }
    }

    // ClassicUO's walk against the shared solver's ClientStock profile, over the loaded map.
    private static void CompareWalk(World world, string name, int radius)
    {
        int frames = 0;
        var tree = Client.Game.GetTree();
        tree.ProcessFrame += Once;
        void Once()
        {
            if (++frames != 20) return;
            tree.ProcessFrame -= Once;
            var r = world.Player.Pathfinder.CompareStockWalk(radius);
            Godot.GD.Print(FormattableString.Invariant($"[UOHD walk] {name}: {r.Steps} steps asked, {r.Passed} walkable, {r.Different} answered differently; ClassicUO {r.ClassicNs:F0} ns and {r.ClassicBytes} B, solver {r.SolverNs:F0} ns and {r.SolverBytes} B per step"));
            foreach (string example in r.Examples) Godot.GD.Print("[UOHD walk]   " + example);
            tree.Quit();
        }
    }

    private static void Measure(string name, int count)
    {
        var tree = Client.Game.GetTree();
        var state = new PerfProbe.MeasurementState();
        var times = new double[count];
        long start = 0, previous = 0, allocated = 0;
        int frame = -60;
        tree.ProcessFrame += Sample;
        void Sample()
        {
            if (++frame == -59) state.Uncap();
            if (frame < 0) return;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (frame == 0)
            {
                start = previous = now;
                Measuring = true;
                allocated = GC.GetAllocatedBytesForCurrentThread();
                return;
            }
            times[frame - 1] = System.Diagnostics.Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds;
            previous = now;
            if (frame != count) return;
            long bytes = (GC.GetAllocatedBytesForCurrentThread() - allocated) / count;
            tree.ProcessFrame -= Sample;
            Measuring = false;
            state.Dispose();
            Array.Sort(times);
            double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(start, now).TotalSeconds;
            double cpu = System.Diagnostics.Stopwatch.GetElapsedTime(0, DrawTicks).TotalMilliseconds / Draws;
            double p95 = times[(int)Math.Ceiling(count * .95) - 1];
            Godot.GD.Print(FormattableString.Invariant($"[UOHD perf] {name} n={count} fps={count / seconds:F1} mean={seconds * 1000 / count:F2}ms p95={p95:F2}ms draw={cpu:F2}ms draws={Draws} mainThreadBytes/frame={bytes}"));
            tree.Quit();
        }
    }

    // Start facing screen-up. A screen-relative Right would turn 90 degrees.
    private static void CheckArrowTurns(World world)
    {
        int frame = 0;
        var tree = Client.Game.GetTree();
        tree.ProcessFrame += CheckFrame;
        void CheckFrame()
        {
            if (++frame < 6) return;
            if (frame >= 86)
            {
                using var down = new Godot.InputEventKey { Keycode = Godot.Key.Down, Pressed = frame == 86 };
                if (frame is 86 or 88) GodotInput.Handle(down);
                if (frame != 89) return;
                tree.ProcessFrame -= CheckFrame;
                CheckingInput = false;
                var player = world.Player;
                if (player.RequestedFineFacing != 0 || player.Steps.Count == 0 || player.Steps.Back().SubTileY != 6 ||
                    LastRequest is not [2, 0x40 or 0xC0, _, _, _, _, _, 6, 0] ||
                    Math.Abs(Client.Game.GetScene<GameScene>().WorldView.Yaw - 90) > .1f)
                {
                    Godot.GD.PushError("[UOHD] Backpedal must move south while facing north and keep yaw at 90.");
                    tree.Quit(1);
                    return;
                }
                Godot.GD.Print("[UOHD] Classic heading lock arrow turns and backpedal passed.");
                return;
            }
            int step = (frame - 6) % 40;
            bool right = frame < 46;
            if (step is 0 or 2)
            {
                using var arrow = new Godot.InputEventKey
                {
                    Keycode = right ? Godot.Key.Right : Godot.Key.Left, Pressed = step == 0
                };
                GodotInput.Handle(arrow);
            }
            if (step is not (2 or 39)) return;
            float yaw = Client.Game.GetScene<GameScene>().WorldView.Yaw;
            float target = right ? 112.5f : 90;
            bool eased = step == 2 ? yaw > 90 && yaw < 112.5f : Math.Abs(yaw - target) < .1f;
            byte facing = world.Player.RequestedFineFacing;
            if (!eased || facing != (right ? 1 : 0))
            {
                Godot.GD.PushError($"[UOHD] Arrow check failed at frame {frame}, facing {facing}, yaw {yaw}");
                tree.ProcessFrame -= CheckFrame;
                tree.Quit(1);
            }
        }
    }

    // A press off to the right must still walk straight. Drag right, then
    // left, then back to the starting X, changing projections along the way.
    private static void CheckHeadingLock(World world)
    {
        int frame = 0;
        float start = 0;
        var tree = Client.Game.GetTree();
        tree.ProcessFrame += CheckFrame;
        void CheckFrame()
        {
            if (++frame < 6) return;
            var scene = Client.Game.GetScene<GameScene>();
            var view = scene.WorldView;
            var profile = ProfileManager.CurrentProfile;
            var bounds = scene.Camera.Bounds;
            int step = (frame - 6) % 42;
            int drag = frame < 9 ? 0 : profile.UohdView switch { 1 => 80, 2 => -80, _ => 0 };
            Mouse.Position = new(bounds.X + bounds.Width / 2 + 80 + drag, bounds.Y + bounds.Height / 2 + (step < 20 ? 0 : -200));
            if (frame == 6)
            {
                start = view.Yaw;
                Button(true);
            }
            float expected = start + Math.Sign(drag) * 26.6f;
            float error = MathF.Abs(MathF.IEEERemainder(view.Yaw - expected, 360));
            if ((frame == 8 && (error > .01f || world.Player.RequestedFineFacing != 0)) ||
                (frame == 11 && (error < .01f || view.Yaw == start)) ||
                (step == 18 && error > 2f) || (step >= 36 && error > .1f))
            {
                Godot.GD.PushError($"[UOHD] Heading check failed at {frame}, yaw {view.Yaw}, expected {expected}");
                tree.ProcessFrame -= CheckFrame;
                tree.Quit(1);
                return;
            }
            if (step != 41) return;
            if (profile.UohdView < 3)
            {
                profile.UohdView++;
                return;
            }
            Button(false);
            tree.ProcessFrame -= CheckFrame;
            CheckingInput = false;
            Godot.GD.Print("[UOHD] Heading lock passed in all three views.");
        }

        static void Button(bool pressed)
        {
            UIManager.Update();
            using var button = new Godot.InputEventMouseButton
            {
                ButtonIndex = Godot.MouseButton.Right, Pressed = pressed,
                Position = new Godot.Vector2(Mouse.Position.X, Mouse.Position.Y) * Client.Game.DpiScale
            };
            GodotInput.Handle(button);
        }
    }

    private static void CheckControls(World world, ShipHelmGump helm)
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name + " (pointer over " + UIManager.MouseOverControl + ")");
        }

        static void Click(Control control, int x, int y)
        {
            Mouse.Position = new(control.ScreenCoordinateX + x, control.ScreenCoordinateY + y);
            Mouse.ButtonPress(MouseButtonType.Left);
            UIManager.OnMouseButtonDown(MouseButtonType.Left);
            Mouse.ButtonRelease(MouseButtonType.Left);
            UIManager.OnMouseButtonUp(MouseButtonType.Left);
        }

        var p = ProfileManager.CurrentProfile;
        var bar = UIManager.GetGump<TopBarGump>();
        var pad = UIManager.GetGump<CameraPadGump>();
        Check(pad != null && pad.Y >= bar.ExpandedHeight, "camera grip clear of top bar");
        Click(pad, 74, 34);
        Check(p.UohdView == 1, "classic");
        var follow = pad.FindControls<Checkbox>().Single();
        pad.Update();
        Check(follow.IsVisible, "classic heading lock");
        Click(pad, 138, 34);
        Check(p.UohdView == 2, "dimetric");
        pad.Update();
        Check(follow.IsVisible, "dimetric heading lock");
        Click(pad, 216, 34);
        Check(p.UohdView == 3, "perspective");
        Click(pad, 216, 34);
        Check(p.UohdView == 0, "back to the original view");
        Click(pad, 216, 34);
        Check(p.UohdView == 3, "perspective again");
        Click(follow, 6, 6);
        Check(p.UohdFollowHeading, "follow heading");
        Click(follow, 6, 6);
        Click(pad, 216, 62);
        var view = Client.Game.GetScene<GameScene>().WorldView;
        Click(pad, 134 + 48, 234);
        Check(CameraPadGump.SnapMode == CameraDial.Snap.Spot && Math.Abs(view.Yaw - 315) < .1f, "snap and orbit");
        Click(pad, 74, 62);
        view.Yaw = 45;
        view.Pitch = 35;
        var run = UIManager.GetGump<EmoteGump>().FindControls<Checkbox>().Single();
        bool wasRunning = p.AlwaysRun;
        Click(run, 6, 6);
        Check(p.AlwaysRun != wasRunning, "emotes run toggle");
        Click(run, 6, 6);
        Check(ShipHelmGump.NorthAngle(world, helm.Tiller) == 0, "north heading");
        Check(helm.FindControls<StbTextBox>().Single().Text == "Windward", "ship name from snapshot");
        var scene = Client.Game.GetScene<GameScene>();
        var till = helm.FindControls<NiceButton>().Single(b => b.ButtonParameter == (int)Helm.Sit);
        helm.FindControls<StbTextBox>().Single().SetKeyboardFocus();
        Click(till, 40, 20);
        Check(LastRequest?.SequenceEqual(ShipSnapshot.Request(Helm.Sit, helm.Tiller)) == true, "take till request");
        var ship = world.Ships.Find(world.Player).State;
        ship.Pilot = world.Player.Serial;
        ship.Flags = ShipFlags.Active;
        PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, ship.Encode());
        Check(world.Ships.Piloting && !world.Player.JumpAvailable, "server confirmed pilot cannot jump");
        using var down = new Godot.InputEventKey { Keycode = Godot.Key.Down, Pressed = true };
        GodotInput.Handle(down);
        Check(LastRequest.SequenceEqual(ShipSnapshot.Request(Helm.Manual, helm.Tiller, 1)), "reverse without rudder");
        down.Pressed = false;
        GodotInput.Handle(down);
        Check(LastRequest.SequenceEqual(ShipSnapshot.Request(Helm.Manual, helm.Tiller, 4)), "release reverse");
        using var up = new Godot.InputEventKey { Keycode = Godot.Key.Up, Pressed = true };
        GodotInput.Handle(up);
        Check(LastRequest.SequenceEqual(ShipSnapshot.Request(Helm.Manual, helm.Tiller, 7)), "forward key");
        using var right = new Godot.InputEventKey { Keycode = Godot.Key.Right, Pressed = true };
        GodotInput.Handle(right);
        Check(LastRequest.SequenceEqual(ShipSnapshot.Request(Helm.Manual, helm.Tiller, 8)), "forward and rudder");
        up.Pressed = false;
        right.Pressed = false;
        GodotInput.Handle(up);
        GodotInput.Handle(right);
        Check(LastRequest.SequenceEqual(ShipSnapshot.Request(Helm.Manual, helm.Tiller, 4)), "release key");
        var bounds = scene.Camera.Bounds;
        Mouse.Position = new(bounds.X + bounds.Width / 2 + 160, bounds.Y + bounds.Height / 2);
        using var mouse = new Godot.InputEventMouseButton
        {
            ButtonIndex = Godot.MouseButton.Right, Pressed = true,
            Position = new Godot.Vector2(Mouse.Position.X, Mouse.Position.Y) * Client.Game.DpiScale
        };
        UIManager.Update();
        GodotInput.Handle(mouse);
        Check(LastRequest.SequenceEqual(ShipSnapshot.Request(Helm.Aim, helm.Tiller, 450)), "right mouse aim");
        mouse.Pressed = false;
        GodotInput.Handle(mouse);
        Check(LastRequest.SequenceEqual(ShipSnapshot.Request(Helm.Manual, helm.Tiller, 4)), "release mouse");
        mouse.Pressed = true;
        GodotInput.Handle(mouse);
        Check(LastRequest.SequenceEqual(ShipSnapshot.Request(Helm.Aim, helm.Tiller, 450)), "repeat right click");
        mouse.Pressed = false;
        GodotInput.Handle(mouse);
        Check(LastRequest.SequenceEqual(ShipSnapshot.Request(Helm.Manual, helm.Tiller, 4)), "release double click");
        ship.Pilot = 0;
        PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, ship.Encode());
        Check(!world.Ships.Piloting, "server released pilot");
        var player = world.Player;
        Check(player.UsesSubTileMovement, "subtile walking follows enabled shard");
        p.UohdSubTileMovement = false;
        Check(!player.UsesSubTileMovement, "walking preference applies immediately");
        p.UohdSubTileMovement = true;
        byte odd = (byte)(player.FineFacing | 1);
        right.Pressed = true;
        GodotInput.Handle(right);
        scene.SteerPlayer(false);
        Check(player.Steps.Count == 1 && player.Steps.Back().SubTileDistance == 0 &&
            player.RequestedFineFacing == odd, "turn within legacy heading");
        right.Pressed = false;
        up.Pressed = true;
        GodotInput.Handle(right);
        GodotInput.Handle(up);
        scene.SteerPlayer(false);
        up.Pressed = false;
        GodotInput.Handle(up);
        Check(player.Steps.Count == 2 && player.Steps.Back().SubTileDistance == 6 &&
            LastRequest.Length == 9 && LastRequest[7] == 6 && LastRequest[8] == odd, "16-way walk request");
        player.Walker.DenyWalk(0xff, -1, -1, -1);
        CheckJumpInput();
        CheckingInput = false;
        helm.Confirm(new ShipSnapshot { Flags = ShipFlags.Moving }, true);
        Check(helm.FindControls<NiceButton>().Any(b => b.ButtonParameter == (int)Helm.Stand), "release the till");
        helm.Confirm(new ShipSnapshot { Flags = ShipFlags.Anchored }, false);
        Check(helm.FindControls<NiceButton>().Any(b => b.ButtonParameter == (int)Helm.Raise), "raise anchor");
        var emotes = UIManager.GetGump<EmoteGump>();
        emotes.Dispose();
        Click(bar, 186, 12);
        Check(UIManager.GetGump<EmoteGump>() != null, "reopen emotes");
        Click(bar, 290, 12);
        Check(UIManager.GetGump<ShipHelmGump>() == helm, "reuse boat helm");
        Click(bar, 121, 12);
        Check(pad.IsDisposed, "close camera");
        Click(bar, 121, 12);
        Check(UIManager.GetGump<CameraPadGump>() != null, "reopen camera");
        Click(bar, 355, 12);
        var options = UIManager.GetGump<OptionsGump>();
        Check(options?.ActivePage == OptionsGump.UohdPage, "UOHD page");
        options.Dispose();
        Godot.GD.Print("[UOHD] Controls passed.");

        void CheckJumpInput()
        {
            var chat = UIManager.SystemChat.TextBoxControl;
            bool wasActive = UIManager.SystemChat.IsActive;
            UIManager.SystemChat.IsActive = true;
            bool enterChat = p.ActivateChatAfterEnter;
            p.ActivateChatAfterEnter = false;
            using var space = new Godot.InputEventKey { Keycode = Godot.Key.Space, Unicode = 32, Pressed = true };
            LastRequest = null;
            GodotInput.Handle(space);
            GodotInput.ReleaseHeldKeys();
            Check(LastRequest == null, "focus loss cancels Space");
            GodotInput.Handle(space);
            space.Echo = true;
            GodotInput.Handle(space);
            Check(LastRequest == null && string.IsNullOrEmpty(chat.Text), "Space repeat stays armed without typing");
            space.Echo = space.Pressed = false;
            GodotInput.Handle(space);
            static string Emote() => LastRequest is [0x12, _, _, 0xc7, ..]
                ? System.Text.Encoding.ASCII.GetString(LastRequest, 4, LastRequest.Length - 4).TrimEnd('\0') : null;
            Check(Emote() == "jump" && player.JumpBlocksMovement && !player.IsJumping, "Space requests one server-confirmed jump");
            var start = new JumpPoint(player.X * CharacterJump.TileDistance + player.SubTileX,
                player.Y * CharacterJump.TileDistance + player.SubTileY, player.Z);
            var jump = new CharacterJump(start, start, player.FineFacing, 19);
            PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, JumpWire.Play(player.Serial, jump));
            uint now = Time.Ticks;
            try
            {
                Time.Ticks += 260;
                player.Update();
                Check(player.IsJumping && player.JumpBlocksMovement && Math.Round(player.Offset.Z) == 34 &&
                    player.CameraVerticalOffset == 0, "jump apex above a stationary camera");
                Time.Ticks = now + 460;
                player.Update();
                Check(player.Offset.Z == 0, "standing jump landing");
            }
            finally { Time.Ticks = now; }
            PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, JumpWire.Play(player.Serial, default));
            Check(!player.IsJumping && !player.JumpBlocksMovement, "interrupted jump releases movement");
            chat.SetText("hello");
            chat.CaretIndex = chat.Length;
            LastRequest = null;
            space.Pressed = true;
            GodotInput.Handle(space);
            space.Pressed = false;
            GodotInput.Handle(space);
            Check(chat.Text == "hello " && LastRequest == null, $"Space in chat (text '{chat.Text}', request {Emote()})");
            chat.ClearText();
            space.Pressed = true;
            GodotInput.Handle(space);
            var selected = SelectedObject.Object;
            SelectedObject.Object = world.Map.GetTile(player.X + 1, player.Y);
            mouse.ButtonIndex = Godot.MouseButton.Left;
            mouse.Pressed = true;
            GodotInput.Handle(mouse);
            Check(Emote() == JumpWire.Request(player.X + 1, player.Y), "Space-click landing tile");
            PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, JumpWire.Play(player.Serial, default));
            LastRequest = null;
            mouse.Pressed = false;
            GodotInput.Handle(mouse);
            space.Pressed = false;
            GodotInput.Handle(space);
            Check(LastRequest == null, "aim consumes Space release");
            SelectedObject.Object = selected;
            up.Pressed = true;
            GodotInput.Handle(up);
            space.Pressed = true;
            GodotInput.Handle(space);
            space.Pressed = false;
            GodotInput.Handle(space);
            up.Pressed = false;
            GodotInput.Handle(up);
            Check(Emote() == "jumpf", "moving Space requests a forward jump");
            var end = new JumpPoint(start.X + CharacterJump.TileDistance, start.Y, start.Z);
            jump = new CharacterJump(start, end, 4, 19, 400);
            PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, JumpWire.Play(player.Serial, jump));
            try
            {
                Time.Ticks += 200;
                player.Update();
                Check(player.IsJumping && player.Offset.X == 11 && player.Offset.Y == 11 &&
                    player.TryGetJumpFrame(out byte action, out _) && action == JumpWire.WalkAirAction,
                    "walking jump reaches the half-tile mark with the airborne clip");
                player.SetInWorldTile((ushort)end.TileX, (ushort)end.TileY, (sbyte)end.Z);
                Time.Ticks = now + 400;
                player.Update();
                Check(!player.JumpBlocksMovement && player.Offset.Z == 0 && player.Offset.X == 0 &&
                    player.Offset.Y == 0, "authoritative landing releases movement without repeating the stride");
            }
            finally
            {
                Time.Ticks = now;
                player.SetInWorldTile((ushort)start.TileX, (ushort)start.TileY, (sbyte)start.Z);
                PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, JumpWire.Play(player.Serial, default));
            }
            p.ActivateChatAfterEnter = enterChat;
            UIManager.SystemChat.IsActive = wasActive;
        }
    }

    private static void Advance()
    {
        var p = ProfileManager.CurrentProfile;
        switch (++Frame)
        {
            case 2: p.UohdView = 1; break;
            case 6: p.UohdView = 2; break;
            case 10: p.UohdView = 3; break;
            case 14: p.UohdMobileModels = false; p.UohdProps = false; p.UohdLighting = false; break;
            case 17: p.UohdView = 0; break;
            case 21: p.UohdMobileModels = true; p.UohdView = 3; p.UohdProps = true; p.UohdLighting = true; break;
            case 38:
                Client.Game.GetTree().ProcessFrame -= Advance;
                Exercise = false;
                break;
        }
    }
}
#endif
