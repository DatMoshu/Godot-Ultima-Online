// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using GUO.Assets;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;

namespace GUO.Automation;

// One assertion stream per observer. Sample the sprite submission on the
// drawing thread; FramePostDraw pairs it with the completed render frame.
internal sealed class BoatFrameTrace
{
    private const int Capacity = 7200;
    private const int ReadLimit = 60;
    private static BoatFrameTrace _recording;
    private readonly List<string> _rows = new();
    private uint _hull, _rider;
    private ulong _drawFrame;
    private int _overflow;
    private string _phase, _deviceInput;
    private string _armedControl, _drawControl;
    private Transform2D _matrix;
    private Vector2I _size;
    private World _world;
    private object _submitted;
    private Vector2? _foot;
    private byte? _group, _bodyFrame;
    private bool? _locomotion;

    internal string Control(JsonElement args)
    {
        switch (args.GetProperty("action").GetString())
        {
            case "start":
                _hull = args.GetProperty("hull").GetUInt32();
                _rider = args.GetProperty("rider").GetUInt32();
                if (_hull == 0 || _rider == 0) throw new ArgumentException();
                _rows.Clear();
                _overflow = 0;
                _submitted = null;
                SetPhase(args);
                _recording = this;
                break;
            case "mark":
                SetPhase(args);
                break;
            case "inject":
                string control = args.GetProperty("control").GetString();
                if (_recording != this || control is not ("slip" or "walk") || _armedControl != null)
                    throw new ArgumentException();
                _armedControl = control;
                break;
            case "stop":
                Stop();
                break;
            case "read":
                int start = args.GetProperty("offset").GetInt32();
                if (start < 0 || start > _rows.Count) throw new ArgumentOutOfRangeException();
                return string.Join("\n", _rows.GetRange(start, Math.Min(ReadLimit, _rows.Count - start)));
            default:
                throw new ArgumentException();
        }

        return JsonSerializer.Serialize(new { frames = _rows.Count, overflow = _overflow, page_size = ReadLimit });
    }

    private void SetPhase(JsonElement args)
    {
        string phase = args.GetProperty("phase").GetString();
        string input = args.TryGetProperty("device_input", out var value) ? value.GetString() : "none";
        if (phase is not ("approach" or "straight" or "turn" or "stop" or "input") || input == null || input.Length > 100)
            throw new ArgumentException();

        _phase = phase;
        _deviceInput = input;
    }

    internal void Stop()
    {
        if (_recording == this)
            _recording = null;
        _world = null;
        _submitted = null;
        _armedControl = _drawControl = null;
    }

    internal void FramePostDraw()
    {
        ++_drawFrame;
        if (_recording != this)
            return;
        if (_rows.Count == Capacity)
            ++_overflow;
        else
            _rows.Add(JsonSerializer.Serialize(new
            {
                draw_frame = _drawFrame,
                frame_time_usec = Godot.Time.GetTicksUsec(),
                phase = _phase,
                device_input = _deviceInput,
                hull = _hull,
                rider = _rider,
                visible = _submitted != null && _foot.HasValue,
                visibility_basis = "body sprite submitted; anchor inside world viewport",
                foot_native_px = _submitted == null ? null : Coordinates(_foot),
                animation_group = _submitted == null ? null : _group,
                animation_frame = _submitted == null ? null : _bodyFrame,
                locomotion = _submitted == null ? null : _locomotion,
                injected = _submitted != null && _foot.HasValue ? _drawControl : null,
                support_native_px = _submitted == null ? null : _support,
                submission = _submitted
            }));

        if (_submitted != null && _foot.HasValue && _drawControl != null)
            _armedControl = null;
        _submitted = null;
        _world = null;
    }

    private float[] _support;

    private static float[] Coordinates(Vector2? point)
        => point is Vector2 pixel ? new[] { pixel.X, pixel.Y } : null;

    internal static void BeginWorld(World world, Transform2D matrix, Vector2I size)
    {
        if (_recording is not { } trace)
            return;

        trace._world = world;
        trace._matrix = matrix;
        trace._size = size;
        trace._submitted = null;
        trace._foot = null;
        trace._group = trace._bodyFrame = null;
        trace._locomotion = null;
        trace._support = null;
        trace._drawControl = null;
    }

    // Negative controls perturb the submitted body and leave the independent
    // support projection intact. The frame records when the control lands.
    internal static void ApplyControl(Mobile rider, ushort body, ref int anchorX, int anchorY, ref byte group)
    {
        if (_recording is not { _armedControl: not null } trace || trace._world != rider.World
            || rider.Serial != trace._rider || trace._phase is not ("straight" or "turn" or "stop")
            || !rider.World.BoatMovingManager.TryGetPresentationMember(trace._hull, trace._rider, out _))
            return;

        Vector2 foot = trace._matrix * new Vector2(anchorX, anchorY);
        if (trace._matrix.X.X <= 0 || foot.X < 0 || foot.Y < 0
            || foot.X >= trace._size.X - 4 || foot.Y >= trace._size.Y)
            return;

        if (trace._armedControl == "slip")
            anchorX += (int)MathF.Ceiling(2 / trace._matrix.X.X);
        else
        {
            var kind = Client.Game.UO.FileManager.Animations.GetGroupIndex(body, Client.Game.UO.Animations.GetAnimType(body));
            if (kind != AnimationGroups.People || group != (byte)PeopleAnimationGroup.Stand)
                return;
            group = (byte)PeopleAnimationGroup.WalkUnarmed;
        }
        trace._drawControl = trace._armedControl;
    }

    internal static void SubmitBody(Mobile rider, int anchorX, int anchorY, ushort body, byte group, byte frame)
    {
        if (_recording is not { } trace || trace._world != rider.World || rider.Serial != trace._rider)
            return;

        Vector2 foot = trace._matrix * new Vector2(anchorX, anchorY);
        if (foot.X >= 0 && foot.Y >= 0 && foot.X < trace._size.X && foot.Y < trace._size.Y)
            trace._foot = foot;
        trace._group = group;
        trace._bodyFrame = frame;
        var kind = Client.Game.UO.FileManager.Animations.GetGroupIndex(body, Client.Game.UO.Animations.GetAnimType(body));
        trace._locomotion = kind switch
        {
            AnimationGroups.People => (PeopleAnimationGroup)group is
                PeopleAnimationGroup.WalkUnarmed or PeopleAnimationGroup.WalkArmed or
                PeopleAnimationGroup.RunUnarmed or PeopleAnimationGroup.RunArmed or PeopleAnimationGroup.WalkWarmode or
                PeopleAnimationGroup.OnmountRideSlow or PeopleAnimationGroup.OnmountRideFast or PeopleAnimationGroup.AttackUnarmedAndWalk,
            AnimationGroups.Low => (LowAnimationGroup)group is LowAnimationGroup.Walk or LowAnimationGroup.Run,
            AnimationGroups.High => (HighAnimationGroup)group == HighAnimationGroup.Walk,
            _ => null
        };
    }

    internal static void EndWorld(World world, int cameraX, int cameraY)
    {
        if (_recording is not { } trace || trace._world != world)
            return;

        trace._world = null;
        var rider = world.Mobiles.Get(trace._rider);
        var boats = world.BoatMovingManager;
        bool hasPose = boats.TryGetPresentationPose(trace._hull, out var pose);
        bool hasMember = boats.TryGetPresentationMember(trace._hull, trace._rider, out var member);
        if (hasPose && hasMember)
        {
            int x = pose.OriginX + member.X;
            int y = pose.OriginY + member.Y;
            int z = pose.OriginZ + member.Z;
            // Independent isometric projection from the packet stance, using
            // the captured camera, hull displacement and native body baseline.
            trace._support = Coordinates(trace._matrix * new Vector2(
                (x - y) * 22 - cameraX + pose.OffsetX,
                (x + y) * 22 - z * 4 - cameraY + pose.OffsetY - 3));
        }

        var profile = ProfileManager.CurrentProfile;
        trace._submitted = new
        {
            observer = world.Player.Serial,
            observer_tile = new[] { (int)world.Player.X, world.Player.Y, world.Player.Z },
            map = world.MapIndex,
            camera_offset = new[] { cameraX, cameraY },
            camera_transform = new[] { trace._matrix.X.X, trace._matrix.X.Y, trace._matrix.Y.X,
                trace._matrix.Y.Y, trace._matrix.Origin.X, trace._matrix.Origin.Y },
            viewport_size = new[] { trace._size.X, trace._size.Y },
            hull_heading = hasPose ? (int?)pose.Facing : null,
            hull_tile = hasPose ? new[] { (int)pose.OriginX, pose.OriginY, pose.OriginZ } : null,
            hull_offset_px = hasPose ? new[] { pose.OffsetX, pose.OffsetY } : null,
            pose_ticks = hasPose ? (uint?)pose.UpdatedTicks : null,
            deck_local_support = hasMember ? new[] { member.X, member.Y, member.Z } : null,
            rider_tile = rider == null ? null : new[] { (int)rider.X, rider.Y, rider.Z },
            rider_facing = rider == null ? null : (int?)rider.Direction,
            rider_walk_offset = rider == null ? null : new[] { rider.Offset.X, rider.Offset.Y, rider.Offset.Z },
#if GUO_LABS
            labs_build = true,
#else
            labs_build = false,
#endif
            harbor_pose_override_present = System.Environment.GetEnvironmentVariable("GUO_HARBOR_POSE") != null,
            smooth_boats = profile.UseSmoothBoatMovement,
            water = profile.WaterStyle,
            enhanced_hd = profile.EnhancedHD,
            depth_world = GUO.Renderer.DepthWorldProbe.FrameAdmitted
        };
    }
}
#endif
