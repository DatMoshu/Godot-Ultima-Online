// SPDX-License-Identifier: BSD-2-Clause

namespace GUO.Game.Data;

internal static class UohdMovement
{
    public const byte UnitsPerTile = 22;
    public const byte HalfTile = UnitsPerTile / 2;

    public static sbyte AdvanceAxis(ref int tile, sbyte subPosition, int delta)
    {
        int next = subPosition + delta;
        if (next >= HalfTile)
        {
            ++tile;
            next -= UnitsPerTile;
        }
        else if (next < -HalfTile)
        {
            --tile;
            next += UnitsPerTile;
        }

        return (sbyte)next;
    }

    public static byte FineDirection(Direction direction) => (byte)(((byte)direction & (byte)Direction.Mask) * 2);
}
