// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System.Collections.Generic;
using System.Linq;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps;

namespace GUO.Host;

/// <summary>
///     Offline case "drag-select": drags a box over the left half of a 3D view with the mouse and checks that it
///     opens a health bar for exactly the people standing there. Then it holds a second box for the picture.
/// </summary>
internal static class UohdSelectCheck
{
    internal static void Run(World world)
    {
        ProfileManager.CurrentProfile.EnableDragSelect = true;
        ProfileManager.CurrentProfile.DragSelectModifierKey = 0;
        var tree = Client.Game.GetTree();
        var view = Client.Game.Scene.Camera.Bounds;
        Vector2 from = new(view.X + 20, view.Y + 60), to = new(view.X + view.Width / 2 - 60, view.Y + view.Height - 20);
        int frame = 0;
        tree.ProcessFrame += Step;

        void Step()
        {
            switch (++frame)
            {
                case 20: Move(from); break;
                case 22: Button(from, true); break;
                case 24: Move(to); break;
                case 28: Button(to, false); break;
                case 34:
                    if (!Right(world)) tree.Quit(1);
                    break;
                case 36: Move(from); break;
                case 38: Button(from, true); break;
                case 40:
                    Move(to);
                    tree.ProcessFrame -= Step;
                    break;
            }
        }
    }

    // The camera looks north-west, so whoever stands south-west of the player is on the left of the screen.
    private static bool Right(World world)
    {
        var wrong = new List<string>();
        int inside = 0;
        foreach (var mobile in world.Mobiles.Values.Where(m => m != world.Player))
        {
            bool left = mobile.X - mobile.Y < world.Player.X - world.Player.Y;
            bool bar = UIManager.GetGump<BaseHealthBarGump>(mobile) != null;
            if (left) inside++;
            if (left != bar) wrong.Add($"{mobile.X},{mobile.Y} {(bar ? "has a bar outside the box" : "was missed")}");
        }
        if (wrong.Count == 0 && inside > 0) GD.Print($"[UOHD] Drag select check passed: {inside} of {world.Mobiles.Count - 1} people were in the box.");
        else GD.PushError($"[UOHD] Drag select check failed: {(inside == 0 ? "nobody stands on the left" : string.Join("; ", wrong))}.");
        return wrong.Count == 0 && inside > 0;
    }

    private static void Move(Vector2 at)
    {
        using var ev = new InputEventMouseMotion { Position = at, GlobalPosition = at };
        Godot.Input.ParseInputEvent(ev);
    }

    private static void Button(Vector2 at, bool pressed)
    {
        using var ev = new InputEventMouseButton { Position = at, GlobalPosition = at, ButtonIndex = MouseButton.Left, Pressed = pressed, Factor = 1 };
        Godot.Input.ParseInputEvent(ev);
    }
}
#endif
