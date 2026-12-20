// SPDX-License-Identifier: BSD-2-Clause

using GUO.Network;

namespace GUO.Game.Data;

internal static class UohdMovement
{
    // The shared UltimateProtocol grid (Uohd.Movement.FineGrid). GUO keeps its 11-unit input step.
    public const byte UnitsPerTile = (byte)Uohd.Movement.FineGrid.UnitsPerTile;
    public const byte HalfTile = Uohd.Movement.FineGrid.HalfTile;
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
        sbyte next = Uohd.Movement.FineGrid.AdvanceAxis(subPosition, delta, out int tileDelta);
        tile += tileDelta;
        return next;
    }

    public static byte FineDirection(Direction direction) => Uohd.Movement.FineDirection.FromLegacy((byte)direction);
}
