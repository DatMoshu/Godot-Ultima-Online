// SPDX-License-Identifier: BSD-2-Clause

using Godot;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps.Login;
using GUO.Input;

namespace GUO.Host;

/// <summary>
/// Wait for the login gump to be built and drawn, then say so on the log.
/// </summary>
/// <remarks>
/// The smallest claim the client can make about itself on a platform where
/// nobody is watching the screen: it booted, read the archives, built the
/// login scene and got a frame out. On a device the line this prints is what
/// the Android smoke reads back through logcat; on a desktop it is a cheap
/// gate for the same fact, with the exit code as the verdict.
/// </remarks>
internal static class LoginProbe
{
    public static bool Passed { get; private set; }

    /// <summary>Frames to wait before giving up. A slow phone takes a while to read the archives.</summary>
    private const int Budget = 1800;

    public static async System.Threading.Tasks.Task Run(Node host)
    {
        int frame = 0;

        while (frame < Budget)
        {
            await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame);
            frame++;

            if (Client.Game?.Scene != null && UIManager.GetGump<LoginGump>() != null)
            {
                break;
            }
        }

        LoginGump gump = UIManager.GetGump<LoginGump>();

        if (gump == null)
        {
            GD.PrintErr($"[GUO] login probe: FAIL no login gump after {frame} frames");

            return;
        }

        if (DisplayServer.GetName() == "headless" && Client.Game.DesktopLayout)
        {
            // The first UIManager.Update computes the gump's bounds.
            await InputProbe.Wait(host, 3);
            Passed = CheckLayout(gump);
            GD.Print($"[GUO] login layout: {(Passed ? "ok" : "FAIL")} headless, no frame captured");
            return;
        }

        // Use a pinned size to exercise an actual post-load resize, including
        // the case where the window manager supplies a different size.
        if (Client.Game.DesktopLayout && GameController.PinnedWindowSize.HasValue)
        {
            Client.Game.SetPinnedWindowSize();
            await InputProbe.Wait(host, 8);
        }

        // The gump exists; now a frame with it on. FramePostDraw is the
        // rendering server's word that a frame reached the swap chain.
        await host.ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);

        Compat.Rectangle bounds = Client.Game.Window.ClientBounds;

        Passed = await InjectedInputArrives(host);
        if (Client.Game.DesktopLayout)
        {
            Passed &= CheckTargets(gump);
            GD.Print($"[GUO] login layout: {Client.Game.Area}, mode {DisplayServer.WindowGetMode()}");
        }

        GD.Print(
            $"[GUO] login probe: {(Passed ? "ok" : "FAIL")} login gump rendered after {frame} frames; "
            + $"window {bounds.Width}x{bounds.Height}, screen scale {Client.Game.ScreenScale}, "
            + $"dpi scale {Client.Game.DpiScale:F2}, gump {gump.Width}x{gump.Height} at {gump.X},{gump.Y}"
        );
    }

    private static bool CheckLayout(LoginGump gump)
    {
        if (!LoginGump.NeedsLightInset(new uint[] { 0xFF181818, 0 })
            || LoginGump.NeedsLightInset(new uint[] { 0xFFCCCCCC, 0xFFFFFFFF })) return false;
        foreach (Vector2I size in new Vector2I[] { new(1280, 720), new(800, 600), new(1001, 751),
            new(720, 900), new(1920, 1080), new(640, 480) })
        {
            Client.Game.LayoutDesktop(size);
            bool ok = CheckTargets(gump);
            GD.Print($"[GUO] login layout: {size} at {gump.X},{gump.Y} targets={ok}");
            if (!ok) return false;
        }
        return true;
    }

    private static bool CheckTargets(LoginGump gump)
    {
        var area = Client.Game.Area;
        var background = UIManager.GetGump<LoginBackground>();
        int dock = Platform.Android.DualScreen.DesktopDockWidth;
        if (area.Scale <= 0 || area.Width < 640 + dock || area.Height < 480
            || (area.Width != 640 + dock && area.Height != 480)
            || background == null || background.X != gump.X || background.Y != gump.Y
            || gump.X != Platform.Android.DualScreen.PregameDockReserve + (area.Width - dock - 640) / 2
            || gump.Y != (area.Height - 480) / 2)
            return false;

        int fields = 0;
        int bottom = 0, buttonTop = 0;
        foreach (var child in gump.Children)
        {
            if (child is Game.UI.Controls.Button { ButtonGraphicNormal: 0x5CD or 0x5CB } login)
            {
                buttonTop = login.Y;
                if (!Hits(login)) return false;
            }
            if (child is Game.UI.Controls.ResizePic { Graphic: 0x0BB8 } parchment)
                bottom = System.Math.Max(bottom, parchment.Y + parchment.Height);
            if (child is not Game.UI.Controls.StbTextBox field) continue;
            if (!Hits(field)) return false;
            fields++;
        }
        return fields == 2 && (Client.Game.UO.Version < Utility.ClientVersion.CV_706400
            || bottom > 0 && buttonTop - bottom >= 6);

        bool Hits(Game.UI.Controls.Control target)
        {
            var pixel = new Vector2((gump.X + target.X + target.Width / 2f) * area.PixelsX / area.Width,
                (gump.Y + target.Y + target.Height / 2f) * area.PixelsY / area.Height);
            Game.UI.Controls.Control hit = null;
            gump.HitTest(Mouse.ToLogicalPosition(pixel), ref hit);
            return hit == target;
        }
    }

    /// <summary>
    /// Push one mouse move and one Shift press through the queue the probes
    /// use, and read them back out of the client.
    /// </summary>
    /// <remarks>
    /// The probes drive the client through <c>Input.ParseInputEvent</c>, in
    /// process, and a scripted run's window is kept unfocusable so it cannot
    /// take the keyboard from whoever is at the desktop (Main._EnterTree).
    /// Those two facts only fit together if in-process events reach the
    /// client with no OS focus at all -- which is what this checks, on the
    /// login screen, with no shard involved. A mouse move lands in
    /// Mouse.Position and a Shift press in Keyboard.Shift; both are cleared
    /// again so the login gump is left as it was found.
    /// </remarks>
    private static async System.Threading.Tasks.Task<bool> InjectedInputArrives(Node host)
    {
        var at = new Vector2(37f, 23f) * (float)Client.Game.DpiScale;

        Godot.Input.ParseInputEvent(new InputEventMouseMotion { Position = at, Relative = Vector2.Zero });
        Godot.Input.ParseInputEvent(new InputEventKey { Keycode = Key.Shift, PhysicalKeycode = Key.Shift, ShiftPressed = true, Pressed = true });

        // ParseInputEvent queues; the events are dispatched at the next
        // input flush, which is before the next frame's process.
        await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame);

        // On a touch run the touch layer owns the pointer and consumes every
        // mouse event (TouchInput.Handle), so an injected mouse move cannot
        // arrive and is not what this checks there; the key still is.
        bool touch = GUO.Input.Touch.TouchInput.Enabled;
        var expected = Mouse.ToLogicalPosition(at);
        bool mouseArrived = touch || (Mouse.Position.X == expected.X && Mouse.Position.Y == expected.Y);
        bool keyArrived = Keyboard.Shift;

        Godot.Input.ParseInputEvent(new InputEventKey { Keycode = Key.Shift, PhysicalKeycode = Key.Shift, ShiftPressed = false, Pressed = false });
        await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame);

        GD.Print(
            $"[GUO] login probe: injected input {(mouseArrived && keyArrived ? "reached" : "did NOT reach")} the client "
            + $"(mouse {(touch ? "n/a, touch owns the pointer" : mouseArrived ? "ok" : "lost")}, key {(keyArrived ? "ok" : "lost")}, "
            + $"window focused {DisplayServer.WindowIsFocused()}, no-focus flag {DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.NoFocus)})"
        );

        return mouseArrived && keyArrived;
    }
}
