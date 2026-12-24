// SPDX-License-Identifier: BSD-2-Clause
// Client-side planning for authoritative mobile updates. Edit UltimateProtocol/shared/movement.
using System;

namespace Uohd.Movement
{
    public readonly struct RemotePose
    {
        public readonly int X, Y;
        public readonly sbyte Z, SubX, SubY;
        public readonly byte Facing;

        public RemotePose(int x, int y, sbyte z, sbyte subX, sbyte subY, byte facing)
        {
            X = x;
            Y = y;
            Z = z;
            SubX = subX;
            SubY = subY;
            Facing = facing;
        }

        internal RemotePose FacingToward(byte facing) => new RemotePose(X, Y, Z, SubX, SubY, facing);
    }

    // Start at the last queued destination, even if a hull update has rebased the queue.
    // A packet can turn, stride, then turn again. No allocations on the receive path.
    public readonly struct RemoteWalk
    {
        private readonly RemotePose _from, _to;
        private readonly byte _heading, _distance;
        private readonly int _strideIndex;
        public readonly int Count;
        public readonly bool Place;

        public RemoteWalk(in RemotePose from, in RemotePose to, bool incomingOnDeck)
        {
            _from = from;
            _to = to;
            int dx = (to.X - from.X) * FineGrid.UnitsPerTile + to.SubX - from.SubX;
            int dy = (to.Y - from.Y) * FineGrid.UnitsPerTile + to.SubY - from.SubY;
            _distance = (byte)Distance(dx, dy);
            bool moving = _distance != 0;
            // A matching equipment refresh must preserve a walk in progress. A changed
            // incoming pose on a turning ship places the passenger in the new deck frame.
            bool changed = moving || from.Z != to.Z || from.Facing != to.Facing;
            Place = incomingOnDeck && changed;
            _heading = moving ? (byte)((int)Math.Round(Math.Atan2(dx, -dy) * FineDirection.Count / (2 * Math.PI)) & 15)
                              : FineDirection.None;
            // A backward stride arrives with the same facing it started with.
            // Match the grid delta exactly, including truncated one-unit odd steps.
            if (moving && from.Facing == to.Facing)
            {
                var forward = FineDirection.GetDelta(to.Facing, Math.Max(Math.Abs(dx), Math.Abs(dy)));
                if (dx == -forward.X && dy == -forward.Y) _heading = to.Facing;
            }
            _strideIndex = moving && _heading != from.Facing ? 1 : 0;
            Count = 0;
            if (changed && !Place)
            {
                Count = _strideIndex;
                if (moving) Count++;
                if (_heading != to.Facing) Count++;
            }
        }

        public RemotePose this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                if (index < _strideIndex) return _from.FacingToward(_heading);
                return index == Count - 1 ? _to : _to.FacingToward(_heading);
            }
        }

        public byte DistanceAt(int index) =>
            index == _strideIndex && index < Count ? _distance : (byte)0;

        // Coalesced updates should never take longer than a full tile to catch up.
        public static int Distance(int dx, int dy) =>
            Math.Min(FineGrid.UnitsPerTile, Math.Max(Math.Abs(dx), Math.Abs(dy)));
    }
}
