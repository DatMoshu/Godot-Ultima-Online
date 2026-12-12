// SPDX-License-Identifier: BSD-2-Clause

using GUO.Network;

namespace GUO.Game.Data;

internal static class UohdMovement
{
    public const byte UnitsPerTile = 22;
    public const byte HalfTile = UnitsPerTile / 2;
    public const string OptionsSection = "UOHD compatibility";
    public const string PreferenceLabel = "Prefer sub-tile walking (next login)";

    public static string ShardStatus(NetClient socket)
    {
        if (!socket.IsConnected) return "Current shard: disconnected";
        if (!socket.PacketsTable.UsesUohdProtocol) return "Current shard: standard, whole tiles only";
        return socket.ServerAllowsSubTileMovement
            ? "Current shard: UOHD, sub-tile walking allowed"
            : "Current shard: UOHD, whole tiles only";
    }

    public static byte StepSize(bool subTileMovement, bool wholeTile) =>
        subTileMovement && !wholeTile ? HalfTile : UnitsPerTile;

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
