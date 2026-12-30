// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using Godot;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.IO;
using GUO.Network;
using Uohd.Celestial;
using Uohd.Dances;
using Uohd.Ships;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    private System.Numerics.Vector3 _probeHand;
    private System.Numerics.Vector3 _initialHand;
    private int _probeAction;
    private byte[] _previousOrbitFrame;
    private Vector2 _stepsFrom;
    private int _stepsWrong;
    private int _visibleRoofs, _registeredRoofs, _liftedRoofs, _supportTriangles;

    // Use the live packet handler rather than the fixed screenshot hour.
    internal float Daylight => _daylight.X;

    private void SetProbeTime(World world, GUO.Configuration.Profile profile)
    {
        int hour = _frame switch { 1 => 8, 5 => 16, 9 => 0, _ => -1 };
        if (hour >= 0)
        {
            int offset = (int)new WorldClock(true, 0).LocalMinutes(default, world.MapIndex, world.Player.X);
            var held = new WorldClock(true, hour * 60 - offset);
            PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, WorldClockWire.Encode(held));
            var invalid = WorldClockWire.Encode(default);
            invalid[5]++;
            PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, invalid);
        }
        if (_frame == 13) profile.UseCelestialCycle = false;
        if (_frame == 17) profile.UseCelestialCycle = true;
    }

    private void CheckTime(World world, CelestialCycle.Frame? cycle)
    {
        if (_frame is not (4 or 8 or 12 or 16 or 20)) return;
        bool ok = world.CelestialClock.Held && _frame switch
        {
            4 => cycle?.Hour == 8 && _sun.Visible && _sun.Basis.Z.X > 0 && _dome.Visible,
            8 => cycle?.Hour == 16 && _sun.Visible && _sun.Basis.Z.X < 0 && _dome.Visible,
            12 or 20 => cycle?.Hour == 0 && _sun.Visible && _sun.Basis.Z.Y > 0 && _dome.Visible,
            _ => cycle == null && !_sun.Visible && !_dome.Visible
                && _daylight.IsEqualApprox(Vector3.One * world.Light.IsometricLevel)
        };
        if (!ok)
        {
            GD.PushError($"[UOHD] Clock check failed at frame {_frame}, hour {cycle?.Hour}.");
            Client.Game.GetTree().Quit(1);
        }
        else if (_frame == 20) GD.Print("[UOHD] Clock, directional shadows and sky toggle passed.");
    }

    private void CheckRoom(World world, int maxZ, bool hideRoofs)
    {
        var check = Host.UohdShot.RoomCheck;
        var policy = world.RoofPeeling;
        var room = policy.PlayerRoom;
        Host.UohdShot.RoomCheck = null;
        int hidden = 0, columns = 0, objects = 0, mismatches = 0;
        // Accept ShotRunner's roof_probes directly. Check both the local height
        // limit and exceptions for individual roof, trim and wall pieces.
        if (check["roof_probes"] is System.Text.Json.Nodes.JsonArray probes)
        {
            foreach (var probe in probes)
            {
                int x = (int)probe["x"], y = (int)probe["y"];
                int? actual = policy.TryGetCap(x, y, out int cap) ? cap : null;
                columns++;
                if (actual != (int?)probe["peeling_cap"]) mismatches++;
                foreach (var piece in probe["objects"].AsArray())
                {
                    int graphic = (int)piece["graphic"], z = (int)piece["z"];
                    var o = world.Map.GetTile(x, y);
                    while (o != null && (o is Land or Mobile or GameEffect || o.Graphic != graphic || o.Z != z))
                        o = o.TNext;
                    objects++;
                    if (o == null || policy.ShouldPeel(o) != (bool)piece["should_peel"])
                    {
                        if (mismatches++ < 3) GD.Print($"[UOHD] Room mismatch at {x},{y},{z} graphic {graphic}, found={o != null}");
                    }
                }
            }
        }
        bool street = false, overhead = false;
        foreach (var batch in _chunks.Values)
            foreach (var entry in batch.Entries)
            {
                if (policy.ShouldPeel(entry.Owner)) hidden++;
                if (entry.Owner is Land tile && tile.Z > world.Player.Z)
                {
                    if (tile.X == world.Player.X && tile.Y == world.Player.Y) overhead = true;
                    else street = true;
                }
            }
        if ((bool?)check["cellar"] == true && (overhead || !street)) mismatches++;
        string summary = $"{room.Type} floor={room.Floor} cap={room.Cap} tiles={policy.PeeledTiles} " +
            $"frame={_frame} columns={columns} objects={objects} mismatches={mismatches} " +
            $"maxZ={maxZ} hideRoofs={hideRoofs} leaked={hidden} ready={policy.Enabled} builds={policy.CompletedBuilds}";
        bool passed = policy.Enabled && room.Known && policy.CurrentPolicyMatches && policy.CompletedBuilds > 0
            && hidden == 0 && mismatches == 0 && room.Type.ToString() == (string)check["type"]
            && room.Floor == (int)check["floor"] && room.Cap == (int)check["cap"]
            && policy.PeeledTiles == (int)check["tiles"]
            && (check["max_z"] == null || maxZ == (int)check["max_z"])
            && (check["hide_roofs"] == null || hideRoofs == (bool)check["hide_roofs"]);
        if (passed) GD.Print($"[UOHD] Room check passed, {summary}");
        else
        {
            GD.PushError($"[UOHD] Room check failed, {summary}");
            Client.Game.GetTree().Quit(1);
        }
    }

    // At 2907,968 the valley opens onto a torch-lit wall. The sea to
    // the north switches from static diamonds to wet land at the same Z.
    private void CheckTileSeams()
    {
        using var image = _viewport.GetTexture().GetImage();
        var center = image.GetSize() / 2;
        int leaks = 0, gaps = 0;
        if (center.X < 290 || center.Y < 433)
        {
            GD.PushError("[UOHD] Tile seam probe needs at least a 580 x 866 world viewport.");
            Client.Game.GetTree().Quit(1);
            return;
        }
        for (int y = -99; y < -23; y++)
        for (int x = 140; x < 190; x++)
        {
            var color = image.GetPixel(center.X + x, center.Y + y);
            if (color.R > color.B + .08f) leaks++;
        }
        for (int y = -433; y < -373; y++)
        for (int x = 215; x < 289; x++)
        {
            var color = image.GetPixel(center.X + x, center.Y + y);
            if (color.B <= color.R) gaps++;
        }
        if (leaks == 0 && gaps == 0) GD.Print("[UOHD] Tile seam check passed.");
        else
        {
            GD.PushError($"[UOHD] Tile seam check failed: {leaks} warm roof pixels, {gaps} exposed seabed pixels.");
            Client.Game.GetTree().Quit(1);
        }
    }

    private Crew _probeCrew;
    private Vector3 _workingSeat;

    // One helm throughout: idle, tracked, piloted, released, idle again.
    private void CheckCrew(World world, ShipSnapshot ship)
    {
        var helm = world.Items.Get(ship.Tiller);
        bool piloting = _frame == 18;
        if (helm == null || !_crew.TryGetValue(helm, out var sailor) ||
            _crew.Count != 1 || _mobiles.Count != 2 || _modelCount != 2 || !_mobiles.Contains(sailor) ||
            (_probeCrew != null && sailor != _probeCrew) || sailor.Resting != piloting ||
            _helmTarget.HasValue != piloting || world.Ships.Attached(helm) != (_frame is 12 or 18 or 24) ||
            (piloting && Position(sailor).DistanceTo(Position(world.Player)) < 1) ||
            (_frame == 30 && !Position(sailor).IsEqualApprox(_workingSeat)))
        {
            GD.PushError($"[UOHD] Crew check failed on frame {_frame}.");
            Client.Game.GetTree().Quit(1);
            return;
        }
        if (_frame == 6) { _probeCrew = sailor; _workingSeat = Position(sailor); }
        if (_frame == 30)
        {
            GD.Print("[UOHD] Crew check passed.");
            return;
        }
        ship.Pilot = _frame == 12 ? world.Player.Serial : 0;
        if (_frame == 24) ship.Flags = 0;
        PacketHandlers.Handler.ParsePackets(NetClient.Socket, world, ship.Encode());
    }

    // At 3017,774 and yaw 315 this patch is entirely brown shingles.
    // The two pale plaster edges used to project through its centre.
    private void CheckGableSurface()
    {
        using var image = _viewport.GetTexture().GetImage();
        var origin = image.GetSize() / 2 - new Vector2I(351, 160);
        int plaster = 0;
        if (origin.X < 0 || origin.Y < 0)
        {
            GD.PushError("[UOHD] Gable probe needs at least a 702 x 320 world viewport.");
            Client.Game.GetTree().Quit(1);
            return;
        }
        for (int y = 0; y < 55; y++)
        for (int x = 0; x < 48; x++)
        {
            var color = image.GetPixel(origin.X + x, origin.Y + y);
            if (color.R > 120f / 255 && color.R - color.B < 45f / 255) plaster++;
        }
        if (plaster == 0) GD.Print("[UOHD] Gable surface check passed.");
        else
        {
            GD.PushError($"[UOHD] Gable surface check failed: {plaster} plaster pixels above the roof.");
            Client.Game.GetTree().Quit(1);
        }
    }

    private void CheckRoofs(string check)
    {
        string counts = $"{_registeredRoofs} registered roofs, {_liftedRoofs} pitch corrections, {_supportTriangles} support triangles";
        bool passed = check switch
        {
            "gable" or "vesper" => _registeredRoofs > 0 && _supportTriangles > 0,
            "classic" => _visibleRoofs > 0 && _registeredRoofs == 0 && _supportTriangles == 0,
            "pitch" => _registeredRoofs > 0 && _liftedRoofs > 0 && _supportTriangles > 0,
            "authored" => _registeredRoofs == 0 && _liftedRoofs == 0 && _supportTriangles == 0,
            _ => false
        };
        if (passed) GD.Print($"[UOHD] Roof check {check} passed, {counts}.");
        else
        {
            GD.PushError($"[UOHD] Roof check {check} failed, {counts}.");
            Client.Game.GetTree().Quit(1);
        }
    }

    // The viewport still contains the previous draw. Hold each yaw for a
    // second frame so readback includes the submitted camera and all meshes.
    private void CaptureOrbit()
    {
        var angles = Host.UohdShot.Orbit;
        int frame = _frame - 12;
        int index = Math.Max(0, frame / 2);
        if (frame > 0 && frame % 2 == 0)
        {
            using var capture = _viewport.GetTexture().GetImage();
            using var crop = Host.UohdShot.OrbitRegion is { } region ? capture.GetRegion(region) : null;
            var image = crop ?? capture;
            var file = System.IO.Path.Combine(Host.UohdShot.OrbitDirectory, $"{index - 1:D3}.png");
            if (image.SavePng(file) != Error.Ok) throw new System.IO.IOException(file);
            image.Convert(Image.Format.Rgba8);
            var pixels = image.GetData();
            // Only compare subpixel nudges. Large steps move to another test
            // angle. Use the same eight-level tolerance as shots:diff.
            if (index > 1 && Math.Abs(angles[index - 1] - angles[index - 2]) < .01f)
            {
                int changed = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                    if (Math.Abs(pixels[i] - _previousOrbitFrame[i]) > 8 ||
                        Math.Abs(pixels[i + 1] - _previousOrbitFrame[i + 1]) > 8 ||
                        Math.Abs(pixels[i + 2] - _previousOrbitFrame[i + 2]) > 8) changed++;
                float percent = 400f * changed / pixels.Length;
                GD.Print($"[UOHD] Orbit {angles[index - 2]} to {angles[index - 1]} changed {percent:F3}%");
                if (percent > Host.UohdShot.OrbitLimitPercent)
                {
                    GD.PushError($"[UOHD] Orbit exceeded {Host.UohdShot.OrbitLimitPercent}% at {file}");
                    Client.Game.GetTree().Quit(1);
                    return;
                }
            }
            _previousOrbitFrame = pixels;
            if (index == angles.Length) Client.Game.GetTree().Quit();
        }
        Yaw = angles[Math.Min(index, angles.Length - 1)];
    }

    // Moves the player through a tile in part steps, seen along both axes. Every picture, moved back by as much as the
    // ground moved, has to show the same pixels: otherwise the ground flickers while walking. Rows that swap are about
    // 60% of the picture, moving water and the player at most 6%.
    private void CheckSteps(World world)
    {
        const int First = 30, Hold = 3, Steps = 12;     // the viewport still contains the previous draw, so hold each step
        int step = (_frame - First) / Hold;
        if (_frame < First || (_frame - First) % Hold != 0) return;
        var player = world.Player;
        if (step > 0)
        {
            int index = (step - 1) % (Steps + 1);
            using var image = _viewport.GetTexture().GetImage();
            image.Convert(Image.Format.Rgba8);
            var pixels = image.GetData();
            var at = OnScreen(world.Map.GetTile(player.X, player.Y, false));
            if (index == 0) (_previousOrbitFrame, _stepsFrom) = (pixels, at);
            var moved = at - _stepsFrom;
            int dx = Mathf.RoundToInt(moved.X), dy = Mathf.RoundToInt(moved.Y), changed = 0, compared = 0;
            int width = image.GetWidth(), height = image.GetHeight(), rim = 40;
            for (int y = rim; y < height - rim; y++)
            for (int x = rim; x < width - rim; x++)
            {
                int now = ((y + dy) * width + x + dx) * 4, then = (y * width + x) * 4;
                compared++;
                if (Math.Abs(pixels[now] - _previousOrbitFrame[then]) > 8 ||
                    Math.Abs(pixels[now + 1] - _previousOrbitFrame[then + 1]) > 8 ||
                    Math.Abs(pixels[now + 2] - _previousOrbitFrame[then + 2]) > 8) changed++;
            }
            float percent = 100f * changed / compared;
            GD.Print($"[UOHD] Step {index} at {_yaw} degrees: moved {moved.X:F2}, {moved.Y:F2} pixels, {percent:F2}% changed.");
            if (percent > 20 || moved.DistanceTo(new Vector2(dx, dy)) > .05f) _stepsWrong++;
            if (step == 2 * (Steps + 1))
            {
                if (_stepsWrong == 0) GD.Print("[UOHD] Step check passed.");
                else GD.PushError($"[UOHD] Step check failed: the picture flickers in {_stepsWrong} of {step} steps.");
                Client.Game.GetTree().Quit(_stepsWrong == 0 ? 0 : 1);
                return;
            }
        }
        int next = step % (Steps + 1);
        player.SetSubTilePosition((sbyte)((next + 1) / 2), (sbyte)(next / 2));
        Yaw = step <= Steps ? 45 : 135;
    }

#if !GUO_NO_UOHD
    private void ObservePose(Skeletal.GltfModel model, int action)
    {
        _probeAction = action;
        if (model.Skeleton.Index.TryGetValue("hand_l", out int hand))
            _probeHand = _globals[hand].Translation;
    }
#endif

    private void CheckView(World world, Camera camera, GameObject hit)
    {
        int frame = Host.UohdShot.Frame;
        if (frame is not (4 or 8 or 12 or 15 or 23 or 27 or 36)) return;

        void Check(bool ok, string what)
        {
            if (ok) return;
            GD.PushError($"[UOHD] Frame {frame} failed {what}");
            Client.Game.GetTree().Quit(1);
        }

        Check(_mode == (frame switch { 4 => WorldProjection.Classic, 8 => WorldProjection.Dimetric, _ => WorldProjection.Perspective }), "view");
        Check(_modelCount == (frame == 15 ? 0 : frame == 36 ? 2 : 1) && _gearCount == (frame == 15 ? 0 : 2), "model toggle and dressed player");
#if !GUO_NO_UOHD
        if (frame == 36)
        {
            Check(_probeAction == DanceWire.TambourineSpin && (_probeHand - _initialHand).Length() > .001f, "animated hand joint");
            Check(_strides.TryGetValue(2, out var walk) && walk.Phase > 0, "distance-driven walk");
            GD.Print($"[UOHD] Checked animated pose {frame}, action {_probeAction}, walk phase {walk.Phase}.");
            return;
        }
#endif
        Check(ReferenceEquals(hit, world.Player), "player pick");
        foreach (var material in _materials.Values)
        {
            Check(material.GetShaderParameter("shaded").AsBool() == (frame != 15), "lighting toggle");
            Check(material.GetShaderParameter("daylight").AsVector3().IsEqualApprox(Vector3.One * world.Light.IsometricLevel),
                "world ambient level");
        }
        Check(_lights.Exists(light => light.Visible) == (frame != 15), "local light toggle");
#if !GUO_NO_UOHD
        if (frame == 15)
        {
            foreach (var surface in _skins.Values)
                Check(surface.Count == 0 && surface.CheckPixels(out _, out _), "disabled models leave no uploaded mesh");
        }
        else
        {
            int torch = _sources.FindIndex(source => source.Carried);
            Check(torch >= 0 && torch < MaxLights && _lightAtlas != null, "carried light and atlas");
            if (torch >= 0 && torch < MaxLights)
            {
                int row = torch + 1;
                var source = _lightImage.GetPixel(0, row);
                var rect = _lightImage.GetPixel(1, row);
                var parameters = _lightImage.GetPixel(2, row);
                Check(_lights[torch].LightEnergy == row && Mathf.IsEqualApprox(source.A, 14 * Height)
                    && rect.B > 0 && rect.A > 0 && Mathf.IsEqualApprox(parameters.R, rect.B / Pixels)
                    && parameters.G > 0 && parameters.A == _lights[torch].OmniRange, "torch footprint and flame height");
            }
            // A metre of mobile height follows the model camera even if the
            // map stretches vertically or the player orbits to a new pitch.
            var calibration = Skeletal.ImpostorCamera.Default;
            var projection = new MobileProjection(this, calibration, _target, _target);
            Vector2 Screen(Vector3 p) => _camera.UnprojectPosition(_stretch * p);
            Vector2 foot = Screen(projection.Place(Vector3.Zero));
            float pixels = Screen(_right).DistanceTo(Screen(Vector3.Zero));
            float inset = _mode == WorldProjection.Perspective ? 0 : 3;
            Check((foot - Screen(Vector3.Zero)).DistanceTo(new Vector2(calibration.PlacementX, -inset) * (pixels / Pixels)) < .08f,
                "mobile foot anchor");
            float angle = _mode == WorldProjection.Dimetric ? MathF.PI / 6 : calibration.Elevation;
            var head = Screen(projection.Place(Vector3.Up));
            Check((foot - head).DistanceTo(new(0, pixels * MathF.Cos(angle))) < .08f, "mobile projection height");
            bool edge = false, solid = false;
            foreach (var surface in _skins.Values)
            {
                Check(surface.CheckPixels(out bool outline, out bool interior), "constant mobile pixel attributes");
                edge |= outline;
                solid |= interior;
            }
            Check(edge && solid, "filtered mobile outline and opaque interior");
        }
#endif
        if (_mode != WorldProjection.Perspective)
        {
            Vector2 Project(Vector3 delta) => _camera.UnprojectPosition(_stretch * delta);
            Vector2 center = Project(Vector3.Zero);
            Vector2 east = (Project(Vector3.Right) - center) * camera.Zoom;
            Vector2 up = (Project(Vector3.Up * Height) - center) * camera.Zoom;
            Check(east.DistanceTo(new(22, frame == 4 ? 22 : 11)) < .05f, "tile projection");
            Check(up.DistanceTo(new(0, -4)) < .05f, "Z projection");
        }
        var right = MovementVector(80, 0);
        if (frame == 27)
        {
            Check(right.Y > 0 && System.Math.Abs(right.X) < 2, "rotated walking");
            _initialHand = _probeHand;
            foreach (byte action in new[] { DanceWire.TavernReel, DanceWire.CourtlyPavane, DanceWire.TambourineSpin })
                Check(world.Player.HasDance(action), $"dance clip {action}");
            Check(Mobile.CheckDanceTravel(world), "dance stride, contact, facing and cancellation");
            var reader = new StackDataReader(DanceWire.Play(world.Player.Serial, DanceWire.TambourineSpin).AsSpan(5));
            Mobile.ReadDance(world, ref reader);
            var walker = world.GetOrCreateMobile(2);
            walker.Graphic = 401;
            walker.CheckGraphicChange();
            walker.SetInWorldTile((ushort)(world.Player.X - 2), (ushort)(world.Player.Y + 1), world.Player.Z);
            walker.Direction = Direction.East;
            Check(walker.EnqueueStep(walker.X + 1, walker.Y, walker.Z, Direction.East, false), "queue NPC walk");
        }
        else
            Check(right.X > 0 && System.Math.Abs(right.Y) < 2, "walking");
        if (frame == 23)
        {
            for (int i = 0; i < 6; ++i) Orbit(true, false);
            Orbit(true, true);
        }
        GD.Print($"[UOHD] Checked frame {frame} {_mode}, hit {hit?.GetType().Name}.");
    }
}
#endif
