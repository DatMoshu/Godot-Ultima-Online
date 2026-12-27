// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using GUO.Compat;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Network;
using GUO.Utility.Collections;

namespace GUO.Game.Managers
{
    // PORT DEVIATION (GUO): pair each boat packet with its own members and keep
    // the hull's render displacement separate from a mobile's walk Offset.
    internal sealed class BoatMovingManager
    {
        private readonly World _world;
        private readonly Dictionary<uint, Track> _tracks = new();
        private readonly List<uint> _retired = new();
        private readonly List<GameObject> _displaced = new();

        private sealed class Track
        {
            public readonly Deque<BoatStep> Steps = new();
            public uint LastPacket;
            public uint Started;
            public int Duration;
            // X/Y are projected ground pixels; Z is elevation in tile units.
            public Vector3 Displacement;
            public Direction Facing;
            public bool Committed;
            public ushort CommittedGraphic;
            public BoatMember[] Members = Array.Empty<BoatMember>();
            public BoatPresentationPose Pose;
        }

        // Member coordinates are relative to the hull's authoritative origin
        // (the pivot for both facings, including at a discrete art change).
        internal readonly record struct BoatMember(uint Serial, int X, int Y, int Z);
        internal readonly record struct BoatPresentationPose(
            uint HullSerial, Direction Facing, ushort OriginX, ushort OriginY, sbyte OriginZ,
            int OffsetX, int OffsetY, uint UpdatedTicks);

        private sealed record BoatStep(
            ushort X, ushort Y, sbyte Z, Direction MovingDir, Direction FacingDir, int Duration)
        {
            public readonly List<BoatMember> Members = new();
        }

        public BoatMovingManager(World world) => _world = world;

        private static int GetVelocity(byte speed) => speed switch
        {
            2 => 1000,
            4 => 250,
            > 4 => speed * 10,
            _ => 500
        };

        public void MoveRequest(Direction direction, byte speed)
            => NetClient.Socket.Send_MultiBoatMoveRequest(_world.Player, direction, speed);

        private Track GetTrack(uint serial)
        {
            if (!_tracks.TryGetValue(serial, out Track track))
                _tracks.Add(serial, track = new Track());
            return track;
        }

        public void AddStep(uint serial, byte speed, Direction movingDir, Direction facingDir, ushort x, ushort y, sbyte z)
        {
            Item hull = _world.Items.Get(serial);
            if (hull == null || hull.IsDestroyed)
                return;

            Track track = GetTrack(serial);
            uint now = Time.Ticks;
            bool empty = track.Steps.Count == 0;
            int interval = empty ? GetVelocity(speed) : Math.Max(1, (int)(now - track.LastPacket));
            if (empty)
                track.Started = now;

            while (track.Steps.Count > 5)
                track.Steps.RemoveFromFront();

            track.LastPacket = now;
            track.Committed = false;
            track.Steps.AddToBack(new BoatStep(x, y, z, movingDir, facingDir, interval));
        }

        public void PushItemToList(uint serial, uint memberSerial, int x, int y, int z)
        {
            if (!_tracks.TryGetValue(serial, out Track track) || track.Steps.Count == 0)
                return;

            var members = track.Steps.Back().Members;
            var member = new BoatMember(memberSerial, -x, -y, -z);
            for (int i = 0; i < members.Count; ++i)
            {
                if (members[i].Serial == memberSerial)
                {
                    members[i] = member;
                    return;
                }
            }
            members.Add(member);
        }

        // Adapter seam for a hull whose authoritative update already completed.
        // Publish only after the facing-specific multi and member tiles agree.
        // A turn switches art and its member snapshot together at the pivot.
        internal void RecordPresentationPose(
            Item hull, Direction facing, ReadOnlySpan<BoatMember> members, int initialDuration, bool discontinuity = false)
        {
            Track track = GetTrack(hull.Serial);
            uint now = Time.Ticks;
            BoatPresentationPose prior = track.Pose;
            int packetInterval = (int)(now - track.LastPacket);
            bool continuous = !discontinuity && track.Committed && prior.Facing == facing
                && Math.Max(Math.Abs(prior.OriginX - hull.X), Math.Abs(prior.OriginY - hull.Y)) <= 8
                && Math.Abs(prior.OriginZ - hull.Z) <= 8;
            if (continuous)
            {
                float remaining = 1 - Progress(track, now);
                int dx = prior.OriginX - hull.X;
                int dy = prior.OriginY - hull.Y;
                track.Displacement = new Vector3(
                    (dx - dy) * 22 + track.Displacement.X * remaining,
                    (dx + dy) * 22 + track.Displacement.Y * remaining,
                    prior.OriginZ - hull.Z + track.Displacement.Z * remaining);
            }
            else
                track.Displacement = Vector3.Zero;

            track.Steps.Clear();
            track.Started = track.LastPacket = now;
            track.Duration = Math.Max(1, packetInterval is > 0 and <= 2000 ? packetInterval : initialDuration);
            track.Facing = facing;
            track.Committed = true;
            track.CommittedGraphic = hull.Graphic;
            track.Members = members.ToArray();
            track.Pose = new BoatPresentationPose(hull.Serial, facing, hull.X, hull.Y, hull.Z, 0, 0, now);
        }

        public void Update()
        {
            uint now = Time.Ticks;
            foreach ((uint serial, Track track) in _tracks)
            {
                Item hull = _world.Items.Get(serial);
                if (hull == null || hull.IsDestroyed)
                {
                    _retired.Add(serial);
                    continue;
                }

                while (track.Steps.Count != 0)
                {
                    BoatStep step = track.Steps.Front();
                    bool sameTile = hull.X == step.X && hull.Y == step.Y;
                    if (!sameTile && now - track.Started < step.Duration)
                        break;

                    CommitStep(hull, step);
                    track.Facing = step.FacingDir;
                    track.Members = step.Members.ToArray();
                    track.Steps.RemoveFromFront();
                    track.Started = now;
                    if (!sameTile)
                        break;
                }
            }

            foreach (uint serial in _retired)
                ClearSteps(serial);
            _retired.Clear();
        }

        private void CommitStep(Item hull, BoatStep step, bool handoff = false)
        {
            int dx = step.X - hull.X, dy = step.Y - hull.Y;
            hull.X = step.X;
            hull.Y = step.Y;
            hull.Z = step.Z;
            hull.UpdateScreenPosition();

            if (hull.TNext != null || hull.TPrevious != null)
                hull.AddToTile();
            if (_world.HouseManager.TryGetHouse(hull, out House house))
                house.Generate(true, true, true);

            foreach (BoatMember member in step.Members)
            {
                Entity entity = _world.Get(member.Serial);
                if (entity == null || entity.IsDestroyed)
                    continue;

                if (handoff && entity is Mobile)
                {
                    _world.Ships.Carry(entity, dx, dy, (ushort)(step.X + member.X),
                        (ushort)(step.Y + member.Y), (sbyte)(step.Z + member.Z));
                    continue;
                }

                entity.X = (ushort)(step.X + member.X);
                entity.Y = (ushort)(step.Y + member.Y);
                entity.Z = (sbyte)(step.Z + member.Z);
                entity.UpdateScreenPosition();

                if (entity is not Mobile { Steps.Count: > 0 })
                    entity.Offset = Vector3.Zero;
                if (entity.TPrevious != null || entity.TNext != null)
                    entity.AddToTile();
            }
        }

        // PORT DEVIATION (GUO): a first subtile snapshot takes over presentation
        // while the last 0xF6 still owns the integer hull and member positions.
        internal void FinishMovement(uint serial)
        {
            if (_tracks.TryGetValue(serial, out Track track) && track.Steps.Count != 0
                && _world.Items.Get(serial) is { IsDestroyed: false } hull)
                CommitStep(hull, track.Steps.Back(), handoff: true);
            ClearSteps(serial);
        }

        private static float Progress(Track track, uint now)
            => track.Duration == 0 ? 1 : Math.Clamp((now - track.Started) / (float)track.Duration, 0, 1);

        // Run once before gathering/picking. All render paths use the same
        // projected position, with the independent stride applied by MobileView.
        internal void EvaluatePresentationFrame()
        {
            ClearPresentationPixels();
            uint now = Time.Ticks;
            foreach ((uint serial, Track track) in _tracks)
            {
                Item hull = _world.Items.Get(serial);
                if (hull == null || hull.IsDestroyed || (track.Committed &&
                    (hull.X != track.Pose.OriginX || hull.Y != track.Pose.OriginY || hull.Z != track.Pose.OriginZ
                     || hull.Graphic != track.CommittedGraphic)))
                {
                    _retired.Add(serial);
                    continue;
                }

                float x = 0, y = 0, elevation = 0;
                Direction facing = track.Facing;
                IReadOnlyList<BoatMember> members = track.Members;
                if (track.Committed)
                {
                    float remaining = 1 - Progress(track, now);
                    x = track.Displacement.X * remaining;
                    y = track.Displacement.Y * remaining;
                    elevation = track.Displacement.Z * remaining;
                }
                else if (track.Steps.Count != 0)
                {
                    BoatStep step = track.Steps.Front();
                    facing = step.FacingDir;
                    members = step.Members;
                    if (hull.X != step.X || hull.Y != step.Y)
                    {
                        float elapsed = Math.Min(now - track.Started, (uint)step.Duration);
                        x = y = elapsed / Constants.CHARACTER_ANIMATION_DELAY;
                        MovementSpeed.GetPixelOffset((byte)step.MovingDir, ref x, ref y,
                            step.Duration / (float)Constants.CHARACTER_ANIMATION_DELAY);
                        elevation = (step.Z - hull.Z) * elapsed / step.Duration;
                    }
                }

                var pixels = new Point((int)x, (int)(y - elevation * 4));
                track.Pose = new BoatPresentationPose(serial, facing, hull.X, hull.Y, hull.Z, pixels.X, pixels.Y, now);
                if (pixels == Point.Zero)
                    continue;

                // Moving art spans the water diamonds in front of the old
                // tile as soon as it crosses either tile axis. Use the front
                // tile on each axis, as the original moving sprite depth does.
                int groundY = (int)y;
                float depthOffset = MathF.Ceiling((groundY + pixels.X) / 44f)
                                  + MathF.Ceiling((groundY - pixels.X) / 44f)
                                  + elevation * 0.01f;
                Move(hull, pixels, depthOffset);
                if (_world.HouseManager.TryGetHouse(hull, out House house))
                    foreach (Multi part in house.Components)
                        Move(part, pixels, depthOffset);

                foreach (BoatMember member in members)
                    if (_world.Get(member.Serial) is Entity { IsDestroyed: false } entity)
                        Move(entity, pixels, depthOffset);
            }

            foreach (uint serial in _retired)
                ClearSteps(serial);
            _retired.Clear();
        }

        private void Move(GameObject obj, Point pixels, float depthOffset)
        {
            obj.SetBoatPresentation(pixels, depthOffset);
            _displaced.Add(obj);
        }

        private void ClearPresentationPixels()
        {
            foreach (GameObject obj in _displaced)
                obj.SetBoatPresentation(Point.Zero);
            _displaced.Clear();
        }

        internal bool TryGetPresentationPose(uint hullSerial, out BoatPresentationPose pose)
        {
            if (_tracks.TryGetValue(hullSerial, out Track track) && track.Pose.HullSerial == hullSerial)
            {
                pose = track.Pose;
                return true;
            }
            pose = default;
            return false;
        }

        internal bool TryGetPresentationMember(uint hullSerial, uint memberSerial, out BoatMember member)
        {
            if (_tracks.TryGetValue(hullSerial, out Track track))
            {
                IReadOnlyList<BoatMember> members = track.Steps.Count == 0 ? track.Members : track.Steps.Front().Members;
                foreach (BoatMember candidate in members)
                    if (candidate.Serial == memberSerial)
                    {
                        member = candidate;
                        return true;
                    }
            }
            member = default;
            return false;
        }

        // Legacy replacement packets cancel deferred tile commits. A grouped
        // adapter can then publish the new committed sample against its own
        // previous sample before draw-time discontinuity detection runs.
        internal void ClearPacketSteps(uint serial)
        {
            if (_tracks.TryGetValue(serial, out Track track) && !track.Committed)
                ClearSteps(serial);
        }

        public void ClearSteps(uint serial) => _tracks.Remove(serial);

        internal void Clear()
        {
            ClearPresentationPixels();
            _tracks.Clear();
        }
    }
}
