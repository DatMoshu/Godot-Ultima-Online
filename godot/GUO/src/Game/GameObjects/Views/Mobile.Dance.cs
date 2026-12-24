// SPDX-License-Identifier: BSD-2-Clause
using GUO.Configuration;
using GUO.IO;
using GUO.Renderer.Uohd;
using GUO.Renderer.Uohd.Skeletal;
using GUO.Game.Data;
using GUO.Network;
using Uohd.Dances;
using Uohd.Movement;

namespace GUO.Game.GameObjects;

// Only a shard announcement starts playback. Keep the pose clock separate
// from sprite AnimIndex and leave displacement to the movement queue.
internal partial class Mobile
{
    private const int DanceStepGraceMs = 500;
    // The retained pose sidecar samples the pavane at 48 Hz. Its feet are
    // fitted against this exact window of linear movement on the fine grid.
    private const int PavaneFps = 48;
    private const int PavaneKeys = 233;
    private const int PavaneStepStartMs = 1000;
    private const int PavaneStepDurationMs = 834;
    private const int PavaneTransferKeys = 40;
    private const int PavaneTurnKey = 40;

    private byte _danceAction;
    private uint _danceStarted;
    private int _danceFrames;
    private byte _danceFacing, _danceTravelFacing;
    private bool _danceStepSent;
    private bool _danceStepSynced;
    private (int X, int Y, int Z) _danceOrigin, _danceDestination;

    private (int X, int Y, int Z) DancePosition => FinePosition(X, Y, Z, SubTileX, SubTileY);
    internal byte DanceFacing => _danceFacing;

    private bool CanKeepDancing =>
        ProfileManager.CurrentProfile is { UohdMobileModels: true } profile &&
        WorldView.Mode(profile) != WorldProjection.Original && IsHuman && !IsDead && !IsMounted &&
        !IsFlying && !IsParalyzed && !InWarMode && World.Ships.Find(this)?.State.Pilot != Serial &&
        (this is not PlayerMobile player || !player.Pathfinder.CanSwimFrom(X, Y, Z));

    internal bool CanDance => CanKeepDancing && Steps.Count == 0 &&
        !JumpBlocksMovement && BedPose == BedPoseKind.None && !TryGetSittingInfo(out _);

    internal bool HasDance(int action) =>
        DanceWire.IsDance(action) && ProfileManager.CurrentProfile is { UohdMobileModels: true } profile &&
        WorldView.Mode(profile) != WorldProjection.Original && TryGetDanceClip((byte)action, out _);

    private bool TryGetDanceClip(byte action, out int frames)
    {
        frames = 0;
        if (GltfAssetManager.Root == null || GltfAssetManager.GetBody(Graphic)?.Clips.TryGetValue(action, out var clip) != true)
            return false;
        frames = clip.FrameCount;
        return frames > 0 && (action != DanceWire.CourtlyPavane || frames == PavaneKeys);
    }

    internal static void ReadDance(World world, ref StackDataReader reader)
    {
        if (reader.Remaining != 6 || reader.ReadUInt8() != DanceWire.Version ||
            !world.Mobiles.TryGetValue(reader.ReadUInt32BE(), out var mobile)) return;
        mobile.StartDance(reader.ReadUInt8());
    }

    internal static (byte Facing, byte Distance) DancePath(byte action, byte facing)
    {
        if (action != DanceWire.CourtlyPavane)
        {
            return (facing, action == DanceWire.TavernReel ? (byte)10 : (byte)0);
        }

        // Equalize world-space stride lengths across axial, diagonal and half-diagonal headings.
        byte side = (byte)((facing + 4) & 15);
        return (side, (side & 3) switch { 0 => (byte)16, 2 => (byte)11, _ => (byte)14 });
    }

    private static int DanceStepStart(byte action) => action switch
    {
        DanceWire.TavernReel => 16,
        DanceWire.CourtlyPavane => 48,
        _ => 0
    };

    internal void StartDance(byte action)
    {
        if (DanceWire.IsDance(action) && CanDance && TryGetDanceClip(action, out int frames))
        {
            _danceAction = action;
            _danceFrames = frames;
            _danceStarted = Time.Ticks;
            _danceFacing = FineFacing;
            _danceStepSent = false;
            _danceStepSynced = false;
            _danceOrigin = DancePosition;

            var (facing, distance) = DancePath(action, _danceFacing);
            _danceTravelFacing = facing;
            var delta = FineDirection.GetDelta(facing, distance);
            _danceDestination = (_danceOrigin.X + delta.X, _danceOrigin.Y + delta.Y, _danceOrigin.Z);
        }
    }

    internal void StopDance() => _danceAction = 0;

#if DEBUG
    // Exercise the remote path without a socket or altering the live player.
    internal static bool CheckDanceTravel(World world)
    {
        var dancer = new Mobile(world, 0x20000001)
        {
            Graphic = 400, Direction = Direction.North,
            X = world.Player.X, Y = world.Player.Y, Z = world.Player.Z
        };
        dancer.CheckGraphicChange();
        if (DancePath(DanceWire.TavernReel, 6) != (6, 10) ||
            DancePath(DanceWire.CourtlyPavane, 1) != (5, 14) ||
            DancePath(DanceWire.CourtlyPavane, 2) != (6, 11)) return false;
        dancer.StartDance(DanceWire.CourtlyPavane);
        dancer._danceStarted = unchecked(Time.Ticks - 1050);
        if (!dancer.TryGetDanceFrame(out _, out float key) || key != 48) return false;
        dancer.Direction = Direction.East;
        dancer.ApplyRemotePose(new RemotePose(dancer.X + 1, dancer.Y, dancer.Z, -6, 0, 4), false, false, false);
        dancer.LastStepTime = unchecked(Time.Ticks - PavaneStepDurationMs / 2);
        if (dancer.Steps.Count != 1 || !dancer.IsPavaneTravelStep(dancer.Steps.Front()) ||
            !dancer.TryGetDanceFrame(out _, out key) || key != 68 || dancer.DanceFacing != 0) return false;
        dancer.Steps.Front().Run = true;
        return !dancer.TryGetDanceFrame(out _, out _);
    }
#endif

    private void UpdateDance()
    {
        if (!TryGetDanceFrame(out byte action, out float key) || this is not PlayerMobile player ||
            !NetClient.Socket.IsConnected)
        {
            return;
        }

        var (facing, distance) = DancePath(action, _danceFacing);
        if (action == DanceWire.CourtlyPavane && key >= PavaneTurnKey)
        {
            // Walk packets turn independently of displacement. Only the lateral step changes
            // position, and the original facing is restored during the closing steps.
            bool arrived = DancePosition == _danceDestination;
            byte required = arrived ? _danceFacing : facing;
            if (FineFacing != required)
            {
                player.WalkDance(required, distance, turn: true);
                return;
            }
        }

        if (distance != 0 && !_danceStepSent && key >= DanceStepStart(action))
        {
            _danceStepSent = player.WalkDance(facing, distance, turn: false);
        }
    }

    internal bool TryGetDanceFrame(out byte action, out float frame)
    {
        action = _danceAction;
        frame = 0;
        if (action == 0)
        {
            return false;
        }

        bool pavane = action == DanceWire.CourtlyPavane;
        float fps = pavane ? PavaneFps : AnimationClip.FPS;
        uint elapsed = unchecked(Time.Ticks - _danceStarted);
        int key = (int)(elapsed * (fps / 1000f));
        if (key >= _danceFrames || !CanKeepDancing || !MatchesDanceMovement(elapsed, key))
        {
            StopDance();
            return false;
        }

        int stepFrame = DanceStepStart(action);
        bool travelQueued = Steps.Count != 0 && IsDanceStep(Steps.Front());
        if (stepFrame != 0 && !_danceStepSynced && (key >= stepFrame || (pavane && travelQueued)))
        {
            if (travelQueued || DancePosition == _danceDestination)
            {
                // Match the pose clock to the clock interpolating the accepted step.
                uint stepTime = DanceStepStartTime(action);
                _danceStarted = unchecked((pavane ? LastStepTime : Time.Ticks) - stepTime);
                _danceStepSynced = true;
                elapsed = unchecked(Time.Ticks - _danceStarted);
                key = (int)(elapsed * (fps / 1000f));
            }
            else
            {
                key = stepFrame;
            }
        }

        if (pavane && _danceStepSynced && elapsed >= PavaneStepStartMs &&
            elapsed < PavaneStepStartMs + PavaneStepDurationMs)
        {
            key = stepFrame + (int)((elapsed - PavaneStepStartMs) * PavaneTransferKeys / PavaneStepDurationMs);
        }

        // Keep the fitted 48 Hz foot contacts and the wait for an accepted
        // step exact. Interpolate the 12 Hz kicks and turn between keys.
        bool waiting = stepFrame != 0 && !_danceStepSynced && key >= stepFrame;
        frame = System.Math.Min(pavane || waiting ? key : elapsed * (fps / 1000f), _danceFrames - 1);
        return true;
    }

    private bool MatchesDanceMovement(uint elapsed, int frame)
    {
        bool pavane = _danceAction == DanceWire.CourtlyPavane;
        byte facing = FineFacing;
        var position = DancePosition;
        if (facing != _danceFacing && (!pavane || facing != _danceTravelFacing) ||
            position != _danceOrigin && position != _danceDestination)
        {
            return false;
        }

        if (Steps.Count == 0)
        {
            uint deadline = DanceStepStartTime(_danceAction) + DanceStepGraceMs;
            return (DanceStepStart(_danceAction) == 0 || position == _danceDestination || elapsed <= deadline) &&
                BedPose == BedPoseKind.None && !TryGetSittingInfo(out _);
        }

        int firstStep = DanceStepStart(_danceAction);
        if (firstStep == 0 || Steps.Count > (pavane ? 2 : 1))
        {
            return false;
        }

        if (pavane && frame >= PavaneTurnKey)
        {
            Step front = Steps.Front();
            var target = FinePosition(front.X, front.Y, front.Z, front.SubTileX, front.SubTileY);
            if (!front.Run && target == position &&
                front.ResolvedFineFacing == (position == _danceOrigin ? _danceTravelFacing : _danceFacing))
            {
                return Steps.Count == 1 || position == _danceOrigin && IsDanceStep(Steps[1]);
            }
        }

        return position == _danceOrigin && frame >= firstStep - 2 && IsDanceStep(Steps.Front()) &&
            (Steps.Count == 1 || IsPavaneReturnTurn(Steps[1]));
    }

    private bool IsDanceStep(Step step) =>
        !step.Run && step.ResolvedFineFacing == _danceTravelFacing &&
        FinePosition(step.X, step.Y, step.Z, step.SubTileX, step.SubTileY) == _danceDestination;

    private bool IsPavaneReturnTurn(Step step) =>
        _danceAction == DanceWire.CourtlyPavane && !step.Run && step.ResolvedFineFacing == _danceFacing &&
        FinePosition(step.X, step.Y, step.Z, step.SubTileX, step.SubTileY) == _danceDestination;

    private bool IsPavaneTravelStep(Step step) =>
        _danceAction == DanceWire.CourtlyPavane && DancePosition == _danceOrigin && IsDanceStep(step);

    private static uint DanceStepStartTime(byte action) => action == DanceWire.CourtlyPavane
        ? PavaneStepStartMs
        : (uint)System.Math.Ceiling(DanceStepStart(action) * 1000f / AnimationClip.FPS);

    private static (int X, int Y, int Z) FinePosition(int x, int y, int z, int subX, int subY) =>
        (x * UohdMovement.UnitsPerTile + subX, y * UohdMovement.UnitsPerTile + subY, z);
}
