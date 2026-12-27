// SPDX-License-Identifier: BSD-2-Clause
using Godot;
using GUO.Game;
using GUO.Configuration;
using System.Collections.Generic;
using Uohd.Ships;
using GUO.Game.Data;
using GUO.Game.GameObjects;
namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    // Render-only crew belongs to the helm. Never register a synthetic serial
    // with the world or transfer an actual pilot's inventory.
    private sealed class Crew : Mobile
    {
        internal readonly Item Helm;
        internal bool Resting;
        internal Crew(Item helm) : base(helm.World, helm.Serial | 0x80000000u)
        {
            Helm = helm;
            Graphic = 400;
            FixHue(0x8000 | 1003);
            CheckGraphicChange();
            Wear(Layer.Shoes, 0x170B, 1147);
            Wear(Layer.Pants, 0x1539, 1108);
            Wear(Layer.Shirt, 0x1EFD, 0);
            Wear(Layer.Tunic, 0x1F7B, 1325);
            Wear(Layer.Beard, 0x204B, 1111);
            Wear(Layer.Helmet, 0x1540, 33);
        }

        private void Wear(Layer layer, ushort graphic, ushort hue)
        {
            var item = new Item(World) { Layer = layer, Graphic = graphic, Amount = 1, Container = Serial };
            item.FixHue(hue);
            PushToBack(item);
        }
    }

    private readonly ShipLayout[] _shipLayouts = new ShipLayout[24];
    private readonly record struct DeckPlacement(Vector3 Center, Basis Rotation, int Steering,
        ShipLayout.Slot? Source, int Quarter);
    private readonly Dictionary<GameObject, DeckPlacement> _deck = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Item, Crew> _crew = new(ReferenceEqualityComparer.Instance);
    private Vector3? _helmTarget;

    private static Mobile Pilot(World world, ShipClientTrack track)
    {
        if (track?.State is not { Pilot: > 0 } state) return null;
        var pilot = world.Mobiles.Get(state.Pilot);
        return pilot is { IsDestroyed: false } && world.Ships.Find(pilot) == track ? pilot : null;
    }

    private void PrepareShips(World world)
    {
        _deck.Clear();
        _helmTarget = null;
        foreach (var track in world.Ships.TracksInView)
        {
            var state = track.State;
            if (world.Items.Get(state.Boat) is not { IsDestroyed: false } root) continue;
            // A multi replacement and the next snapshot can arrive on separate frames.
            // Rotate from the proxy that actually owns these component offsets.
            int quarter = root.Graphic & 3;
            var pose = track.Evaluate(root.X, root.Y, quarter, Time.Ticks, 22, 22);
            Basis rotation = new Basis(Vector3.Up, -pose.YawRad)
                * new Basis(Vector3.Back, pose.RollRad) * new Basis(Vector3.Right, pose.PitchRad);
            var origin = new Vector3(pose.PoseX, root.Z * Height + pose.HeaveTiles, pose.PoseY);
            ShipLayout layout = null;
            if (quarter != 0 && root.Graphic < _shipLayouts.Length && ProfileManager.CurrentProfile.UohdWorldModels)
            {
                var loader = Client.Game.UO.FileManager.Multis;
                layout = _shipLayouts[root.Graphic] ??= new ShipLayout(loader.GetMultis((uint)(root.Graphic & ~3)),
                    loader.GetMultis(root.Graphic), quarter, _models);
            }
            void Place(GameObject obj, float dx = 0, float dy = 0, float dz = 0)
            {
                ushort graphic = obj is Item item ? item.DisplayedGraphic : obj.Graphic;
                ShipLayout.Slot? source = null;
                int x = obj.X - root.X, y = obj.Y - root.Y;
                if (layout != null && obj is Item or Multi &&
                    layout.Lookup(new(graphic, x, y, obj is Item), out var north))
                {
                    graphic = north.Graphic;
                    source = north with { X = north.X - x, Y = north.Y - y };
                }
                bool steer = obj is Item && ShipClientMath.IsHelmGraphic(graphic)
                    || obj is Multi && ShipClientMath.IsRudderGraphic(graphic);
                Vector3 offset = new(x + dx, (obj.Z - root.Z + dz) * Height, y + dy);
                _deck[obj] = new(origin + rotation * offset, rotation, steer ? pose.SteeringStep : 0, source, quarter);
            }
            Place(root);
            if (world.HouseManager.TryGetHouse(root, out var house))
                foreach (var part in house.Components) Place(part);
            foreach (uint serial in state.Members)
                if (world.Get(serial) is Entity actor && world.Ships.Find(actor) == track)
                    Place(actor, (actor.Offset.X + actor.Offset.Y) / 44, (actor.Offset.Y - actor.Offset.X) / 44, actor.Offset.Z / 4);
            if (world.Items.Get(state.Tiller) is not { IsDestroyed: false } helm) continue;
            Place(helm);
            if (Pilot(world, track) is not { } pilot) continue;
            ShipClientMath.SeatOffset(quarter, false, out int x, out int y);
            Place(pilot, helm.X - pilot.X + x / 22f, helm.Y - pilot.Y + y / 22f, helm.Z - pilot.Z + ShipFrame.SeatDeck);
            if (ReferenceEquals(pilot, world.Player))
            {
                ShipClientMath.SeatOffset(quarter, true, out x, out y);
                Vector3 mate = _deck[helm].Center + rotation * new Vector3(x / 22f, ShipFrame.SeatDeck * Height, y / 22f);
                var center = (_deck[pilot].Center + mate) * .5f;
                _helmTarget = center.Lerp(new Vector3(origin.X, center.Y, origin.Z), .27f);
            }
        }
    }

    // The item outlives the ship's motion snapshots. Keep one sailor per
    // visible helm and let the snapshot override only his seat and transform.
    private void GatherCrew(Item helm)
    {
        if (!_useModels || !Skeletal.GltfAssetManager.HasBody(400)) return;
        if (!_crew.TryGetValue(helm, out var crew)) _crew.Add(helm, crew = new Crew(helm));
        crew.X = helm.X;
        crew.Y = helm.Y;
        crew.Z = helm.Z;
        crew.Resting = false;
        if (_deck.TryGetValue(helm, out var deck))
        {
            var track = helm.World.Ships.Find(helm);
            crew.Resting = track?.State.Tiller == helm.Serial && Pilot(helm.World, track) != null;
            ShipClientMath.SeatOffset(deck.Quarter, crew.Resting, out int x, out int y);
            var offset = new Vector3(x / 22f, ShipFrame.SeatDeck * Height, y / 22f);
            _deck[crew] = deck with { Center = deck.Center + deck.Rotation * offset, Source = null };
        }
        else
        {
            // ClassicUO Tillerman.Place uses the authored cardinal hulls
            // here. Their rail anchors differ from the rotated north hull.
            var (quarter, x, y, z) = helm.Graphic switch
            {
                0x3E4E => (0, 3, 14, 3),
                0x3E55 => (1, 16, 26, 4),
                0x3E4B => (2, -4, 16, 4),
                0x3E50 => (3, 14, -3, 3),
                _ => throw new System.InvalidOperationException("Unknown helm graphic")
            };
            var center = Position(helm) + new Vector3((x - 11) / 22f, z * Height, (y - 11) / 22f);
            _deck[crew] = new(center, Basis.Identity, 0, null, quarter);
        }
        crew.Direction = (Direction)(((crew.Resting ? 1 : 7) + _deck[crew].Quarter * 2) & 7);
        _mobiles.Add(crew);
    }
}
