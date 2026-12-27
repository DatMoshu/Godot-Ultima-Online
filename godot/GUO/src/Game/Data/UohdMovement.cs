// SPDX-License-Identifier: BSD-2-Clause

using GUO.Network;

namespace GUO.Game.Data;

internal static class UohdMovement
{
    // Match the ClassicUO manual and precision strides on the shared grid.
    public const byte UnitsPerTile = (byte)Uohd.Movement.FineGrid.UnitsPerTile;
    public const byte HalfTile = Uohd.Movement.FineGrid.HalfTile;
    /// <summary>The options page: the 3D view, and on a UOHD shard its walking.</summary>
    public static readonly string OptionsSection = Renderer.Uohd.WorldView.Offered ? "3D view" : "Walking";
    public const string JumpKeyLabel = "Space jumps (hold it and click a tile to aim)";
    public const string PreferenceLabel = "Fine steps: walk anywhere within a tile, in 16 directions";

    public const string FineStepsAllowed = "This shard allows fine steps";
    public const string WholeTilesOnly = "This shard walks tile by tile";

    public static string ShardStatus(NetClient socket) =>
        !socket.IsConnected ? "Not connected" :
        socket.PacketsTable.UsesUohdProtocol && socket.ServerAllowsSubTileMovement ? FineStepsAllowed : WholeTilesOnly;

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
