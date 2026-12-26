// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using GUO.Configuration;
using GUO.Renderer.Uohd;
using Uohd.WorldModels;

namespace GUO.Game.GameObjects
{
    internal enum BedPoseKind { None, Sitting, Lying }

    internal partial class Mobile
    {
        private GameObject _lyingBed;
        private GameObject _sittingBed;
        private bool _bedDescriptor;
        private uint _bedSerial;
        private ushort _descriptorGraphic, _descriptorX, _descriptorY;
        private sbyte _descriptorZ, _descriptorSubX, _descriptorSubY;
        private Map.Map _descriptorMap;
        private ushort _lyingX, _lyingY;
        private sbyte _lyingSubX, _lyingSubY, _lyingZ;
        private ushort _bedX, _bedY, _bedGraphic;
        private sbyte _bedZ, _bedSubX, _bedSubY;
        private Map.Map _bedMap;
        private float _bedCenterX, _bedCenterY;
        // Where the lying clip's origin goes: on the line of the clicked half of the bed.
        private float _lieAnchorX, _lieAnchorY;
        // The bed component whose top is the mattress (FindMattressSource).
        private GameObject _mattressSource;
        private int _bedPoseVersion;
        private bool _bedSampleValid;
        private (uint Tick, int Structure, ushort X, ushort Y, sbyte Z, sbyte SubTileX, sbyte SubTileY,
            int Steps, bool Enabled, Map.Map Map, int Version, byte Facing) _bedSampleKey;
        private BedPoseKind _bedSampleKind;
        private byte _bedSampleFacing;
        private Vector3 _bedSampleOffset;

        // Bed poses are visual only: movement and collision remain server authoritative.
        // East-oriented pieces run along X; south-oriented pieces run along Y.
        internal static bool TryGetBedAxis(ushort graphic, out bool alongX) =>
            Uohd.BedPose.BedDefinition.TryGetAxis(graphic, out alongX);

        internal bool FindReachableBedPiece(GameObject bed, out GameObject reachable)
        {
            reachable = null;
            if (!BedPoseEnabled || bed is not (Item or Static or Multi) || bed.IsDestroyed || !TryGetBedAxis(bed.Graphic, out _))
                return false;

            if (Uohd.BedPose.BedDefinition.InReach(X, Y, Z, SubTileX, SubTileY, bed.X, bed.Y, bed.Z, bed.GroundSubX, bed.GroundSubY))
            {
                reachable = bed;
                return true;
            }

            GameObject closest = null;
            int closestDist = int.MaxValue;
            foreach (GameObject piece in BedPieces(World?.Map, bed))
            {
                if (!Uohd.BedPose.BedDefinition.InReach(X, Y, Z, SubTileX, SubTileY, piece.X, piece.Y, piece.Z, piece.GroundSubX, piece.GroundSubY))
                    continue;
                int dist = Math.Abs((X - piece.X) * 22 + SubTileX - piece.GroundSubX) +
                           Math.Abs((Y - piece.Y) * 22 + SubTileY - piece.GroundSubY);
                if (dist < closestDist)
                {
                    closestDist = dist;
                    closest = piece;
                }
            }

            reachable = closest;
            return closest != null;
        }

        internal void ClearBedPose() { _lyingBed = null; _sittingBed = null; _bedDescriptor = false; _bedPoseVersion++; }

        internal void SetBedPoseDescriptor(uint serial, ushort graphic, ushort x, ushort y, sbyte z, sbyte subX, sbyte subY)
        {
            _bedPoseVersion++;
            _lyingBed = _sittingBed = null;
            _bedDescriptor = true;
            _bedSerial = serial; _descriptorGraphic = graphic; _descriptorX = x; _descriptorY = y;
            _descriptorZ = z; _descriptorSubX = subX; _descriptorSubY = subY; _descriptorMap = World?.Map;
        }

        private void ResolveBedPose()
        {
            if (!_bedDescriptor || _lyingBed != null || _descriptorMap == null) return;
            if (World?.Map != _descriptorMap) { ClearBedPose(); return; }
            for (GameObject bed = _descriptorMap.GetTile(_descriptorX, _descriptorY, false); bed != null; bed = bed.TNext)
            {
                if (bed.Graphic != _descriptorGraphic || bed.Z != _descriptorZ ||
                    bed.GroundSubX != _descriptorSubX || bed.GroundSubY != _descriptorSubY) continue;
                if (_bedSerial != 0 ? !(bed is Item item && item.Serial == _bedSerial) : !(bed is Static || bed is Multi)) continue;
                ApplyBedPose(bed);
                break;
            }
        }

        private void ApplyBedPose(GameObject bed)
        {
            if (bed == null || bed.IsDestroyed || !TryGetBedAxis(bed.Graphic, out _)) return;
            _bedPoseVersion++;
            _lyingBed = bed;
            _lyingX = X; _lyingY = Y; _lyingZ = Z;
            _lyingSubX = SubTileX; _lyingSubY = SubTileY;
            _bedX = bed.X; _bedY = bed.Y; _bedZ = bed.Z; _bedGraphic = bed.Graphic;
            _bedSubX = bed.GroundSubX; _bedSubY = bed.GroundSubY; _bedMap = World?.Map;
            FindBedCenter(bed, out _bedCenterX, out _bedCenterY);
            FindLieAnchor(bed.Graphic, bed.X + bed.GroundSubX / 22f, bed.Y + bed.GroundSubY / 22f,
                _bedCenterX, _bedCenterY, out _lieAnchorX, out _lieAnchorY);
            _mattressSource = FindMattressSource(bed);
        }

        // A foot component of the same bed, whose top is mattress and footboard rather than
        // pillows; the bed's own component otherwise.
        private GameObject FindMattressSource(GameObject bed)
        {
            if (Uohd.BedPose.BedDefinition.IsFootPiece(bed.Graphic)) return bed;
            foreach (GameObject piece in BedPieces(_bedMap, bed))
            {
                if (Uohd.BedPose.BedDefinition.IsFootPiece(piece.Graphic)) return piece;
            }
            return bed;
        }

        // The lying clip lies on a surface at its origin's height: raise it to the mattress, in
        // UO Z above the bed's base. The mattress is the bed's as drawn now (its 3D model's, about
        // 3 Z above its sprite's), so it is read every time, not when the figure lay down: the 2:1
        // and perspective views draw the model wherever the classic view draws the sprite, and a
        // model's page may arrive after the click. Kept from the click, a figure that lay down in
        // the classic view sank under the model's blanket in the others.
        private WorldView.MattressBounds Mattress()
        {
            GameObject source = _mattressSource is { IsDestroyed: false } ? _mattressSource : _lyingBed;
            TryGetBedAxis(source.Graphic, out bool alongX);
            return WorldView.MattressFor(source, alongX);
        }

        // Fine units from the bed's center toward its foot where the lying clip's origin goes.
        // The clip reaches farther behind its origin than in front. Center its
        // fitted length over the pillow and blanket, leaving room for the board.
        internal const int LieAnchorTowardFoot = 11;

        // A bed is lain on along its length. Across it, a one-tile bed has one line, through its
        // center; a two-tile-wide bed has two, one through each half (each row of components).
        // The line is the one through the given component, so every component of the same
        // half resolves to the same place.
        internal static void FindLieAnchor(ushort graphic, float pieceX, float pieceY, float centerX, float centerY,
            out float anchorX, out float anchorY)
        {
            TryGetBedAxis(graphic, out bool alongX);
            // Every bed's foot is toward +X (east-oriented) or +Y (south-oriented).
            anchorX = alongX ? centerX + LieAnchorTowardFoot / 22f : pieceX;
            anchorY = alongX ? pieceY : centerY + LieAnchorTowardFoot / 22f;
        }

        // Every component of the bed `bed` belongs to: bed pieces within two tiles of its center,
        // at its height, along its axis and resolving to the same center.
        internal static IEnumerable<GameObject> BedPieces(Map.Map map, GameObject bed)
        {
            if (map == null || bed == null || !TryGetBedAxis(bed.Graphic, out bool alongX)) yield break;
            FindBedCenter(bed, out float cx, out float cy);
            for (int tx = Math.Max(0, (int)MathF.Floor(cx) - 2); tx <= (int)MathF.Ceiling(cx) + 2; tx++)
            for (int ty = Math.Max(0, (int)MathF.Floor(cy) - 2); ty <= (int)MathF.Ceiling(cy) + 2; ty++)
            for (GameObject piece = map.GetTile(tx, ty, false); piece != null; piece = piece.TNext)
            {
                if (piece is not (Item or Static or Multi) || piece.IsDestroyed || Math.Abs(piece.Z - bed.Z) > 1 ||
                    !TryGetBedAxis(piece.Graphic, out bool pieceAlongX) || pieceAlongX != alongX) continue;
                FindBedCenter(piece, out float px, out float py);
                if (FurniturePlacement.SameBed(cx, cy, bed.Z, px, py, piece.Z)) yield return piece;
            }
        }

        private static void FindBedCenter(GameObject bed, out float centerX, out float centerY)
        {
            Uohd.BedPose.BedDefinition.CenterOffset(bed.Graphic, out int fineX, out int fineY);
            FurniturePlacement.BedCenter(bed.X, bed.Y, bed.GroundSubX, bed.GroundSubY, fineX, fineY, out centerX, out centerY);
        }

        internal bool BedPoseEnabled => ProfileManager.CurrentProfile is { UohdMobileModels: true } profile &&
            WorldView.Mode(profile) != WorldProjection.Original && IsHuman && !IsDead && !IsMounted && !IsFlying;

        internal BedPoseKind BedPose => GetBedPose(out _, out _);
        internal byte BedPoseFacing { get { GetBedPose(out byte facing, out _); return facing; } }
        // Visual displacement from the authoritative mobile position: X/Y in tiles, Z in UO height units.
        internal Vector3 BedPoseOffset { get { GetBedPose(out _, out Vector3 offset); return offset; } }
        internal GameObject SittingBed => _sittingBed;
        internal GameObject LyingBed => _lyingBed;

        // Whether the body is at least half a tile (11 fine units) clear of every bed near it.
        internal bool IsClearOfBeds()
        {
            var map = World?.Map;
            if (map == null) return true;
            for (int x = Math.Max(0, X - 1); x <= X + 1; x++)
            for (int y = Math.Max(0, Y - 1); y <= Y + 1; y++)
            for (GameObject bed = map.GetTile(x, y, false); bed != null; bed = bed.TNext)
            {
                if (!(bed is Item || bed is Static || bed is Multi) || bed.IsDestroyed ||
                    Math.Abs(Z - bed.Z) > 4 || !TryGetBedAxis(bed.Graphic, out _)) continue;
                if (IsWithinOfBed(bed.Graphic, (X - bed.X) * 22 + SubTileX - bed.GroundSubX, (Y - bed.Y) * 22 + SubTileY - bed.GroundSubY, HalfTileClearance))
                    return false;
            }
            return true;
        }

        // Clear means no bed cell within 10.5 fine units of the body's center: 11 or more.
        internal const int HalfTileClearance = 10;

        internal static bool IsWithinOfBed(ushort graphic, int dx, int dy, int radius)
        {
            Movement.ClientFootprintSource.EnsureShapes();
            return Uohd.World.Shapes.ItemOverlap(graphic, dx, dy, radius, false) != 0;
        }

        // The seated clip's seat is about 0.42 m (3.4 UO Z) above its origin, with the feet on it.
        internal const float SeatAboveOrigin = FurniturePlacement.SeatAboveOrigin;

        // Collision clearance of a body pressed against an obstacle, plus one ordinary fine step:
        // a body this close would collide on its next step toward the bed.
        private const int BedContactRadius = Uohd.World.Shapes.BodyRadius + Uohd.Movement.FineGrid.DefaultStep;

        // Whether a body at fine offset (dx, dy) from a bed component's tile center is within
        // one fine step of touching it: its collision footprint, or the whole tile without one.
        internal static bool IsPressedAgainstBed(ushort graphic, int dx, int dy)
        {
            return IsWithinOfBed(graphic, dx, dy, BedContactRadius);
        }

        private BedPoseKind GetBedPose(out byte facing, out Vector3 offset)
        {
            // Drawing asks for kind, facing and anchor several times. Read the nearby tiles
            // once per tick, while still noticing movement, option and world changes immediately.
            var key = (Time.Ticks, StructureRevision, X, Y, Z, SubTileX, SubTileY, Steps.Count,
                BedPoseEnabled, World?.Map, _bedPoseVersion, FineFacing);
            if (!_bedSampleValid || key != _bedSampleKey)
            {
                _bedSampleKind = ComputeBedPose(out _bedSampleFacing, out _bedSampleOffset);
                _bedSampleKey = key;
                _bedSampleValid = true;
            }
            facing = _bedSampleFacing;
            offset = _bedSampleOffset;
            return _bedSampleKind;
        }

        private BedPoseKind ComputeBedPose(out byte facing, out Vector3 offset)
        {
            facing = FineFacing;
            offset = Vector3.Zero;
            if (!BedPoseEnabled) return BedPoseKind.None;
            ResolveBedPose();
            if (_lyingBed != null)
            {
                if (_lyingBed.IsDestroyed || World?.Map != _bedMap || _lyingBed.X != _bedX ||
                    _lyingBed.Y != _bedY || _lyingBed.Z != _bedZ || _lyingBed.Graphic != _bedGraphic ||
                    _lyingBed.GroundSubX != _bedSubX || _lyingBed.GroundSubY != _bedSubY ||
                    // The server clears a pose when its mobile moves; the player's own predicted
                    // steps clear it at once rather than a round trip later.
                    (ReferenceEquals(this, World?.Player) &&
                    (X != _lyingX || Y != _lyingY || Z != _lyingZ ||
                    SubTileX != _lyingSubX || SubTileY != _lyingSubY || Steps.Count != 0)) ||
                    !TryGetBedAxis(_lyingBed.Graphic, out bool alongX))
                {
                    _lyingBed = null;
                    // Don't resolve the server's descriptor again for a player who walked off.
                    if (ReferenceEquals(this, World?.Player)) _bedDescriptor = false;
                }
                else
                {
                    // The lying clip faces its origin toward the bed's foot and lies back
                    // along the bed, head toward the pillow (FindLieAnchor).
                    facing = (byte)(alongX ? 4 : 8);
                    var mattress = Mattress();
                    // The four-poster's pillow centres sit inside their tile centres.
                    // Preserve the clicked half and move only across the mattress.
                    float inset = mattress.PillowInset / 22f;
                    float ax = alongX ? _lieAnchorX : _lieAnchorX + Math.Sign(_bedCenterX - _lieAnchorX) * inset;
                    float ay = alongX ? _lieAnchorY + Math.Sign(_bedCenterY - _lieAnchorY) * inset : _lieAnchorY;
                    offset = new Vector3(ax - X - SubTileX / 22f, ay - Y - SubTileY / 22f, _lyingBed.Z - Z + mattress.MattressHeight) + mattress.VisualOffset;
                    return BedPoseKind.Lying;
                }
            }

            // Sit on a long side or at the foot when the body is pressed against the bed (the
            // next ordinary fine step toward it would collide) and faces it. Walking up to a bed
            // leaves the body anywhere within one fine step of contact; walking past one does not
            // face it. Every bed component contributes its own segment of edge.
            var map = World?.Map;
            if (map == null) { _sittingBed = null; return BedPoseKind.None; }
            byte heading = Steps.Count != 0 ? Steps.Back().ResolvedFineFacing : FineFacing;
            for (int x = Math.Max(0, X - 1); x <= X + 1; x++)
            for (int y = Math.Max(0, Y - 1); y <= Y + 1; y++)
            for (GameObject bed = map.GetTile(x, y, false); bed != null; bed = bed.TNext)
            {
                if (!(bed is Item || bed is Static || bed is Multi) || bed.IsDestroyed ||
                    Math.Abs(Z - bed.Z) > 4 || !TryGetBedAxis(bed.Graphic, out bool alongX)) continue;
                int dx = (X - bed.X) * 22 + SubTileX - bed.GroundSubX;
                int dy = (Y - bed.Y) * 22 + SubTileY - bed.GroundSubY;
                if (!IsPressedAgainstBed(bed.Graphic, dx, dy)) continue;

                // A neighboring component on the approached side makes it an internal seam, not an
                // exposed edge of a two-tile-wide bed (only that side matters to the contact).
                int across = Math.Sign(alongX ? dy : dx);
                bool seam = across != 0 && HasBedPieceAt(map, bed.X + (alongX ? 0 : across), bed.Y + (alongX ? across : 0), bed.Z, alongX);
                var contact = FurniturePlacement.ResolveBedContact(new BedContactInput(dx, dy, Z - bed.Z, alongX,
                    Uohd.BedPose.BedDefinition.IsFootPiece(bed.Graphic), heading, true, seam, seam));
                if (!contact.IsSitting) continue;

                SeatOnEdge(bed, contact.OnFoot, alongX ? dy : dx, out facing, out offset);
                _sittingBed = bed;
                return BedPoseKind.Sitting;
            }
            _sittingBed = null;
            return BedPoseKind.None;
        }

        private void SeatOnEdge(GameObject bed, bool onFoot, int side, out byte facing, out Vector3 offset)
        {
            TryGetBedAxis(bed.Graphic, out bool alongX);
            var bounds = WorldView.MattressFor(bed, alongX);
            float footEdge = alongX ? bounds.MaxSubX : bounds.MaxSubY;
            float sitZ = FurniturePlacement.SitAnchorHeight(bounds.MattressHeight);
            facing = (byte)((FurniturePlacement.BedwardFacing(alongX, onFoot, side) + 8) & 15);
            Uohd.BedPose.BedDefinition.CenterOffset(bed.Graphic, out int cx, out int cy);
            int approach = alongX ? (X - bed.X) * 22 + SubTileX - bed.GroundSubX : (Y - bed.Y) * 22 + SubTileY - bed.GroundSubY;
            // The calf sweeps back under the knee: at the foot the heel stays clear of the footboard
            // with the hips four fine units inside it; on a side they follow the approach.
            FurniturePlacement.SeatHip(alongX, onFoot, side, cx, cy, approach, footEdge, bounds.PillowInset,
                out float hipX, out float hipY);
            offset = new Vector3(bed.X + (bed.GroundSubX + hipX) / 22f - X - SubTileX / 22f,
                bed.Y + (bed.GroundSubY + hipY) / 22f - Y - SubTileY / 22f, bed.Z - Z + sitZ) + bounds.VisualOffset;
        }

        // Where a figure lying down from where it stands sits first: the exposed edge of the bed
        // it lies on (a long side, or the foot) nearest it, as SeatOnEdge.
        internal bool TryGetLieSeat(out Vector3 offset, out byte facing)
        {
            offset = Vector3.Zero;
            facing = FineFacing;
            if (_lyingBed == null || _lyingBed.IsDestroyed || !TryGetBedAxis(_lyingBed.Graphic, out bool alongX))
                return false;
            var map = _bedMap ?? World?.Map;
            float best = float.MaxValue;
            bool found = false;
            foreach (GameObject piece in BedPieces(map, _lyingBed))
            {
                bool isFoot = Uohd.BedPose.BedDefinition.IsFootPiece(piece.Graphic);
                // edge 0: the foot (of a foot component); -1 / +1: the long side toward -/+ across the bed.
                for (int edge = -1; edge <= 1; edge++)
                {
                    bool onFoot = edge == 0;
                    if (onFoot && !isFoot) continue;
                    if (!onFoot && map != null && HasBedPieceAt(map, piece.X + (alongX ? 0 : edge),
                        piece.Y + (alongX ? edge : 0), piece.Z, alongX)) continue;
                    SeatOnEdge(piece, onFoot, edge, out byte seatFacing, out Vector3 seat);
                    float distance = seat.X * seat.X + seat.Y * seat.Y;
                    if (distance >= best) continue;
                    best = distance;
                    offset = seat;
                    facing = seatFacing;
                    found = true;
                }
            }
            return found;
        }

        private static bool HasBedPieceAt(Map.Map map, int x, int y, sbyte z, bool alongX)
        {
            if (x < 0 || y < 0) return false;
            for (GameObject o = map.GetTile(x, y, false); o != null; o = o.TNext)
            {
                if (o is (Item or Static or Multi) && !o.IsDestroyed && Math.Abs(o.Z - z) <= 1 &&
                    TryGetBedAxis(o.Graphic, out bool oAlongX) && oAlongX == alongX) return true;
            }
            return false;
        }
    }
}
