// SPDX-License-Identifier: BSD-2-Clause

using GUO.Assets;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using Uohd.WorldModels;

namespace GUO.Game.Movement
{
    /// <summary>
    ///     The client's tiles as the shared movement code sees them (Uohd.WorldModels.IColumnSource):
    ///     a map column is the land tile and the objects linked through it (TPrevious/TNext), visited
    ///     in the engine's order. The adapter decides the native client eligibility of each object for
    ///     each pass; the shared solvers never see live engine objects.
    /// </summary>
    /// <remarks>
    ///     A value type with no per-query allocation. Every Visit walks its own cursor, so a visitor
    ///     may run nested scans of the same column. The movement scratch (ClientSurfaceWorkspace)
    ///     belongs to the caller (Pathfinder), not to this source.
    /// </remarks>
    internal struct ClientColumnSource : IColumnSource
    {
        private readonly World _world;
        private readonly bool _deadOrGm, _gm, _houseEditing;

        public ClientColumnSource(World world, bool deadOrGm = false, bool gm = false)
        {
            _world = world;
            _deadOrGm = deadOrGm;
            _gm = gm;
            _houseEditing = world?.CustomHouseManager != null;
        }

        // Land graphics the client and the servers never stand on (no-draw and void tiles).
        internal static bool IsIgnoredLand(int graphic) =>
            graphic == 2 || graphic == 0x01DB || graphic >= 0x01AE && graphic <= 0x01B5;

        private GameObject First(int x, int y)
        {
            GameObject obj = _world?.Map?.GetTile(x, y, false);

            while (obj?.TPrevious != null)
            {
                obj = obj.TPrevious;
            }

            return obj;
        }

        public bool TryGetColumn(int x, int y, out TileColumn column)
        {
            column = default;
            GameObject first = First(x, y);

            if (first == null)
            {
                return false;
            }

            for (GameObject obj = first; obj != null; obj = obj.TNext)
            {
                if (obj is Land land)
                {
                    column = FromLand(x, y, land);

                    return true;
                }
            }

            // A loaded column without a land tile is still available.
            column = new TileColumn(x, y);

            return true;
        }

        internal static TileColumn FromLand(int x, int y, Land land)
        {
            ref LandTiles data = ref land.TileData;
            LandFlags flags = LandFlags.Available | LandFlags.HasLand;

            if (IsIgnoredLand(land.Graphic))
            {
                flags |= LandFlags.Ignored;
            }

            if (land.IsStretched)
            {
                flags |= LandFlags.Stretched;
            }

            if (data.IsImpassable)
            {
                flags |= LandFlags.Impassable;
            }

            if (data.IsWet)
            {
                flags |= LandFlags.Wet;
            }

            if (data.IsNoDiagonal)
            {
                flags |= LandFlags.NoDiagonal;
            }

            int raw = land.Z;
            int right = land.YOffsets.Right >> 2, bottom = land.YOffsets.Bottom >> 2, left = land.YOffsets.Left >> 2;
            int top = System.Math.Max(System.Math.Max(raw, right), System.Math.Max(bottom, left));

            return new TileColumn(x, y, flags, land.Graphic, raw, land.MinZ, land.AverageZ, top, right, bottom, left);
        }

        /// <summary>A placed object for the shared placement rules: its tile, base Z, graphic and tiledata flags.</summary>
        internal static PlacedTile Place(GameObject obj) => Place(obj, obj.Graphic);

        internal static PlacedTile Place(GameObject obj, ushort graphic)
        {
            TileItemFlags flags = TileItemFlags.None;
            StaticTiles[] table = Client.Game.UO.FileManager.TileData.StaticData;

            if (graphic < table.Length)
            {
                ref StaticTiles data = ref table[graphic];
                flags = StaticFlags(ref data);
            }

            return new PlacedTile(obj.X, obj.Y, obj.Z, graphic, flags);
        }

        /// <summary>The static or multi component a placement rule found (first in engine order), or null.</summary>
        internal static GameObject FindPlaced(World world, in PlacedTile tile)
        {
            GameObject obj = world?.Map?.GetTile(tile.X, tile.Y, false);

            while (obj?.TPrevious != null)
            {
                obj = obj.TPrevious;
            }

            for (; obj != null; obj = obj.TNext)
            {
                if (!obj.IsDestroyed && obj is Static or Multi && obj.Z == tile.Z && obj.Graphic == tile.Graphic)
                {
                    return obj;
                }
            }

            return null;
        }

        public void Visit<TVisitor>(in TileColumn column, ColumnPass pass, ref TVisitor visitor)
            where TVisitor : struct, ITileVisitor
        {
            for (GameObject obj = First(column.X, column.Y); obj != null; obj = obj.TNext)
            {
                if (obj is Land || obj is GameEffect || obj.IsDestroyed)
                {
                    continue;
                }

                if (obj is Mobile mobile)
                {
                    if (pass != ColumnPass.MobileBlocking && pass != ColumnPass.WetLanding)
                    {
                        continue;
                    }

                    TileItemFlags mobileFlags = mobile.IsDead || mobile.IgnoreCharacters
                        ? TileItemFlags.IgnoreMobile : TileItemFlags.None;

                    if (!visitor.Visit(new TileItemSample(TileItemKind.Mobile, mobile.Graphic, mobile.Z,
                        Constants.DEFAULT_CHARACTER_HEIGHT, mobileFlags, serial: mobile.Serial)))
                    {
                        return;
                    }

                    continue;
                }

                if (pass == ColumnPass.MobileBlocking)
                {
                    continue;
                }

                if (!TrySample(obj, pass, out TileItemSample sample))
                {
                    continue;
                }

                if (!visitor.Visit(sample))
                {
                    return;
                }
            }
        }

        private bool TrySample(GameObject obj, ColumnPass pass, out TileItemSample sample)
        {
            sample = default;
            TileItemKind kind;
            TileItemFlags flags = TileItemFlags.None;
            ushort graphic = obj.Graphic;
            sbyte subX = 0, subY = 0;
            uint serial = 0;
            ushort hue = obj.Hue;

            switch (obj)
            {
                case Item item:
                    serial = item.Serial;
                    subX = item.SubX;
                    subY = item.SubY;

                    if (item.IsMulti)
                    {
                        // The native client's path list treats a multi's own item (its root) as part
                        // of the structure, by its multi graphic. Every other pass sees a dynamic
                        // multi owner (an item, at its sub-position): water support ignores it, as the
                        // servers do, and masonry placement only joins statics and multi components.
                        graphic = item.MultiGraphic;
                        bool structure = pass == ColumnPass.Support || pass == ColumnPass.Clearance;
                        kind = structure ? TileItemKind.Multi : TileItemKind.Item;
                        flags |= TileItemFlags.Visible;

                        if (!structure)
                        {
                            flags |= TileItemFlags.MultiRoot;
                        }
                    }
                    else
                    {
                        kind = TileItemKind.Item;
                        flags |= TileItemFlags.Visible;

                        if (item.ItemData.IsInternal)
                        {
                            break;
                        }

                        // Dead players and GMs walk through doors, light items and (GMs) unlocked ones.
                        if (_deadOrGm && (item.ItemData.IsDoor || item.ItemData.Weight <= 0x5A || _gm && !item.IsLocked))
                        {
                            flags |= TileItemFlags.PassableDoor;
                        }
                    }

                    break;

                case Multi multi:
                    kind = TileItemKind.Multi;

                    // The native path list skips the house being edited and house previews; other
                    // passes (collision, water, placement) see them.
                    if (pass == ColumnPass.Support && (_houseEditing && multi.IsCustom &&
                        (multi.State & CUSTOM_HOUSE_MULTI_OBJECT_FLAGS.CHMOF_GENERIC_INTERNAL) == 0 || multi.IsHousePreview))
                    {
                        flags |= TileItemFlags.Ignored;
                    }

                    if ((multi.State & CUSTOM_HOUSE_MULTI_OBJECT_FLAGS.CHMOF_IGNORE_IN_RENDER) != 0)
                    {
                        flags |= TileItemFlags.PassableDoor;
                    }

                    break;

                default:
                    kind = TileItemKind.Static;

                    break;
            }

            StaticTiles[] table = Client.Game.UO.FileManager.TileData.StaticData;

            if (graphic >= table.Length)
            {
                sample = new TileItemSample(kind, graphic, obj.Z, 0, flags | TileItemFlags.OutOfRange, subX, subY, hue, serial);

                return true;
            }

            ref StaticTiles data = ref table[graphic];
            flags |= StaticFlags(ref data);
            sample = new TileItemSample(kind, graphic, obj.Z, data.Height, flags, subX, subY, hue, serial);

            return true;
        }

        internal static TileItemFlags StaticFlags(ref StaticTiles data)
        {
            TileItemFlags flags = TileItemFlags.None;

            if (data.IsSurface)
            {
                flags |= TileItemFlags.Surface;
            }

            if (data.IsImpassable)
            {
                flags |= TileItemFlags.Impassable;
            }

            if (data.IsBridge)
            {
                flags |= TileItemFlags.Bridge;
            }

            if (data.IsWet)
            {
                flags |= TileItemFlags.Wet;
            }

            if (data.IsWall)
            {
                flags |= TileItemFlags.Wall;
            }

            if (data.IsDoor)
            {
                flags |= TileItemFlags.Door;
            }

            if (data.IsNoDiagonal)
            {
                flags |= TileItemFlags.NoDiagonal;
            }

            if (data.IsRoof)
            {
                flags |= TileItemFlags.Roof;
            }

            if (data.IsFoliage)
            {
                flags |= TileItemFlags.Foliage;
            }

            if (data.IsWindow)
            {
                flags |= TileItemFlags.Window;
            }

            return flags;
        }
    }
}
