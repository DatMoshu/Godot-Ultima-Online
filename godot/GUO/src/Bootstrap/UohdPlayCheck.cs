// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Gumps;

namespace GUO.Host;

/// <summary>
///     Offline cases "play-*": a street after a fight. Names have to appear over people, a corpse and a stack and stay
///     there when the camera turns, the mouse has to find the corpse and go through a flying arrow, a house that is being
///     placed has to stay under the mouse, and its hidden pieces have to be gone. The original view runs the same case.
///     It ends with a name, a corpse, a stack, an arrow and lightning in the picture.
/// </summary>
internal static class UohdPlayCheck
{
    private const uint Corpse = 0x40001000, Robe = 0x40001001, Stack = 0x40001002, House = 0x40001003;
    internal const int Frames = 230;

    internal static void Run(World world)
    {
        var tree = Client.Game.GetTree();
        var scene = Client.Game.GetScene<GameScene>();
        int x = world.Player.X, y = world.Player.Y;
        sbyte z = world.Player.Z;
        // On a slope, at the height a shard gives it: the ground's average there.
        var corpse = Place(world, Corpse, 0x2006, 400, x - 2, y + 2, GroundZ(world, x - 2, y + 2));
        var robe = world.GetOrCreateItem(Robe);
        robe.Graphic = 0x1F03;
        robe.Layer = Layer.Robe;
        robe.Container = Corpse;
        robe.CheckGraphicChange();
        corpse.PushToBack(robe);
        var stack = Place(world, Stack, 0x0E21, 50, x + 1, y + 2, z);
        var named = world.Mobiles.Values.Where(m => m != world.Player).Cast<Entity>().Append(corpse).Append(stack).ToArray();
        // No server tells this fixture who they are, and the original shows no plate for someone without a name.
        foreach (var one in named.OfType<Mobile>())
            if (string.IsNullOrEmpty(one.Name)) one.Name = "Somebody";
        var wrong = new List<string>();
        GameObject before = null;
        (int, int)? place = null;
        int frame = 0, found = 0, passed = 0;
        tree.ProcessFrame += Step;

        void Step()
        {
            frame++;
            switch (frame)
            {
                case 20:
                case 41:
                case Frames - 25:
                    world.NameOverHeadManager.ToggleOverheads();
                    break;
                case 30:
                    CheckNames("");
                    if (scene.WorldView != null) scene.WorldView.Yaw += 30;
                    break;
                case 40:
                    CheckNames(" after a turn");
                    if (scene.WorldView != null) scene.WorldView.Yaw -= 30;
                    break;
                case 48:
                    if (UIManager.Gumps.OfType<NameOverheadGump>().Any(g => !g.IsDisposed)) wrong.Add("names stay after they were switched off");
                    break;
                case > 48 and < 80:
                    // Nine places on and around the body, three frames each.
                    int spot = (frame - 49) / 3;
                    if (spot < 9 && frame % 3 == 1) Move(On(corpse) + new Vector2(spot % 3 - 1, spot / 3 - 1) * 9);
                    if (ReferenceEquals(SelectedObject.Object, corpse)) found++;
                    if (frame == 79 && found < 6) wrong.Add($"the mouse found the corpse in only {found} frames of 27");
                    break;
                case 80:
                    Move(On(world.Player) + new Vector2(170, 120));
                    break;
                case 85:
                    before = SelectedObject.Object as GameObject;
                    if (before == null) wrong.Add("there is nothing under the mouse to place a house on");
                    world.TargetManager.SetTargetingMulti(1, 0x64, 0, 0, 0, 0);
                    break;
                case > 89 and < 130:
                    if (!world.HouseManager.TryGetHouse(0, out var preview) || preview.Components.FirstOrDefault() is not { } piece)
                    {
                        if (frame == 129) wrong.Add("there is no preview of the house");
                        break;
                    }
                    var at = (piece.X - piece.MultiOffsetX, piece.Y - piece.MultiOffsetY);
                    if (place != null && place != at && !wrong.Any(w => w.StartsWith("the house"))) wrong.Add($"the house moved from {place} to {at} under a resting mouse");
                    place ??= at;
                    if (frame == 129 && before != null && place != (before.X, before.Y)) wrong.Add($"the house is at {place}, the mouse at {before.X}, {before.Y}");
                    break;
                case 130:
                    world.TargetManager.CancelTarget();
                    var house = world.GetOrCreateItem(House);
                    house.IsMulti = true;
                    house.Graphic = 0x64;
                    house.Amount = 1;
                    // Where its preview stood, so it is under the resting mouse.
                    house.SetInWorldTile((ushort)(place?.Item1 ?? x + 5), (ushort)(place?.Item2 ?? y + 5), z);
                    house.WantUpdateMulti = true;
                    house.CheckGraphicChange();
                    break;
                case 136:
                    if (SelectedObject.Object is not Multi) wrong.Add("the mouse does not find the finished house");
                    if (world.HouseManager.TryGetHouse(House, out var built))
                        foreach (var part in built.Components) part.State |= CUSTOM_HOUSE_MULTI_OBJECT_FLAGS.CHMOF_IGNORE_IN_RENDER;
                    break;
                case 142:
                    if (SelectedObject.Object is Multi) wrong.Add("a hidden piece of a house is still there");
                    world.RemoveItem(House, true);
                    break;
                case 145:
                    Shoot();
                    break;
                case > 145 and < 200:
                    if (SelectedObject.Object is GameEffect) wrong.Add("the mouse caught the arrow");
                    if (Arrow() is { } arrow)
                    {
                        Move(On(arrow));
                        passed++;
                    }
                    if (frame == 199 && passed < 5) wrong.Add($"the arrow flew for only {passed} frames");
                    break;
                case 200:
                    Shoot();
                    break;
                case Frames - 10:
                    Move(new Vector2(5, 5));
                    world.SpawnEffect(GraphicEffectType.Lightning, named[0].Serial, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, true, false, false, GraphicEffectBlendMode.Normal);
                    if (wrong.Count == 0)
                        GD.Print($"[UOHD] Play check passed: names over {named.Length} of {named.Length}, the corpse under the mouse in {found} frames, a house that stays, an arrow the mouse goes through.");
                    else
                    {
                        GD.PushError("[UOHD] Play check failed: " + string.Join("; ", wrong.Distinct()) + ".");
                        tree.Quit(1);
                    }
                    tree.ProcessFrame -= Step;
                    break;
            }
        }

        void CheckNames(string when)
        {
            foreach (var entity in named)
            {
                var plate = UIManager.Gumps.OfType<NameOverheadGump>().FirstOrDefault(g => g.LocalSerial == entity.Serial && !g.IsDisposed);
                if (plate == null) wrong.Add($"no name over 0x{entity.Graphic:X4}{when}");
                else if (Math.Abs(plate.X + plate.Width / 2 - On(entity).X) > 12) wrong.Add($"the name of 0x{entity.Graphic:X4} is {plate.X + plate.Width / 2 - On(entity).X:F0} pixels off{when}");
            }
        }

        // The middle of its tile in window pixels: measured by the 3D camera, or as the original view counts it.
        Vector2 On(GameObject o)
        {
            var bounds = scene.Camera.Bounds;
            if (scene.WorldView is { } view) return view.OnScreen(o) + new Vector2(bounds.X, bounds.Y);
            var p = scene.Camera.WorldToScreen(new Compat.Point(o.RealScreenPosition.X + (int)o.Offset.X + 22, o.RealScreenPosition.Y + (int)(o.Offset.Y - o.Offset.Z) + 22));
            return new Vector2(p.X + bounds.X, p.Y + bounds.Y);
        }

        void Shoot() => world.SpawnEffect(GraphicEffectType.Moving, named[0].Serial, named[1].Serial, 0x0F42, 0, (ushort)named[0].X, (ushort)named[0].Y, named[0].Z,
            (ushort)named[1].X, (ushort)named[1].Y, named[1].Z, 1, 0, false, false, false, GraphicEffectBlendMode.Normal);

        GameEffect Arrow()
        {
            for (int dx = -8; dx <= 8; dx++)
                for (int dy = -8; dy <= 8; dy++)
                    for (var o = world.Map.GetTile(x + dx, y + dy, false); o != null; o = o.TNext)
                        if (o is MovingEffect { IsDestroyed: false } effect) return effect;
            return null;
        }
    }

    private static Item Place(World world, uint serial, ushort graphic, ushort amount, int x, int y, sbyte z)
    {
        var item = world.GetOrCreateItem(serial);
        item.Graphic = graphic;
        item.Amount = amount; // of a corpse: whose body it is
        if (graphic == 0x2006) item.Layer = (Layer)Direction.South;
        item.CheckGraphicChange();
        item.SetInWorldTile((ushort)x, (ushort)y, z);
        return item;
    }

    private static sbyte GroundZ(World world, int x, int y)
    {
        for (var o = world.Map.GetTile(x, y, false); o != null; o = o.TNext)
            if (o is Land land) return land.AverageZ;
        return world.Map.GetTileZ(x, y);
    }

    private static void Move(Vector2 at)
    {
        using var ev = new InputEventMouseMotion { Position = at, GlobalPosition = at };
        Godot.Input.ParseInputEvent(ev);
    }
}
#endif
