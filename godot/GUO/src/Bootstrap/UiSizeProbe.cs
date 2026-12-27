// SPDX-License-Identifier: BSD-2-Clause
// GUO's own: the checks of ADR-0063. --ui-size-probe [--screenshot-dir DIR]
using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using GUO.Game.UI.Gumps;
using GUO.Input.Touch;
using GUO.Network;
using GUO.Platform;
using Point = GUO.Compat.Point;
using Control = GUO.Game.UI.Controls.Control;

namespace GUO.Host;

internal static class UiSizeProbe
{
    public static bool Passed { get; private set; }
    private static int _failed, _checked;

    private static void Check(string what, bool ok, string detail = "")
    {
        _checked++;

        if (!ok)
        {
            _failed++;
        }

        GD.Print($"[GUO] ui size probe: {(ok ? "PASS" : "FAIL")} {what}{(detail.Length == 0 ? "" : " -- " + detail)}");
    }

    public static async System.Threading.Tasks.Task Run(Node host, string shots)
    {
        Arithmetic();
        Profiles();

        if (OperatingSystem.IsWindows())
        {
            float engine = DisplayScale.Engine(DisplayServer.WindowGetCurrentScreen());
            Check("the engine still answers 1.0 on Windows (else revisit ADR-0063)", engine == 1f, $"{engine}");
        }

        for (int i = 0; i < 1200 && Client.Game?.UO?.World == null; i++)
        {
            await InputProbe.Wait(host, 1);
        }

        if (!Client.Game.UO.World.InGame)
        {
            await InputProbe.EnterTheWorld(host, 200);
        }

        World world = Client.Game.UO.World;

        if (!world.InGame)
        {
            Check("in the world", false);

            return;
        }

        await InputProbe.Wait(host, 120);

        foreach (Gump g in new List<Gump>(Each()))
        {
            if (g.IsFromServer)
            {
                g.Dispose();
            }
        }

        Profile profile = ProfileManager.CurrentProfile;
        Window window = host.GetWindow();
        window.Mode = Window.ModeEnum.Windowed;
        DisplayServer.WindowSetSize(new Vector2I(1920, 1080));
        await InputProbe.Wait(host, 60);

        // The display scale, windows at their usual size.
        foreach (int dpi in new[] { 96, 120, 144, 192 })
        {
            await SetScale(host, dpi);
            profile.LargerUi = false;
            float expected = OperatingSystem.IsWindows() ? dpi / 96f : DisplayScale.Engine(0);
            Check($"display {dpi} dpi scales the picture", Math.Abs(Client.Game.DpiScale - expected) < 0.01f, $"{Client.Game.DpiScale}");
            await Clicks(host, world, $"display {dpi * 100 / 96}%");
        }

        // Larger windows on top of it.
        foreach ((int dpi, int percent) in new[] { (96, 100), (96, 125), (96, 150), (96, 200), (144, 125) })
        {
            await SetScale(host, dpi);
            profile.LargerUi = true;
            profile.LargerUiWindows = percent;
            await Clicks(host, world, $"display {dpi * 100 / 96}% windows {percent}%");
        }

        await SetScale(host, 96);
        await Replies(host, world, profile);
        await Monitors(host, world, profile);

        await Question(host, world, profile, shots);

        if (!string.IsNullOrEmpty(shots))
        {
            await Shots(host, world, profile, shots);
        }

        DisplayScale.PretendDpi = 0;
        Client.Game.InvalidateDisplayScale();
        GD.Print($"[GUO] ui size probe: {_checked - _failed} of {_checked} checks passed");
        Passed = _failed == 0;
    }

    private static IEnumerable<Gump> Each()
    {
        foreach (Gump g in UIManager.Gumps)
        {
            yield return g;
        }
    }

    private static void Arithmetic()
    {
        // shorter side, what DpiScale applies, the automatic factor.
        (int, float, float)[] table =
        {
            (720, 1f, 1f), (720, 1.5f, 1f), (1080, 1f, 1f), (1080, 1.25f, 1f), (1080, 1.5f, 1f), (1080, 2f, 1f),
            (1440, 1f, 1.25f), (1440, 1.25f, 1f), (1440, 1.5f, 1f), (1440, 2f, 1f),
            (2160, 1f, 2f), (2160, 1.25f, 1.5f), (2160, 1.5f, 1.25f), (2160, 2f, 1f)
        };

        foreach ((int side, float applied, float want) in table)
        {
            float got = UiScale.Automatic(side, applied);
            Check($"automatic at {side} with {applied * 100}% applied is {want * 100}%", got == want, $"{got}");
        }

        Check("a percentage wins over automatic", UiScale.Factor(150, 2160, 2f) == 1.5f);
        Check("dpi to scale", DisplayScale.FromDpi(96) == 1f && DisplayScale.FromDpi(144) == 1.5f && DisplayScale.FromDpi(0) == 1f);
        Check("a saved position keeps its place", DisplayScale.Move(new Point(300, 150), 1f / 1.5f) == new Point(200, 100));
    }

    private static void Profiles()
    {
        Profile old = JsonSerializer.Deserialize("{}", ProfileJsonContext.DefaultToUse.Profile);
        Check("an old profile loads with the option off and positions unmoved",
            old.LargerUi == null && old.LargerUiWindows == 0 && old.LayoutDisplayScale == 1f);

        old.LargerUi = true;
        old.LargerUiBars = 150;
        old.LayoutDisplayScale = 1.5f;
        Profile back = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(old, ProfileJsonContext.DefaultToUse.Profile), ProfileJsonContext.DefaultToUse.Profile);
        Check("a saved profile comes back the same",
            back.LargerUi == true && back.LargerUiBars == 150 && back.LayoutDisplayScale == 1.5f);
    }

    private static async System.Threading.Tasks.Task SetScale(Node host, int dpi)
    {
        DisplayScale.PretendDpi = dpi;
        Client.Game.InvalidateDisplayScale();
        await InputProbe.Wait(host, 10);
    }

    /// <summary>A button, a box, a slider, a text field and a list.</summary>
    private sealed class TestGump : Gump
    {
        public int Clicked;
        public readonly NiceButton Button;
        public readonly Checkbox Box;
        public readonly HSliderBar Slider;
        public readonly StbTextBox Text;
        public readonly Combobox List;

        public TestGump(World world, uint server = 0) : base(world, server == 0 ? 0u : 0x40000001u, server)
        {
            CanMove = true;
            Width = 240;
            Height = 150;
            X = 60;
            Y = 60;
            Add(new AlphaBlendControl(0.95f) { Width = Width, Height = Height });
            Add(Button = new NiceButton(20, 16, 120, 24, ButtonAction.Activate, "Button") { ButtonParameter = 7, IsSelectable = false });
            Add(Box = new Checkbox(0x00D2, 0x00D3, "Box", 1, 0xFFFF) { X = 20, Y = 48 });
            Add(Slider = new HSliderBar(20, 76, 150, 0, 100, 50, HSliderBarStyle.MetalWidgetRecessedBar));
            Add(Text = new StbTextBox(1, 20, 140, true, hue: 0xFFFF) { X = 20, Y = 98, Width = 140, Height = 18 });
            Add(List = new Combobox(20, 122, 140, new[] { "One", "Two", "Three" }, 0));
        }

        public override GumpType GumpType => GumpType.None;

        public override void OnButtonClick(int buttonID)
        {
            Clicked++;

            if (ServerSerial != 0)
            {
                base.OnButtonClick(buttonID);
            }
        }
    }

    private static IEnumerable<(string, Vector2)> Corners(Control c)
    {
        (string, int, int)[] at =
        {
            ("top left", 2, 2), ("top right", c.Width - 3, 2),
            ("bottom left", 2, c.Height - 3), ("bottom right", c.Width - 3, c.Height - 3)
        };

        foreach ((string name, int x, int y) in at)
        {
            Point drawn = GumpPresentation.ToScreen(c, new Point(c.ScreenCoordinateX + x, c.ScreenCoordinateY + y));
            yield return (name, new Vector2(drawn.X, drawn.Y));
        }
    }

    private static async System.Threading.Tasks.Task Mouse_(Node host, Vector2 client, bool? pressed)
    {
        Vector2 at = client * Client.Game.DpiScale;
        InputEventMouse e = pressed == null
            ? new InputEventMouseMotion { Position = at }
            : new InputEventMouseButton { Position = at, ButtonIndex = MouseButton.Left, Pressed = pressed.Value };
        Godot.Input.ParseInputEvent(e);
        await InputProbe.Wait(host, 3);
    }

    private static async System.Threading.Tasks.Task Click(Node host, Vector2 client)
    {
        await Mouse_(host, client, null);
        await Mouse_(host, client, true);
        await Mouse_(host, client, false);
        // Past the double-click time, so the next click is its own.
        await System.Threading.Tasks.Task.Delay(420);
    }

    private static async System.Threading.Tasks.Task Clicks(Node host, World world, string label)
    {
        var gump = new TestGump(world);
        UIManager.Add(gump);
        await InputProbe.Wait(host, 15);
        float s = GumpPresentation.Scale(gump);
        var missed = new List<string>();
        int tried = 0;

        foreach ((string corner, Vector2 at) in Corners(gump.Button))
        {
            int before = gump.Clicked;
            await Click(host, at);
            tried++;
            if (gump.Clicked != before + 1) missed.Add("button " + corner);
        }

        foreach ((string corner, Vector2 at) in Corners(gump.Box))
        {
            bool before = gump.Box.IsChecked;
            await Click(host, at);
            tried++;
            if (gump.Box.IsChecked == before) missed.Add("box " + corner);
        }

        foreach ((string corner, Vector2 at) in Corners(gump.Slider))
        {
            gump.Slider.Value = 50;
            await Click(host, at);
            tried++;
            bool left = corner.EndsWith("left");
            if (left ? gump.Slider.Value >= 20 : gump.Slider.Value <= 80) missed.Add($"slider {corner} {gump.Slider.Value}");
        }

        foreach ((string corner, Vector2 at) in Corners(gump.Text))
        {
            UIManager.KeyboardFocusControl = null;
            await Click(host, at);
            tried++;
            if (UIManager.KeyboardFocusControl != gump.Text) missed.Add("text " + corner);
        }

        foreach ((string corner, Vector2 at) in Corners(gump.List))
        {
            var before = new HashSet<Gump>(Each());
            await Click(host, at);
            tried++;
            bool opened = false;

            foreach (Gump g in new List<Gump>(Each()))
            {
                if (!before.Contains(g) && !g.IsDisposed)
                {
                    opened = true;
                    g.Dispose();
                }
            }

            if (!opened) missed.Add("list " + corner);
            await InputProbe.Wait(host, 5);
        }

        Check($"clicks land where drawn, {label} (window {s:0.00}x, {tried} clicks)", missed.Count == 0, string.Join(", ", missed));
        gump.Dispose();
        await InputProbe.Wait(host, 5);
    }

    private static async System.Threading.Tasks.Task Replies(Node host, World world, Profile profile)
    {
        var replies = new List<string>();

        foreach (int percent in new[] { 100, 200 })
        {
            profile.LargerUi = true;
            profile.LargerUiWindows = percent;
            var gump = new TestGump(world, 0x7E57);
            UIManager.Add(gump);
            await InputProbe.Wait(host, 15);
            gump.Box.IsChecked = true;
            byte[] sent = null;
            NetClient.Tap = bytes =>
            {
                if (bytes.Length > 0 && bytes[0] == 0xB1) sent = bytes;
            };
            Point drawn = GumpPresentation.ToScreen(gump.Button, new Point(gump.Button.ScreenCoordinateX + 60, gump.Button.ScreenCoordinateY + 12));
            await Click(host, new Vector2(drawn.X, drawn.Y));
            NetClient.Tap = null;
            replies.Add(sent == null ? "" : Convert.ToHexString(sent));
            gump.Dispose();
            await InputProbe.Wait(host, 10);
        }

        Check("a shard window's reply is byte for byte the same at 100% and 200%",
            replies[0].Length > 0 && replies[0] == replies[1], $"{replies[0]} / {replies[1]}");
        profile.LargerUi = false;
    }

    private static async System.Threading.Tasks.Task Monitors(Node host, World world, Profile profile)
    {
        profile.LargerUi = false;
        await SetScale(host, 96);
        var gump = new TestGump(world) { X = 600, Y = 300 };
        UIManager.Add(gump);
        await InputProbe.Wait(host, 10);

        await SetScale(host, 144);
        Check("a window keeps its place on a monitor at another scale", !OperatingSystem.IsWindows() || gump.X == 400 && gump.Y == 200,
            $"{gump.X},{gump.Y}");

        // Held on the ground beside the window, so nothing is dragged by the probe itself.
        var empty = new Vector2(20, 400);
        await Mouse_(host, empty, null);
        await Mouse_(host, empty, true);
        DisplayScale.PretendDpi = 96;
        Client.Game.InvalidateDisplayScale();
        await InputProbe.Wait(host, 45);
        Check("nothing changes size while a button is held", Math.Abs(Client.Game.DpiScale - (OperatingSystem.IsWindows() ? 1.5f : Client.Game.DpiScale)) < 0.01f,
            $"{Client.Game.DpiScale}");
        await Mouse_(host, empty, false);
        await InputProbe.Wait(host, 45);
        Check("and it is taken up on release", !OperatingSystem.IsWindows() || gump.X == 600 && gump.Y == 300, $"{gump.X},{gump.Y}");
        gump.Dispose();
    }

    private static async System.Threading.Tasks.Task Question(Node host, World world, Profile profile, string folder)
    {
        DisplayScale.PretendDpi = 96;
        Client.Game.InvalidateDisplayScale();
        DisplayServer.WindowSetSize(new Vector2I(2560, 1440));
        await InputProbe.Wait(host, 60);
        profile.LargerUi = null;
        profile.LargerUiWindows = 0;
        Settings.GlobalSettings.LargerUiAnswer = null;

        UiScale.MayAsk = false;
        LargerUiAskGump.Offer(world);
        Check("no question in a scripted run", UIManager.GetGump<LargerUiAskGump>() == null);

        if (DisplayServer.ScreenGetSize().Y < 1440)
        {
            GD.Print("[GUO] ui size probe: the question was not checked; this screen is below 1440p");

            return;
        }

        UiScale.MayAsk = true;
        LargerUiAskGump.Offer(world);
        await InputProbe.Wait(host, 30);
        LargerUiAskGump ask = UIManager.GetGump<LargerUiAskGump>();
        Check("the question shows on a large screen, already drawn larger",
            ask != null && GumpPresentation.Scale(ask) == 1.25f, ask == null ? "not shown" : $"{GumpPresentation.Scale(ask)}");

        if (ask == null)
        {
            return;
        }

        if (!string.IsNullOrEmpty(folder))
        {
            System.IO.Directory.CreateDirectory(folder);
            host.GetViewport().GetTexture().GetImage().SavePng(System.IO.Path.Combine(folder, "guo_uiscale_question_1440p.png"));
        }

        NiceButton yes = null;

        foreach (Control c in ask.Children)
        {
            if (c is NiceButton { ButtonParameter: 1 } b) yes = b;
        }

        Point drawn = GumpPresentation.ToScreen(yes, new Point(yes.ScreenCoordinateX + yes.Width / 2, yes.ScreenCoordinateY + yes.Height / 2));
        await Click(host, new Vector2(drawn.X, drawn.Y));
        Check("Yes is remembered and turns it on",
            Settings.GlobalSettings.LargerUiAnswer == true && UiScale.Chosen(profile) && ask.IsDisposed);

        LargerUiAskGump.Offer(world);
        Check("it is not asked again", UIManager.GetGump<LargerUiAskGump>() == null);
        UiScale.MayAsk = false;
    }

    private static async System.Threading.Tasks.Task Shots(Node host, World world, Profile profile, string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        GameActions.OpenPaperdoll(world, world.Player);
        await InputProbe.Wait(host, 30);
        var sample = new TestGump(world) { X = 520, Y = 60 };
        UIManager.Add(sample);

        foreach ((int w, int h) in new[] { (1920, 1080), (2560, 1440), (3840, 2160) })
        {
            foreach (bool on in new[] { false, true })
            {
                profile.LargerUi = on;
                profile.LargerUiWindows = profile.LargerUiBars = profile.LargerUiContainers = 0;
                DisplayScale.PretendDpi = 0;
                DisplayScale.Override = on;
                Client.Game.InvalidateDisplayScale();
                DisplayServer.WindowSetSize(new Vector2I(w, h));
                DisplayServer.WindowSetPosition(Vector2I.Zero);
                await InputProbe.Wait(host, 90);
                world.Player.AddMessage(Game.Data.MessageType.Regular, "Text over the world", 3, 0x44, true, Game.Data.TextType.OBJECT);
                await InputProbe.Wait(host, 30);
                Image image = host.GetViewport().GetTexture().GetImage();
                string path = System.IO.Path.Combine(folder, $"guo_uiscale_{h}p_{(on ? "on" : "off")}.png");
                image.SavePng(path);
                Check($"picture {w}x{h} {(on ? "on" : "off")}", true,
                    $"{image.GetWidth()}x{image.GetHeight()}, dpi scale {Client.Game.DpiScale:0.00}, windows {GumpPresentation.Scale(sample):0.00}x");
            }
        }

        DisplayScale.Override = true;
        sample.Dispose();

        profile.LargerUi = false;
        DisplayScale.PretendDpi = 96;
        Client.Game.InvalidateDisplayScale();
        DisplayServer.WindowSetSize(new Vector2I(1280, 720));
        await InputProbe.Wait(host, 60);
        GameActions.OpenSettings(world, 3);
        await InputProbe.Wait(host, 45);
        host.GetViewport().GetTexture().GetImage().SavePng(System.IO.Path.Combine(folder, "guo_uiscale_options_720p.png"));
    }
}
