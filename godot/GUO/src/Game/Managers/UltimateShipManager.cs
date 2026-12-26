// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using GUO.Compat;
using GUO.Game.GameObjects;
using GUO.Game.UI.Gumps;
using GUO.Network;
using Uohd.Ships;

namespace GUO.Game.Managers
{
    // PORT DEVIATION (GUO): shared 0xBF/0x0087 subtile ship tracking, helm
    // control and deck carry backed by UltimateProtocol/shared/ships.
    // The server's cardinal multi and ordinary walk updates form the deck's
    // coordinate system; never bake interpolated positions into map objects.
    internal sealed class UltimateShipManager : ShipClientFleet<ShipClientTrack>
    {
        private readonly World _world;
        private readonly List<GameObject> _displaced = new();
        private readonly HashSet<GameObject> _marked = new();

        public UltimateShipManager(World world) => _world = world;

        protected override uint PlayerSerial => _world.Player?.Serial ?? 0;
        protected override uint Now => Time.Ticks;
        protected override void FinishMovement(uint boat) => _world.BoatMovingManager.FinishMovement(boat);
        protected override void SendControl(Helm op, uint tiller, int value) => Send(op, tiller, value);

        protected override void WalkToDeck(int x, int y, int z) =>
            _world.Player.Pathfinder.WalkTo(x, y, z, 0);

        internal bool ClickDeck(Multi part)
        {
            if (!Piloting || !part.ItemData.IsSurface || Find(_world.Player)?.State is not { } ship ||
                !_world.HouseManager.TryGetHouse(ship.Boat, out var house) || !house.Components.Contains(part))
                return false;
            return LeaveForDeck(ship.Boat, part.X, part.Y, part.Z + part.ItemData.Height);
        }

        protected override void CloseHelm(uint tiller)
        {
            var gump = UIManager.GetGump<ShipHelmGump>();
            if (tiller == 0 || gump?.Tiller == tiller) gump?.Dispose();
        }

        protected override void UpdateName(uint tiller, string name)
        {
            var panel = UIManager.GetGump<ShipHelmGump>();
            if (panel is { IsFromServer: false } && panel.Tiller == tiller) panel.ConfirmName(name);
        }

        protected override void UpdateHelm(ShipSnapshot s, bool pilot, bool aboard)
        {
            var gump = UIManager.GetGump<ShipHelmGump>();
            if (s.Flags.HasFlag(ShipFlags.Open) &&
                (gump == null || gump.IsDisposed || gump.IsFromServer || gump.Tiller != s.Tiller))
            {
                gump?.Dispose();
                UIManager.Add(gump = new ShipHelmGump(_world, s.Tiller));
                if (NetClient.Socket.IsConnected) Send(Helm.ReadName, s.Tiller);
            }
            if (gump is { IsFromServer: false } && gump.Tiller == s.Tiller)
            {
                if (!aboard) gump.Dispose();
                else gump.Confirm(s, pilot);
            }
        }

        internal void Update()
        {
            if (SailingView) ExpireTracks(Time.Ticks);
        }

        internal void EvaluatePresentationFrame()
        {
            ClearPresentation();
            if (!SailingView) return;
            uint now = Time.Ticks;
            foreach (var track in TracksInView)
            {
                if (_world.Items.Get(track.State.Boat) is not { IsDestroyed: false } root)
                    continue;
                var sample = track.Evaluate(root.X, root.Y, root.Graphic & 3, now, 22, 22);
                var pixels = new Point(sample.ShiftPxX, sample.ShiftPxY);
                if (pixels == Point.Zero && track.State.Pilot == 0) continue;
                float depthOffset = MathF.Ceiling((pixels.Y + pixels.X) / 44f)
                                  + MathF.Ceiling((pixels.Y - pixels.X) / 44f);
                Move(root, pixels, depthOffset);
                if (_world.HouseManager.TryGetHouse(root, out House house))
                    foreach (Multi part in house.Components)
                        Move(part, pixels, depthOffset);
                if (_world.Items.Get(track.State.Tiller) is { IsDestroyed: false } tiller)
                {
                    if (track.State.Pilot != 0 && FindMember(track.State.Pilot) == track &&
                        _world.Mobiles.Get(track.State.Pilot) is { IsDestroyed: false } pilot)
                    {
                        Seat(tiller, pilot, track.State.Facing, pixels, false);
                        Seat(tiller, tiller, track.State.Facing, pixels, true);
                    }
                    else Move(tiller, pixels, depthOffset);
                }
                foreach (uint memberId in track.State.Members)
                    if (FindMember(memberId) == track && _world.Get(memberId) is Entity { IsDestroyed: false } entity)
                        Move(entity, pixels, depthOffset);
            }
            _marked.Clear();
        }

        // The stock crew is drawn by the tiller item. Shift the art and the
        // passenger for presentation only, leaving the walk origin untouched.
        private void Seat(Item tiller, GameObject actor, int quarter, Point pixels, bool relief)
        {
            ShipClientMath.SeatOffset(quarter, relief, out int x, out int y);
            x += (tiller.X - actor.X) * 22;
            y += (tiller.Y - actor.Y) * 22;
            pixels.X += x - y - (int)actor.Offset.X;
            pixels.Y += x + y - (int)(actor.Offset.Y - actor.Offset.Z)
                - (tiller.Z + (relief ? 0 : ShipFrame.SeatDeck) - actor.Z) * 4;
            Move(actor, pixels, MathF.Ceiling((pixels.Y + pixels.X) / 44f)
                + MathF.Ceiling((pixels.Y - pixels.X) / 44f));
        }

        private void Move(GameObject obj, Point pixels, float depthOffset)
        {
            if (!_marked.Add(obj)) return;
            obj.SetBoatPresentation(pixels, depthOffset);
            _displaced.Add(obj);
        }

        protected override void ClearPresentation()
        {
            foreach (GameObject obj in _displaced)
                obj.SetBoatPresentation(Point.Zero);
            _displaced.Clear();
            _marked.Clear();
        }

        internal ShipClientTrack Find(GameObject obj) => obj is Entity entity ? FindMember(entity.Serial) : null;

        internal bool Attached(GameObject obj) => Find(obj) != null;

        internal EntityFrame FrameOf(GameObject obj)
        {
            if (Find(obj)?.State is not { } s) return default;
            bool isPilot = obj is Mobile m && s.Pilot == m.Serial;
            Item helm = isPilot ? _world.Items.Get(s.Tiller) : null;
            return ShipClientMath.BuildEntityFrame(s, helm != null, helm?.X ?? 0, helm?.Y ?? 0, helm?.Z ?? 0);
        }

        internal WorldPose PhysicalPosition(GameObject obj, bool hands = false)
        {
            (int subX, int subY, int facing) = obj switch
            {
                Mobile m => (m.SubTileX, m.SubTileY, m.FineFacing),
                Item item => (item.SubX, item.SubY, 0),
                _ => (0, 0, 0)
            };
            return FrameOf(obj).Resolve(WorldPose.FromTile(obj.X, obj.Y, obj.Z, subX, subY, facing), hands);
        }

        internal static void Send(Helm op, uint helm = 0, int value = 0)
            => NetClient.Socket.Send(ShipSnapshot.Request(op, helm, value).AsSpan());

        // PORT DEVIATION (GUO): a 0xF6 is a change to the integer origin.
        // Rebase pending walks with it instead of clearing fine offsets or acks.
        internal void Carry(Entity entity, int dx, int dy, ushort x, ushort y, sbyte z)
        {
            if (entity is not Mobile m)
            {
                entity.SetInWorldTile(x, y, z);
                return;
            }
            for (int i = 0; i < m.Steps.Count; i++)
            {
                var step = m.Steps[i];
                step.X += dx;
                step.Y += dy;
                m.Steps[i] = step;
            }
            if (m == _world.Player)
            {
                var walker = _world.Player.Walker;
                for (int i = 0; i < walker.StepsCount; i++)
                {
                    walker.StepInfos[i].X = (ushort)(walker.StepInfos[i].X + dx);
                    walker.StepInfos[i].Y = (ushort)(walker.StepInfos[i].Y + dy);
                }
            }
            if (m.Steps.Count == 0) m.SetInWorldTile(x, y, z);
            else m.SetInWorldTile((ushort)(m.X + dx), (ushort)(m.Y + dy), m.Z);
        }
    }
}
