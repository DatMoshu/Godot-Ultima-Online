// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): not in ClassicUO. Asked once on large screens. ADR-0063.
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using GUO.Game.UI.Gumps;
using GUO.Assets;

namespace GUO.Platform;

/// <summary>
/// "Larger windows and text?", with the larger size already on screen behind
/// and around the question, so the answer is about something the player sees.
/// </summary>
internal sealed class LargerUiAskGump : Gump
{
    private const int W = 340, H = 130;

    public LargerUiAskGump(World world) : base(world, 0, 0)
    {
        CanMove = true;
        CanCloseWithRightClick = false;
        CanCloseWithEsc = false;
        Width = W;
        Height = H;
        X = (Client.Game.ClientBounds.Width - W) / 2;
        Y = (Client.Game.ClientBounds.Height - H) / 3;
        LayerOrder = UILayer.Over;

        Add(new AlphaBlendControl(0.9f) { Width = W, Height = H });
        Add(new Label("Larger windows and text?", true, 0x0481, W - 20, 1, FontStyle.BlackBorder, TEXT_ALIGN_TYPE.TS_CENTER) { X = 10, Y = 12 });
        Add(new Label("This is how it looks. You can change it in Options.", true, 0xFFFF, W - 20, 1, FontStyle.BlackBorder, TEXT_ALIGN_TYPE.TS_CENTER) { X = 10, Y = 44 });
        Add(new NiceButton(40, 90, 110, 24, ButtonAction.Activate, "Yes") { ButtonParameter = 1, IsSelectable = false });
        Add(new NiceButton(W - 150, 90, 110, 24, ButtonAction.Activate, "No") { ButtonParameter = 2, IsSelectable = false });
    }

    public override GumpType GumpType => GumpType.None;

    /// <summary>Show the question if this start is one that should.</summary>
    public static void Offer(World world)
    {
        if (!UiScale.ShouldAsk())
        {
            return;
        }

        UiScale.Preview = true;
        UIManager.Add(new LargerUiAskGump(world));
    }

    public override void OnButtonClick(int buttonID)
    {
        Settings.GlobalSettings.LargerUiAnswer = buttonID == 1;
        Settings.GlobalSettings.Save();
        Dispose();
    }

    public override void Dispose()
    {
        UiScale.Preview = false;
        base.Dispose();
    }
}
