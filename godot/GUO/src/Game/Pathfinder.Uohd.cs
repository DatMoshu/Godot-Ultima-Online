// SPDX-License-Identifier: BSD-2-Clause

using GUO.Configuration;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Movement;
using GUO.Network;
using Uohd.Movement;
using Uohd.WorldModels;

namespace GUO.Game
{
    /// <summary>
    ///     PORT DEVIATION (GUO): how the player walks on a UOHD connection (ADR-0062). Tile walkability
    ///     there is the shared client solver's (Uohd.Movement.ClientSurfaceSolver and TileMovementSolver
    ///     over ClientColumnSource): the shard's exact spell-field ids, sub-tile sweeps
    ///     (Uohd.WorldModels.SubTileWalker) and swimming.
    /// </summary>
    /// <remarks>
    ///     Every other shard keeps ClassicUO's CreateItemList, CalculateMinMaxZ, CalculateNewZ and CanWalk
    ///     in Pathfinder.cs, which reach this file through one line each. The A* search is shared.
    /// </remarks>
    internal sealed partial class Pathfinder
    {
        internal const int MaxStepHeight = 2;

        // One per pathfinder: the client solver's column buffers, reused between steps (at most
        // ClientSurfaceWorkspace's retention limit of records stay allocated).
        private readonly ClientSurfaceWorkspace _scratch = new ClientSurfaceWorkspace();

        // The tile a fine step lands on while it is checked. Impassable items there with a footprint
        // (Shapes) or a 3D walk volume don't block the tile: the step has been swept against them with
        // the body's radius, and the crossing is exact.
        private FineTarget _fineTarget;

        // Ordinary sessions never reach the solver or load its collision resources
        // (ClientFootprintSource.Ensure).
        private static bool UsesUohdRules => NetClient.Socket?.PacketsTable?.UsesUohdProtocol == true;

        public void SetFineTarget(int x, int y)
        {
            ClientFootprintSource.Ensure();
            _fineTarget = new FineTarget(x, y);
        }

        public void ClearFineTarget()
        {
            _fineTarget = FineTarget.None;
        }

        private ClientColumnSource Columns()
        {
            PlayerMobile player = _world.Player;
            bool gm = player != null && player.Graphic == 0x03DB;

            return new ClientColumnSource(_world, player != null && (player.IsDead || gm), gm);
        }

        /// <summary>
        ///     Whether a fine step of (dx, dy) units from (x, y, z) at (subX, subY) is allowed for a body
        ///     of `radius` cells at every point it passes, as the server checks it.
        /// </summary>
        public bool CanSweepFine(int x, int y, int z, int subX, int subY, int dx, int dy, int radius)
        {
            ClientFootprintSource.Ensure();
            ClientColumnSource columns = Columns();
            ClientFootprintSource footprints = default;

            return SubTileWalker.CanSweepFine(ref columns, ref footprints,
                new FineBody(x, y, z, (sbyte)subX, (sbyte)subY, radius, CanSwimFrom(x, y, z)), dx, dy);
        }

        /// <summary>
        ///     Whether the player swims from (x, y, z): an alive, unmounted, non-flying human that isn't
        ///     steering a boat, on an exact wet support plane (Uohd.Movement.WaterSupport). Always false
        ///     on an ordinary shard, which has no swimming.
        /// </summary>
        public bool CanSwimFrom(int x, int y, int z)
        {
            PlayerMobile player = _world.Player;

            if (player == null || _world.Map == null || !UsesUohdRules)
            {
                return false;
            }

            var capabilities = new SwimCapabilities(nativeSwimming: false, isPlayer: true, alive: !player.IsDead,
                isHuman: player.IsHuman, mounted: player.IsMounted, flying: player.IsFlying,
                drivingBoat: player.IsDrivingBoat, clientAnimEligible: true);

            if (!WaterSupport.Resolve(capabilities, true, false).PlayerSwimming)
            {
                return false;
            }

            var columns = new ClientColumnSource(_world);

            return WaterSupport.IsWetSupportAt(ref columns, x, y, z);
        }

        // The player's walk as the shared client profile sees it: upstream's step states (dead or
        // GM, flying gargoyle, sea horse), mobile blocking and the house editor's floor and bounds.
        // MoveProfile.ClientStock is ClassicUO's rule set in the solver's terms; only the walk
        // comparison (Pathfinder.Compare.cs) asks for it.
        private WalkerCapabilities Capabilities(bool swimming, MoveProfile rules = MoveProfile.ClientPrediction)
        {
            PlayerMobile player = _world.Player;
            Profile profile = ProfileManager.CurrentProfile;
            bool gm = player.Graphic == 0x03DB;
            bool deadOrGm = player.IsDead || gm;
            Item mount = player.FindItemByLayer(Layer.Mount);
            bool ignoreCharacters = profile.IgnoreStaminaCheck || deadOrGm || player.IgnoreCharacters ||
                !(player.Stamina < player.StaminaMax && _world.Map.Index == 0);
            ClientHouseBounds house = default;
            HouseCustomizationManager editor = _world.CustomHouseManager;

            if (editor != null)
            {
                // Upstream's rectangle takes EndPos as its size (Rectangle(x, y, w, h)).
                house = new ClientHouseBounds(editor.StartPos.X, editor.StartPos.Y,
                    editor.StartPos.X + editor.EndPos.X, editor.StartPos.Y + editor.EndPos.Y, player.Z);
            }

            return new WalkerCapabilities(
                rules,
                stepHeight: MaxStepHeight,
                personHeight: Constants.DEFAULT_BLOCK_HEIGHT,
                swimState: new SwimState(swimming, swimming, swimming, swimming),
                ignoreSpellFields: true,
                // Upstream passes spell fields on every facet; the UOHD servers only outside Felucca.
                inFelucca: rules == MoveProfile.ClientPrediction && _world.Map.Index == 0,
                checkMobiles: !ignoreCharacters,
                isFlying: !deadOrGm && player.IsGargoyle && player.IsFlying,
                isDeadOrGhost: deadOrGm,
                onSeaHorse: mount != null && mount.Graphic == 0x3EB3,
                smoothDoors: profile.SmoothDoors,
                house: house);
        }

        private MoveRequest Request(int startX, int startY, int startZ, int direction, bool exactCrossing, FineTarget target) =>
            new MoveRequest(startX, startY, startZ, direction, exactCrossing, target, _scratch);

        private bool CalculateNewZUohd(int x, int y, ref sbyte z, int direction, MoveProfile rules = MoveProfile.ClientPrediction)
        {
            int reverse = (direction & 7) ^ 4;
            int sx = x, sy = y;
            GetNewXY((byte)reverse, ref sx, ref sy);
            ClientColumnSource columns = Columns();
            ClientFootprintSource footprints = default;
            FineTarget target = _fineTarget.Valid && _fineTarget.X == x && _fineTarget.Y == y ? _fineTarget : FineTarget.None;
            MoveEvalResult result = ClientSurfaceSolver.EvaluateStep(ref columns, ref footprints,
                Request(sx, sy, z, direction, false, target), Capabilities(CanSwimFrom(sx, sy, z), rules));

            if (!result.Success)
            {
                return false;
            }

            z = (sbyte)result.StandingZ;

            return true;
        }

        // A tile step in `direction` from (x, y, z). A diagonal needs both sides clear; when it isn't,
        // or is blocked, the step slides to a clear neighbouring direction (upstream's rule), except
        // while a fine step crosses a tile edge: that crossing is exact.
        private bool CanWalkUohd(ref Direction direction, ref int x, ref int y, ref sbyte z, MoveProfile rules = MoveProfile.ClientPrediction)
        {
            ClientColumnSource columns = Columns();
            ClientFootprintSource footprints = default;
            bool exact = _fineTarget.Valid;
            MoveEvalResult result = TileMovementSolver.CheckMovement(ref columns, ref footprints,
                Request(x, y, z, (int)direction, exact, _fineTarget), Capabilities(CanSwimFrom(x, y, z), rules));

            if (!result.Success)
            {
                return false;
            }

            x = result.DestX;
            y = result.DestY;
            z = (sbyte)result.StandingZ;
            direction = (Direction)result.Direction;

            return true;
        }
    }
}
