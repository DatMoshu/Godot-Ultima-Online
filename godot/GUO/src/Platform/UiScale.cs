// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): not in ClassicUO. Larger windows and text, per kind, off by default. ADR-0063.
using System;
using Godot;
using GUO.Configuration;
using GUO.Game.Scenes;
using GUO.Game.UI.Controls;
using GUO.Game.UI.Gumps;

namespace GUO.Platform;

internal enum UiKind
{
    Windows,
    Containers,
    Bars,
    Tooltips,
    WorldText
}

/// <summary>
/// The one place that decides how much larger than the rest of the interface a
/// kind of window or text is drawn. 1 means as before. The world, the packets
/// and every coordinate a shard sends or receives are unaffected.
/// </summary>
internal static class UiScale
{
    public const float Min = 0.75f, Max = 3f;

    private static ulong _frame = ulong.MaxValue;
    private static float _auto = 1f;

    /// <summary>
    /// The automatic factor: 100% up to 1080p, 125% at 1440p, 200% at 4K, less
    /// what <paramref name="applied"/> (DpiScale) already does, in steps of 25%.
    /// </summary>
    public static float Automatic(int shorterSide, float applied)
    {
        float total = shorterSide >= 2160 ? 2f : shorterSide >= 1440 ? 1.25f : 1f;
        float extra = total / Math.Max(0.1f, applied);
        return Math.Clamp(MathF.Round(extra * 4f) / 4f, 1f, Max);
    }

    /// <summary>A saved percentage as a factor; 0 is automatic.</summary>
    public static float Factor(int percent, int shorterSide, float applied) =>
        percent > 0 ? Math.Clamp(percent / 100f, Min, Max) : Automatic(shorterSide, applied);

    /// <summary>The first-start question shows the larger size while it is up.</summary>
    public static bool Preview { get; set; }

    /// <summary>Set by Main for a run a person is at: never scripted or driven by an agent.</summary>
    public static bool MayAsk { get; set; }

    /// <summary>The profile's own choice, else the answer to the first-start question, else off.</summary>
    public static bool Chosen(Profile p) => p?.LargerUi ?? Settings.GlobalSettings.LargerUiAnswer ?? false;

    /// <summary>On in the desktop game only: touch and second screens size their own windows.</summary>
    public static bool Active =>
        (Preview || Chosen(ProfileManager.CurrentProfile)) && ProfileManager.CurrentProfile != null
        && !Input.Touch.TouchInput.Enabled && !Android.DualScreen.ShelfOn
        && Client.Game?.Scene is GameScene;

    /// <summary>Ask on a desktop screen of 1440p or more, once, and only if a yes would change something.</summary>
    public static bool ShouldAsk()
    {
        if (!MayAsk || Settings.GlobalSettings.LargerUiAnswer != null || ProfileManager.CurrentProfile?.LargerUi != null
            || OS.HasFeature("mobile") || OS.HasFeature("web")
            || Input.Touch.TouchInput.Enabled || Android.DualScreen.ShelfOn)
        {
            return false;
        }

        Vector2I screen = DisplayServer.ScreenGetSize(DisplayServer.WindowGetCurrentScreen());

        return Math.Min(screen.X, screen.Y) >= 1440 && Automatic(ShorterSide(), Client.Game.DpiScale) > 1f;
    }

    public static int Percent(Profile p, UiKind kind) => kind switch
    {
        UiKind.Containers => p.LargerUiContainers,
        UiKind.Bars => p.LargerUiBars,
        UiKind.Tooltips => p.LargerUiTooltips,
        UiKind.WorldText => p.LargerUiWorldText,
        _ => p.LargerUiWindows
    };

    public static float For(UiKind kind) =>
        Active ? Factor(Percent(ProfileManager.CurrentProfile, kind), ShorterSide(), Client.Game.DpiScale) : 1f;

    private static int _shorter;

    // Asked for several times per window and frame; the window is measured once a frame.
    private static int ShorterSide()
    {
        ulong frame = Engine.GetProcessFrames();

        if (frame != _frame)
        {
            _frame = frame;
            Vector2I size = DisplayServer.WindowGetSize();
            _shorter = Math.Min(size.X, size.Y);
        }

        return _shorter;
    }

    /// <summary>The factor for a gump, 1 for the ones that are never scaled.</summary>
    public static float Of(Gump g)
    {
        if (g == null || !Active)
        {
            return 1f;
        }

        UiKind kind;

        switch (g)
        {
            // The world itself, a map that is sized instead, and popups that
            // open against their owner.
            case WorldViewportGump:
            case WorldMapGump:
            case ContextMenuShowMenu:
                return 1f;
            case ContainerGump:
            case GridContainerGump:
                kind = UiKind.Containers;
                break;
            case TopBarGump:
            case BuffGump:
            case InfoBarGump:
            case CounterBarGump:
            case AnchorableGump:
                kind = UiKind.Bars;
                break;
            case NameOverheadGump:
                kind = UiKind.WorldText;
                break;
            default:
                kind = UiKind.Windows;
                break;
        }

        return For(kind);
    }
}
