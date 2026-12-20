// Shared by ClassicUO and Godot-Ultima-Online. Edit UltimateProtocol/shared/ships.
using System;

namespace Uohd.Ships
{
    public readonly struct ShipPoseSample
    {
        public readonly float PoseX;
        public readonly float PoseY;
        public readonly float HeadingTenths;
        public readonly float YawRad;
        public readonly float YawDeg;
        public readonly float BankRad;
        public readonly float RollRad;
        public readonly float PitchRad;
        public readonly float HeaveTiles;
        public readonly int SteeringStep;
        public readonly int ShiftPxX;
        public readonly int ShiftPxY;

        public ShipPoseSample(
            float poseX,
            float poseY,
            float headingTenths,
            float yawRad,
            float yawDeg,
            float bankRad,
            float rollRad,
            float pitchRad,
            float heaveTiles,
            int steeringStep,
            int shiftPxX,
            int shiftPxY)
        {
            PoseX = poseX;
            PoseY = poseY;
            HeadingTenths = headingTenths;
            YawRad = yawRad;
            YawDeg = yawDeg;
            BankRad = bankRad;
            RollRad = rollRad;
            PitchRad = pitchRad;
            HeaveTiles = heaveTiles;
            SteeringStep = steeringStep;
            ShiftPxX = shiftPxX;
            ShiftPxY = shiftPxY;
        }
    }

    // Engine-independent client track interpolation, rudder easing, cosmetic
    // wave motion and isometric tile shift for 0xBF/0x0087 snapshots.
    public class ShipClientTrack
    {
        public const int FullLock = 12;
        public const uint ExpireMs = 2500;
        public const uint RudderHoldMs = ShipFrame.TickMs * 2;
        public const float EaseMs = 140f;
        public const float MaxBankRad = 0.043f;
        public const float WaveRollRad = 0.011f;
        public const float WavePitchRad = 0.006f;
        public const float WaveHeaveTiles = 0.018f;
        public const float WavePeriodMs = 3000f;
        public const uint WavePhaseWrapMs = 60000;

        private float _steer;
        private float _rudder;

        public ShipSnapshot State { get; private set; }
        public float FromX;
        public float FromY;
        public float FromHeading;
        public float ToX;
        public float ToY;
        public float ToHeading;
        public float PoseX;
        public float PoseY;
        public float PoseHeading;
        public uint Received { get; private set; }
        public uint Updated { get; private set; }
        public float Bank { get; private set; }
        public float Yaw { get; private set; }
        public int? PreviewSteering { get; set; }
        public int SteeringStep => PreviewSteering ?? (int)Math.Round(_steer * FullLock, MidpointRounding.ToEven);
        public int ShiftPxX { get; private set; }
        public int ShiftPxY { get; private set; }

        private static float Clamp(float value, float min, float max) =>
            value < min ? min : (value > max ? max : value);

        public virtual void Accept(ShipSnapshot state, uint nowTicks)
        {
            if (state == null)
            {
                return;
            }
            _rudder = State == null ? 0f : Clamp(
                ShipFrame.Delta((int)ToHeading, state.Heading) / (float)ShipFrame.TurnStep, -1f, 1f);
            float nextX = state.X + 0.5f + state.OffsetX * (2f / ShipFrame.Tile);
            float nextY = state.Y + 0.5f + state.OffsetY * (2f / ShipFrame.Tile);
            float nextHeading = state.Heading;
            if (State == null || Math.Abs(State.X - state.X) > 1 || Math.Abs(State.Y - state.Y) > 1)
            {
                PoseX = nextX;
                PoseY = nextY;
                PoseHeading = nextHeading;
            }
            FromX = PoseX;
            FromY = PoseY;
            FromHeading = nextHeading - ShipFrame.Delta((int)Math.Round(PoseHeading, MidpointRounding.ToEven), state.Heading);
            ToX = nextX;
            ToY = nextY;
            ToHeading = nextHeading;
            Received = nowTicks;
            State = state;
        }

        public ShipPoseSample Evaluate(int rootX, int rootY, int proxyQuarter, uint nowTicks,
            int tileHalfWidthPx, int tileHalfHeightPx)
        {
            float t = Clamp((nowTicks - Received) / (float)ShipFrame.TickMs, 0f, 1f);
            PoseX = FromX + (ToX - FromX) * t;
            PoseY = FromY + (ToY - FromY) * t;
            PoseHeading = FromHeading + (ToHeading - FromHeading) * t;
            float a = (float)(PoseHeading * (Math.PI / 1800.0));
            float proxy = (proxyQuarter & 3) * (float)(Math.PI * 0.5);
            Yaw = ShipClientMath.WrapAngleRadians(a - proxy);
            float phase = (float)((nowTicks % WavePhaseWrapMs) * (2.0 * Math.PI) / WavePeriodMs);
            float motion = (State != null && (State.Flags & ShipFlags.Moving) != 0) ? 1f : 0f;
            float heel = Clamp((ToHeading - FromHeading) / ShipFrame.TurnStep, -1f, 1f) * motion;
            float ease = 1f - (float)Math.Exp(-(double)(nowTicks - Updated) / EaseMs);
            Bank += (MaxBankRad * heel - Bank) * ease;
            float demand = nowTicks - Received <= RudderHoldMs ? _rudder : 0f;
            _steer += (demand - _steer) * ease;
            Updated = nowTicks;
            float roll = Bank + WaveRollRad * (float)Math.Sin(phase) * motion;
            float pitch = WavePitchRad * (float)Math.Cos(phase) * motion;
            float heave = WaveHeaveTiles * (float)Math.Sin(2.0 * phase) * motion;
            float dx = PoseX - (rootX + 0.5f);
            float dy = PoseY - (rootY + 0.5f);
            ShiftPxX = (int)Math.Round(tileHalfWidthPx * (dx - dy), MidpointRounding.ToEven);
            ShiftPxY = (int)Math.Round(tileHalfHeightPx * (dx + dy), MidpointRounding.ToEven);
            return new ShipPoseSample(
                PoseX,
                PoseY,
                PoseHeading,
                Yaw,
                (float)(Yaw * (180.0 / Math.PI)),
                Bank,
                roll,
                pitch,
                heave,
                SteeringStep,
                ShiftPxX,
                ShiftPxY);
        }

        public bool IsExpired(uint nowTicks) => nowTicks - Received > ExpireMs;
    }

    public static class ShipClientMath
    {
        public const uint ManualRefreshMs = 200;
        public const uint ManualChangeMs = 50;
        public const int MaxSnapshotPayloadBytes = ShipSnapshot.Header + ShipSnapshot.MaxMembers * 4;

        public static EntityFrame BuildEntityFrame(ShipSnapshot snapshot, bool isPilot, int helmX, int helmY, int helmZ)
        {
            if (snapshot == null)
            {
                return default(EntityFrame);
            }
            int stern = isPilot ? Math.Max(Math.Abs(helmX - snapshot.X), Math.Abs(helmY - snapshot.Y)) : 0;
            int z = isPilot ? helmZ : 0;
            var frame = new ShipFrame { Heading = snapshot.Heading, X = snapshot.OffsetX * 2, Y = snapshot.OffsetY * 2 };
            return new EntityFrame(snapshot.Boat, frame, snapshot.X, snapshot.Y, snapshot.Facing * 900, stern, z);
        }

        // Signed fine units from the tiller item centre, in the cardinal deck frame.
        public static void SeatOffset(int quarter, bool relief, out int x, out int y)
        {
            x = relief ? -ShipFrame.SeatSide : ShipFrame.SeatSide;
            y = ShipFrame.SeatAft;
            for (int i = 0; i < (quarter & 3); i++)
            {
                int oldX = x;
                x = -y;
                y = oldX;
            }
            if ((quarter & 3) == 0) x -= 22;
        }

        public static void ToDeckLocal(int rootX, int rootY, int proxyQuarter, ref float x, ref float y)
        {
            float dx = x - rootX;
            float dy = y - rootY;
            switch (proxyQuarter & 3)
            {
                case 1: x = dy; y = -dx; break;
                case 2: x = -dx; y = -dy; break;
                case 3: x = -dy; y = dx; break;
                default: x = dx; y = dy; break;
            }
        }

        public static float WrapAngleRadians(float radians)
        {
            if (radians > -(float)Math.PI && radians <= (float)Math.PI)
            {
                return radians;
            }
            double angle = Math.IEEERemainder(radians, Math.PI * 2.0);
            if (angle <= -Math.PI)
            {
                angle += Math.PI * 2.0;
            }
            else if (angle > Math.PI)
            {
                angle -= Math.PI * 2.0;
            }
            return (float)angle;
        }

        public static bool TryBuildControl(
            int forward,
            int rudder,
            int aim,
            uint nowTicks,
            ref Helm lastOp,
            ref int lastValue,
            ref uint lastInputTicks,
            out Helm op,
            out int value)
        {
            bool neutral = aim < 0 && forward == 0 && rudder == 0;
            op = aim >= 0 ? Helm.Aim : Helm.Manual;
            value = aim >= 0 ? aim : (forward + 1) * 3 + rudder + 1;
            if (neutral && lastOp != Helm.Manual && lastOp != Helm.Aim)
            {
                return false;
            }
            // Never debounce a key transition. A short tap can be the only
            // brake or rudder command before the player releases the key.
            uint interval = value == lastValue ? ManualRefreshMs : op == Helm.Aim ? ManualChangeMs : 0;
            if (op == lastOp && nowTicks - lastInputTicks < interval)
            {
                return false;
            }
            lastInputTicks = nowTicks;
            lastOp = neutral ? Helm.Stop : op;
            lastValue = value;
            return true;
        }

        public static int AimHeadingFromMapDelta(double mapDx, double mapDy) =>
            ShipFrame.Wrap((int)Math.Round(Math.Atan2(mapDx, -mapDy) * 1800.0 / Math.PI));

        public static float HeadingToCompassAngle(float headingTenths) =>
            -(float)(headingTenths * (Math.PI / 1800.0));

        public static bool TryGetStandardCompassAngle(ushort helmGraphic, out float radians)
        {
            switch (helmGraphic)
            {
                case 0x3E4E: radians = 0f; return true;
                case 0x3E55: radians = -(float)(Math.PI * 0.5); return true;
                case 0x3E4B: radians = (float)Math.PI; return true;
                case 0x3E50: radians = (float)(Math.PI * 0.5); return true;
                default: radians = 0f; return false;
            }
        }

        public static bool IsHelmGraphic(ushort graphic) =>
            graphic == 0x3E4B || graphic == 0x3E4E || graphic == 0x3E50 || graphic == 0x3E55;

        public static bool IsRudderGraphic(ushort graphic) =>
            graphic == 0x3EBC || graphic == 0x3E63 || graphic == 0x3EC4 || graphic == 0x3E76;

        public static ShipSnapshot TryDecodeSnapshot(byte[] payload) =>
            payload != null && payload.Length <= MaxSnapshotPayloadBytes ? ShipSnapshot.Decode(payload) : null;
    }
}
