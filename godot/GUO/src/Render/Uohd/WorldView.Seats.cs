// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using GUO.Game;
using GUO.Configuration;
using GUO.Game.Scenes;
using Uohd.WorldModels;
using Uohd.BedPose;
using GUO.Game.Data;
using GUO.Game.GameObjects;
#if !GUO_NO_UOHD
using GUO.Renderer.Uohd.Skeletal;
#endif
using Uohd.Ships;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    internal readonly record struct MattressBounds(float MaxSubX, float MaxSubY, float MattressHeight, float PillowInset, Vector3 VisualOffset = default);

    internal static MattressBounds MattressFor(GameObject bed, bool alongX)
    {
        ushort graphic = bed.Graphic;
        BedDefinition.CenterOffset(graphic, out int cx, out int cy);
        var fallback = new MattressBounds(alongX ? 11 : 10, alongX ? 10 : 11, cx != 0 && cy != 0 ? 3.5f : 2.5f, 0);
        var models = (Client.Game?.Scene as GameScene)?.WorldView?._models;
        var profile = ProfileManager.CurrentProfile;
        return models?.Enabled(graphic, profile.UohdWorldModels, profile.UohdProps) == true
            ? models.Mattress(graphic, fallback) with { VisualOffset = models.BedShift(bed) } : fallback;
    }

    internal static SeatBounds ChairBounds(ushort graphic)
    {
        var models = (Client.Game?.Scene as GameScene)?.WorldView?._models;
        var profile = ProfileManager.CurrentProfile;
        return models?.Enabled(graphic, profile.UohdWorldModels, profile.UohdProps) == true
            ? models.Seat(graphic) : SurfaceSupport.ResolveSeat(SeatSamples.Empty);
    }

    private sealed class RestState
    {
        internal int Seen, SeatFacing, Turn;
        internal uint Time;
        internal float Sit, Frame, ChairHeight;
        internal Vector3 Seat, Lie;
        internal bool Bed;
    }

    private readonly Dictionary<uint, RestState> _seats = new();
    private NMatrix[] _rest = [];
    private byte _sit;
    private float _height, _lie, _pivot;
    private Vector3 _restShift;
    private bool _atHelm, _relief;
    private bool Resting => _sit != 0 || _lie > 0;

    private static Vector3 Anchor(Vector3 offset) => new(offset.X, offset.Z * Height, offset.Y);

#if !GUO_NO_UOHD
    private int ResolveSeat(Mobile m, GltfModel body, ShipClientTrack track)
    {
        _restShift = Vector3.Zero;
        _sit = 0;
        _height = _lie = _pivot = 0;
        _atHelm = false;
        _relief = m is Crew { Resting: true };
        if (!m.IsHuman || m.IsMounted || m.IsDead || m.IsFlying || m.IsJumping || !body.Clips.ContainsKey(25)) return m.FineFacing;
        if (m is Crew || track?.State.Pilot == m.Serial)
        {
            _atHelm = true;
            _sit = 16;
            int quarter = _deck[m].Quarter;
            return ((_relief ? 2 : 14) + 4 * quarter) & 15;
        }

        var kind = m.BedPose;
        bool lying = kind == BedPoseKind.Lying;
        bool seated = kind != BedPoseKind.None;
        int facing = m.BedPoseFacing;
        Vector3 anchor = Anchor(m.BedPoseOffset);
        float height = 0;
        if (!seated && m.TryGetSeat(out var chair, out var seat))
        {
            var bounds = ChairBounds(seat.Graphic);
            int dx = m.SubTileX - seat.GroundSubX, dy = m.SubTileY - seat.GroundSubY;
            seated = true;
            facing = ChairTable.ResolveFacing((byte)m.Direction, chair) * 2;
            float x = bounds.CenterSubX - dx, y = bounds.CenterSubY - dy;
            if (bounds.HasModel)
            {
                height = bounds.SeatHeight;
                float backX = Math.Clamp((bounds.MaxSubX - bounds.MinSubX) * .14f, 0, 2.2f);
                float backY = Math.Clamp((bounds.MaxSubY - bounds.MinSubY) * .14f, 0, 2.2f);
                x += facing == 4 ? -backX : facing == 12 ? backX : 0;
                y += facing == 0 ? backY : facing == 8 ? -backY : 0;
            }
            anchor = new(x / 22, (seat.Z - m.Z) * Height, y / 22);
        }

        bool seen = _seats.TryGetValue(m.Serial, out var state) && state.Seen == _frame - 1;
        if (!seated && (!seen || state.Bed && m.Steps.Count != 0 && m.IsClearOfBeds())) return m.FineFacing;
        if (!seen) _seats[m.Serial] = state = new();
        uint now = Time.Ticks;
        float elapsed = seen ? unchecked(now - state.Time) / (float)Constants.CHARACTER_ANIMATION_DELAY : 0;
        state.Seen = _frame;
        state.Time = now;

        // Keep both endpoints while reversing a partly completed pivot.
        if (lying)
        {
            state.Lie = anchor;
            if (!state.Bed || state.Sit < 1)
            {
                if (m.TryGetLieSeat(out var edge, out var dir))
                {
                    state.Seat = Anchor(edge);
                    state.SeatFacing = dir;
                }
                else { state.Seat = anchor; state.SeatFacing = facing; }
            }
            state.Turn = RestPoseMath.LieTurnSteps(state.SeatFacing, facing);
        }
        else if (seated)
        {
            state.Seat = anchor;
            state.SeatFacing = facing;
        }
        if (seated)
        {
            state.Bed = kind != BedPoseKind.None;
            state.ChairHeight = height;
        }

        // A newly visible sleeper is already at rest. Otherwise finish sitting
        // before lifting the feet, and lower them first when getting up.
        int duration = RestPoseMath.LieDownTotalFrames(0, state.Turn);
        if (!seen && m is not PlayerMobile)
        {
            state.Sit = 1;
            state.Frame = lying ? duration : 0;
        }
        else if (lying)
        {
            float remaining = (1 - state.Sit) * RestPoseMath.SitFrames;
            state.Sit = Math.Min(1, state.Sit + elapsed / RestPoseMath.SitFrames);
            state.Frame = Math.Min(duration, state.Frame + Math.Max(0, elapsed - remaining));
        }
        else
        {
            const float rate = (float)RestPoseMath.LieDownFrames / RestPoseMath.GetUpFromLyingFrames;
            float remaining = state.Frame / rate;
            state.Frame = Math.Max(0, state.Frame - elapsed * rate);
            state.Sit = Math.Clamp(state.Sit + (seated ? 1 : -1) * Math.Max(0, elapsed - remaining) / RestPoseMath.SitFrames, 0, 1);
            if (state.Sit == 0 && !seated)
            {
                _seats.Remove(m.Serial);
                return m.FineFacing;
            }
        }

#if DEBUG
        if (m is PlayerMobile && Host.UohdShot.RestProgress is float progress && seated)
        {
            float frames = Math.Clamp(progress, 0, 1) * (RestPoseMath.SitFrames + (lying ? duration : 0));
            state.Sit = Math.Min(1, frames / RestPoseMath.SitFrames);
            state.Frame = Math.Max(0, frames - RestPoseMath.SitFrames);
        }
#endif
        Vector3 shift;
        if (state.Frame > 0)
        {
            var (lie, pivot, slide) = RestPoseMath.BedMotion(state.Frame, state.Turn);
            _lie = lie * 16;
            _pivot = pivot * state.Turn;
            shift = (state.Seat + Vector3.Up * (Mobile.SeatAboveOrigin * Height)).Lerp(state.Lie, slide);
        }
        else
        {
            float weight = RestPoseMath.Ease(state.Sit);
            _sit = (byte)MathF.Round(16 * weight);
            _height = state.ChairHeight;
            shift = state.Seat * weight;
        }
        _restShift = _deck.TryGetValue(m, out var deck) ? deck.Rotation * shift : shift;
        return state.SeatFacing;
    }

    private void BlendSeat(GltfModel model, NMatrix[] locals)
    {
        if (!Resting) return;
        int n = model.Skeleton.Names.Length;
        if (_rest.Length < n) _rest = new NMatrix[n];
        float weight;
        if (_lie > 0)
        {
            if (!LyingDownPoses.TryGetLocals(model.Skeleton, (byte)_lie, locals)) return;
            weight = _lie - (int)_lie;
            if (weight == 0 || !LyingDownPoses.TryGetLocals(model.Skeleton, (byte)(_lie + 1), _rest)) return;
        }
        else
        {
            if (!model.Clips.TryGetValue(25, out var seated)) return;
            seated.Sample(model.Skeleton, 0, _rest);
            weight = _sit / 16f;
        }
        for (int i = 0; i < n; i++)
        {
            if (NMatrix.Decompose(locals[i], out var sa, out var ra, out var ta) &&
                NMatrix.Decompose(_rest[i], out var sb, out var rb, out var tb))
                locals[i] = NMatrix.CreateScale(NVector3.Lerp(sa, sb, weight)) *
                    NMatrix.CreateFromQuaternion(NQuaternion.Slerp(ra, rb, weight)) *
                    NMatrix.CreateTranslation(NVector3.Lerp(ta, tb, weight));
            else locals[i] = NMatrix.Lerp(locals[i], _rest[i], weight);
        }
    }

    private static NVector3 Palm(float steer, int side, float pixelsPerMeter)
    {
        var pivot = new NVector3(-11, 22.6875f, 0);
        var grip = new NVector3(ShipFrame.GripSide - 11 - side * 2.25f,
            ShipFrame.GripAft + 11 + side * 2.25f, (float)ShipFrame.GripHeight);
        var delta = pivot + NVector3.TransformNormal(grip - pivot, NMatrix.CreateRotationZ(-MathF.PI / 12 * steer)) - new NVector3(3, 14, 3);
        return new((delta.Y - delta.X) / pixelsPerMeter, delta.Z * 4 / pixelsPerMeter,
            -(delta.X + delta.Y) / pixelsPerMeter);
    }

    // Clip 25 straddles a saddle. Keep its pelvis on the rail, round the
    // back and bring both knees inboard so the boots clear the hull.
    private void PoseTillerman(Skeleton skeleton, bool resting, float pixelsPerMeter, float steer)
    {
        if (!skeleton.Index.TryGetValue("foot_l", out int foot) ||
            !skeleton.Index.TryGetValue("ball_l", out int toe)) return;
        float forward = MathF.Sign(skeleton.RestGlobal[toe].M43 - skeleton.RestGlobal[foot].M43);
        float left = skeleton.Index.TryGetValue("hand_l", out int hand) ?
            MathF.Sign(skeleton.RestGlobal[hand].M41) : 1;
        float reach = left * steer;
        Bend("spine_01", 8f + steer * 4 + MathF.Max(0, steer) * 8, -10f * reach);
        Bend("spine_03", resting ? 6 : 10, -5f * reach);
        Bend("neck_01", -7f, 6f * reach);
        skeleton.Globals(_locals, _globals);
        Arm(1, "upperarm_l", "lowerarm_l", "hand_l", "middle_01_l");
        Arm(-1, "upperarm_r", "lowerarm_r", "hand_r", "middle_01_r");
        Aim("thigh_l", "calf_l", new(.06f, -.04f, forward));
        Aim("thigh_r", "calf_r", new(-.06f, -.04f, forward));
        Aim("calf_l", "foot_l", new(0, -1, -.04f * forward));
        Aim("calf_r", "foot_r", new(0, -1, -.04f * forward));
        Aim("foot_l", "ball_l", new(.1f, -.45f, forward));
        Aim("foot_r", "ball_r", new(-.1f, -.45f, forward));
        skeleton.Globals(_locals, _globals);

        void Arm(int side, string upper, string lower, string wrist, string knuckle)
        {
            float outward = left * side;
            if (resting || pixelsPerMeter <= 0 || !skeleton.Index.TryGetValue(upper, out int a) ||
                !skeleton.Index.TryGetValue(lower, out int b) || !skeleton.Index.TryGetValue(wrist, out int c) ||
                !skeleton.Index.TryGetValue(knuckle, out int d) || skeleton.Parent[d] != c)
            {
                Aim(upper, lower, new(.17f * outward, -1, .05f * forward));
                Aim(lower, wrist, new(-.35f * outward, -1.2f, forward));
                return;
            }
            NVector3 target = Palm(steer, side, pixelsPerMeter);
            target.X *= left;
            target.Z *= forward;
            target.Y -= (-.85f);
            var shoulder = _globals[a].Translation;
            var elbow = _globals[b].Translation;
            var handPos = _globals[c].Translation;
            float arm = NVector3.Distance(shoulder, elbow);
            // Aim the palm, not the wrist joint, at the wrap.
            float forearm = NVector3.Distance(elbow, handPos) +
                .8f * NVector3.Distance(handPos, _globals[d].Translation);
            var bend = ElbowOffset(target - shoulder, arm, forearm, outward);
            Aim(upper, lower, bend);
            var toGrip = target - (shoulder + bend);
            Aim(lower, wrist, toGrip);
            Aim(wrist, knuckle, toGrip);
        }

        // Rotate in parent space without changing bone lengths. Update
        // each parent before adjusting the next joint down the chain.
        void Aim(string name, string child, NVector3 direction)
        {
            if (!skeleton.Index.TryGetValue(name, out int joint) || skeleton.Parent[joint] < 0 ||
                !skeleton.Index.TryGetValue(child, out int end) || skeleton.Parent[end] != joint ||
                !NMatrix.Invert(_globals[skeleton.Parent[joint]], out var parent)) return;
            var from = NVector3.TransformNormal(_locals[end].Translation, _locals[joint]);
            var to = NVector3.TransformNormal(direction, parent);
            float w = from.Length() * to.Length() + NVector3.Dot(from, to);
            if (w < 1e-6f) return;
            var turn = NQuaternion.Normalize(new NQuaternion(NVector3.Cross(from, to), w));
            var rotated = _locals[joint] * NMatrix.CreateFromQuaternion(turn);
            rotated.Translation = _locals[joint].Translation;
            _locals[joint] = rotated;
            _globals[joint] = rotated * _globals[skeleton.Parent[joint]];
        }

        void Bend(string name, float degrees, float roll)
        {
            if (!skeleton.Index.TryGetValue(name, out int joint) || skeleton.Parent[joint] < 0 ||
                !NMatrix.Invert(_globals[skeleton.Parent[joint]], out var parent)) return;
            var axis = NVector3.Normalize(NVector3.TransformNormal(NVector3.UnitX, parent));
            var lateral = NVector3.Normalize(NVector3.TransformNormal(NVector3.UnitZ, parent));
            var bent = _locals[joint] * NMatrix.CreateFromAxisAngle(axis, (MathF.PI / 180 * degrees * forward))
                * NMatrix.CreateFromAxisAngle(lateral, (MathF.PI / 180 * roll));
            bent.Translation = _locals[joint].Translation;
            _locals[joint] = bent;
        }
    }

    // Two-link solve with elbows down and slightly outside the knees.
    // Clamp at full extension so smaller rigs never stretch or flip.
    internal static NVector3 ElbowOffset(NVector3 delta, float upper, float lower, float side)
    {
        float distance = delta.Length();
        if (distance < .0001f) return -NVector3.UnitY * upper;
        var axis = delta / distance;
        var pole = new NVector3(.38f * side, -1, 0);
        var normal = pole - axis * NVector3.Dot(pole, axis);
        if (normal.LengthSquared() < 1e-6f) normal = NVector3.UnitZ;
        float d = Math.Clamp(distance, MathF.Max(.0001f, MathF.Abs(upper - lower)), upper + lower);
        float along = (upper * upper - lower * lower + d * d) / (2 * d);
        float height = MathF.Sqrt(MathF.Max(0, upper * upper - along * along));
        return along * axis + height * NVector3.Normalize(normal);
    }
#endif
}
