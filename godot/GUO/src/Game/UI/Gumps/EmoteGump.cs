// SPDX-License-Identifier: BSD-2-Clause
using GUO.Assets;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using GUO.Network;
using GUO.Resources;
using Uohd.Dances;

namespace GUO.Game.UI.Gumps;

internal sealed class EmoteGump : Gump
{
    private const int JumpButtonId = 100;
    private readonly (string Action, string Caption)[] _emotes =
    {
        ("bow", ResGeneral.Bow),
        ("salute", ResGeneral.Salute),
        ("lookaround", "Look Around"),
        ("handsonhips", "Hands on Hips")
    };
    private readonly Button[] _buttons;
    private readonly Checkbox _runToggle;
    private readonly Button _jump;
    private readonly ResizePic _panel;
    private readonly Button[] _dances;

    internal EmoteGump(World world) : base(world, 0, 0)
    {
        X = Y = 64;
        CanMove = AcceptMouseInput = CanCloseWithEsc = CanCloseWithRightClick = true;
        Width = 240;
        Height = 122;
        WantUpdateSize = false;
        Add(_panel = new ResizePic(0x13BE) { Width = Width, Height = Height });
        var title = new Label("Emotes", true, 0xFFFF, style: FontStyle.BlackBorder) { Y = 8 };
        title.X = (Width - title.Width) / 2;
        Add(title);
        Add(_runToggle = new Checkbox(0x00D2, 0x00D3, "Run", 1)
        {
            Y = title.Y,
            IsChecked = ProfileManager.CurrentProfile.AlwaysRun
        });
        _runToggle.X = Width - 10 - _runToggle.Width;
        _runToggle.ValueChanged += (_, _) =>
        {
            var profile = ProfileManager.CurrentProfile;
            if (profile.AlwaysRun == _runToggle.IsChecked) return;
            profile.AlwaysRun = _runToggle.IsChecked;
            UIManager.GetGump<OptionsGump>()?.SyncRun();
        };
        _buttons = new Button[_emotes.Length];
        for (int i = 0; i < _emotes.Length; i++)
            _buttons[i] = AddAction(i, _emotes[i].Caption, 10 + i % 2 * 112, 32 + i / 2 * 28, 108);

        _jump = AddAction(JumpButtonId, "Jump", 10, 88, 220);
        _jump.SetTooltip("Turn on \"Space jumps\" in Options, UOHD to jump with Space, or hold Space and click a nearby tile to aim.");
        _dances = [AddAction(DanceWire.TavernReel, "Tavern Reel", 10, 116, 220),
            AddAction(DanceWire.CourtlyPavane, "Courtly Pavane", 10, 144, 220),
            AddAction(DanceWire.TambourineSpin, "Tambourine Spin", 10, 172, 220)];
        UpdateActions();
    }

    private Button AddAction(int id, string caption, int x, int y, int width)
    {
        var button = new Button(id, 0x098D, 0x098D, 0x098D, caption, 1, true, 0, 0x0036)
        {
            X = x, Y = y, Width = width, Height = 24,
            ButtonAction = ButtonAction.Activate, ContainsByBounds = true, FontCenter = true
        };
        Add(button);
        return button;
    }

    public override void Update()
    {
        _runToggle.IsChecked = ProfileManager.CurrentProfile.AlwaysRun;
        UpdateActions();
        base.Update();
    }

    private void UpdateActions()
    {
        var player = World.Player;
        bool ready = player is { IsHuman: true, IsDead: false } &&
            !player.Pathfinder.CanSwimFrom(player.X, player.Y, player.Z);
        foreach (var button in _buttons)
        {
            button.IsEnabled = ready && !player.IsMounted;
            button.Alpha = button.IsEnabled ? 1 : .5f;
        }
        _jump.IsEnabled = ready && player.JumpAvailable;
        _jump.Alpha = _jump.IsEnabled ? 1 : .5f;
        int height = 122;
        foreach (var button in _dances)
        {
            button.IsVisible = NetClient.Socket.PacketsTable?.UsesUohdProtocol == true && player?.HasDance(button.ButtonID) == true;
            if (!button.IsVisible) continue;
            button.Y = height - 6;
            button.IsEnabled = ready && player.CanDance && player.CanStartDanceTravel((byte)button.ButtonID);
            button.Alpha = button.IsEnabled ? 1 : .5f;
            height += 28;
        }
        _panel.Height = Height = height;
    }

    public override void OnButtonClick(int buttonID)
    {
        UpdateActions();
        if ((uint)buttonID < (uint)_emotes.Length && _buttons[buttonID].IsEnabled)
            GameActions.EmoteAction(_emotes[buttonID].Action);
        else if (buttonID == JumpButtonId && _jump.IsEnabled)
            World.Player.RequestJump();
        else if (DanceWire.IsDance(buttonID) && _dances[buttonID - DanceWire.TavernReel] is { IsVisible: true, IsEnabled: true })
            GameActions.EmoteAction(DanceWire.RequestName((byte)buttonID));
    }
}
