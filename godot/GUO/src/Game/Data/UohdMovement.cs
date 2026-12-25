// SPDX-License-Identifier: BSD-2-Clause

using GUO.Network;

namespace GUO.Game.Data;

internal static class UohdMovement
{
    // Match the ClassicUO manual and precision strides on the shared grid.
    public const byte UnitsPerTile = (byte)Uohd.Movement.FineGrid.UnitsPerTile;
    public const byte HalfTile = Uohd.Movement.FineGrid.HalfTile;
    public const string OptionsSection = "UOHD";
    // Where the preference lives while the UOHD page is hidden (OptionsGump.HasUohdPage).
    public const string GeneralSection = "UOHD compatibility";
    public const string GeneralLabel = "Prefer sub-tile walking on shards that allow it";
    public const string JumpKeyLabel = "Space jumps (hold it and click a tile to aim)";
    public const string PreferenceLabel = "Sub-tile movement: walk anywhere within a tile, in 16 directions (off = tile to tile)";

    public static string ShardStatus(NetClient socket)
    {
        if (!socket.IsConnected) return "Current shard: disconnected";
        if (!socket.PacketsTable.UsesUohdProtocol) return "Current shard: standard, whole tiles only";
        return socket.ServerAllowsSubTileMovement
            ? "Current shard: UOHD, sub-tile walking allowed"
            : "Current shard: UOHD, whole tiles only";
    }

    public static byte StepSize(bool subTileMovement, bool wholeTile, bool precise = false) =>
        !subTileMovement || wholeTile ? UnitsPerTile :
        precise ? Uohd.Movement.FineGrid.PreciseStep : Uohd.Movement.FineGrid.DefaultStep;

    public static sbyte AdvanceAxis(ref int tile, sbyte subPosition, int delta)
    {
        sbyte next = Uohd.Movement.FineGrid.AdvanceAxis(subPosition, delta, out int tileDelta);
        tile += tileDelta;
        return next;
    }

    public static byte FineDirection(Direction direction) => Uohd.Movement.FineDirection.FromLegacy((byte)direction);
}
