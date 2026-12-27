#if TOOLS
// SPDX-License-Identifier: BSD-2-Clause
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Godot;
using GUO.Game.GameObjects;

/// <summary>
/// The god view as the game looks: the World tab's own view, borrowed while this is in front, with the server's players, creatures
/// and items standing in it. The bridge is asked several times a second for what is in sight, so people walk rather than jump.
/// Looking never moves anyone and tells the server nothing.
/// </summary>
[Tool]
internal sealed partial class GameView : Control
{
    private const double PollSeconds = 0.3;
    private const long LostAnswerMs = 3000;

    private readonly GodViewPanel _god;
    private readonly TextureRect _holder;
    private readonly Control _marks;
    private readonly Label _message;
    private WorldView _lender;
    private WorldHost _host;
    private CellGeometry _geometry;
    private (int Facet, int X, int Y)? _at;
    private List<LiveMobile> _mobiles = new();
    private List<LiveItem> _items = new();
    private double _pollClock;
    private long _askedAt;
    private int _req, _waiting;
    private bool _askItems, _roofs = true;
    private Vector2 _drag, _pressAt;
    private bool _pressed, _dragged;
    private uint? _hover;
    private string _failed;

    /// <summary>The World tab, which owns the game view.</summary>
    public Func<WorldView> World { get; set; }

    /// <summary>Raised when the view stands somewhere else.</summary>
    public event Action Moved;

    /// <summary>The server's characters in sight at the last answer.</summary>
    public int MobilesInSight => _mobiles.Count;

    public bool Showing => _host != null;

    /// <summary>The cell in the middle of the view, or null before there is one.</summary>
    public Vector2I? Middle => _at is { } a ? new Vector2I(a.X, a.Y) : null;

    public bool Roofs
    {
        get => _roofs;
        set
        {
            _roofs = value;
            if (_host != null) _host.ShowRoofs = value;
        }
    }

    public GameView() : this(null) { }

    internal GameView(GodViewPanel god)
    {
        _god = god;
        ClipContents = true;
        _holder = new TextureRect { MouseFilter = MouseFilterEnum.Stop, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, FocusMode = FocusModeEnum.All, TextureFilter = TextureFilterEnum.Nearest };
        _holder.GuiInput += OnInput;
        AddChild(_holder);
        _holder.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _marks = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _marks.Draw += DrawMarks;
        AddChild(_marks);
        _marks.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _message = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(_message);
        _message.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    /// <summary>Stands the view on a cell of the watched facet.</summary>
    public void LookAt(int x, int y)
    {
        _at = (_god.Facet, x, y);
        if (_host != null) _host.GoTo(_god.Facet, x, y);
        Moved?.Invoke();
    }

    /// <summary>Gives the game view back to the World tab.</summary>
    public void Release()
    {
        if (_host == null) return;
        (_host, _geometry) = (null, null);
        _holder.Texture = null;
        _mobiles = new();
        _items = new();
        if (IsInstanceValid(_lender)) _lender.TakeBack();
        _lender = null;
    }

    /// <summary>The link closed: nobody is known to be here any more.</summary>
    public void OnClosed()
    {
        _mobiles = new();
        _items = new();
        _waiting = 0;
        if (_host != null) LiveObjects.Clear(_host.World);
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
        {
            Release();
            return;
        }

        // The World tab came to the front, or was rebuilt, and took its view back.
        if (_host != null && (!IsInstanceValid(_lender) || !_lender.Lent)) (_host, _lender) = (null, null);
        if (_failed != null || _god.Facet < 0)
        {
            Say(_failed ?? "Connecting to the server's map...");
            return;
        }

        if (_host == null && !Borrow()) return;
        if (_at is not { } at || at.Facet != _god.Facet)
        {
            // Start where somebody is; an empty stretch of land says little.
            Vector2I first = _god.Somewhere();
            LookAt(first.X, first.Y);
        }

        if (_god.Following is uint followed && Where(followed) is { } there && (there.X != _at.Value.X || there.Y != _at.Value.Y)) LookAt(there.X, there.Y);
        Poll(delta);
        var size = (Vector2I)_holder.Size;
        if (size.X < 8 || size.Y < 8) return;
        _lender.FitTo(size);
        Vector2 local = _holder.GetLocalMousePosition();
        bool over = new Rect2(Vector2.Zero, _holder.Size).HasPoint(local) && !_god.OverCorner(GetGlobalMousePosition());
        try
        {
            LiveObjects.Animate();
            _host.Draw(_lender.Canvas, size, over ? (Vector2I)local : null);
        }
        catch (Exception e)
        {
            GD.PrintErr($"[GUO editor] admin game view: {e}");
            _failed = $"The game view stopped: {e.Message}\nThe map still works.";
            Release();
            return;
        }

        _hover = over && _host.Picked is Mobile m && m != _host.World.Player ? m.Serial : null;
        _geometry = CellGeometry.From(_host);
        Say(null);
        _marks.QueueRedraw();
    }

    private bool Borrow()
    {
        _lender = World?.Invoke();
        string problem = null;
        WorldHost host = _lender?.LendTo(_holder, out problem);
        if (host == null)
        {
            _lender = null;
            Say(problem ?? "The game view is not ready yet.");
            return false;
        }

        _host = host;
        _host.ShowRoofs = _roofs;
        _holder.Texture = _lender.Picture;
        LiveObjects.Clear(_host.World);
        LiveObjects.Smooth = true;
        if (_at is { } a && a.Facet == _god.Facet) _host.GoTo(a.Facet, a.X, a.Y);
        return true;
    }

    private void Say(string text)
    {
        _message.Text = text ?? "";
        _marks.Visible = text == null;
    }

    // One question at a time: who is in sight, then what lies there.
    private void Poll(double delta)
    {
        _pollClock += delta;
        long now = System.Environment.TickCount64;
        if (_pollClock < PollSeconds / 2 || (_waiting != 0 && now - _askedAt < LostAnswerMs) || _at is not { } at) return;
        _pollClock = 0;
        _askItems = !_askItems;
        int reach = Math.Clamp(_geometry?.Range ?? 40, 24, 500);
        var ask = new JsonObject
        {
            ["op"] = _askItems ? "items" : "mobiles", ["req"] = ++_req, ["facet"] = at.Facet,
            ["x0"] = Math.Max(0, at.X - reach), ["y0"] = Math.Max(0, at.Y - reach), ["x1"] = at.X + reach, ["y1"] = at.Y + reach,
        };
        if (_god.Send?.Invoke(ask) != true) return;
        _waiting = _req;
        _askedAt = now;
    }

    /// <summary>A "mobiles" or "items" answer.</summary>
    public void Handle(JsonNode msg)
    {
        _waiting = 0;
        if (_host == null || (bool?)msg["ok"] != true || (int?)msg["facet"] != _god.Facet) return;
        if ((string)msg["op"] == "items")
        {
            _items = ShardLink.ToItems(msg);
            return;
        }

        _mobiles = ShardLink.ToMobiles(msg);
        LiveObjects.Sync(_host.World, _god.Facet, _mobiles, _items);
    }

    // Where a character is now: in the view it is known several times a second, on the map once.
    private Vector2I? Where(uint serial)
    {
        if (LiveObjects.Find(serial) is { IsDestroyed: false } m) return new Vector2I(m.X, m.Y);
        return _god.Rows.TryGetValue(serial, out JsonObject r) ? new Vector2I((int)r["x"], (int)r["y"]) : null;
    }

    private void OnInput(InputEvent e)
    {
        if (_host == null) return;
        switch (e)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp }:
                _host.Scene.Camera.ZoomIn();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown }:
                _host.Scene.Camera.ZoomOut();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right or MouseButton.Middle } b:
                if (b.Pressed)
                {
                    _holder.GrabFocus();
                    (_pressed, _dragged, _pressAt, _drag) = (true, false, b.Position, Vector2.Zero);
                }
                else
                {
                    if (_pressed && !_dragged && b.ButtonIndex == MouseButton.Left) Pick(b.Position);
                    _pressed = false;
                }

                break;
            case InputEventMouseMotion m when _pressed:
                if (!_dragged && m.Position.DistanceTo(_pressAt) > 4) _dragged = true;
                if (_dragged) Pan(m.Relative);
                break;
            case InputEventKey { Pressed: true } k:
                (int dx, int dy) = k.Keycode switch
                {
                    Key.Up => (-1, -1), Key.Down => (1, 1), Key.Left => (-1, 1), Key.Right => (1, -1), _ => (0, 0),
                };
                if (dx == 0) return;
                int by = k.ShiftPressed ? 8 : 2;
                LookAt(_host.X + dx * by, _host.Y + dy * by);
                break;
            default:
                return;
        }

        _holder.AcceptEvent();
    }

    private void Pan(Vector2 relative)
    {
        _drag -= relative * _host.Scene.Camera.Zoom;
        int dx = (int)((_drag.X + _drag.Y) / 44f), dy = (int)((_drag.Y - _drag.X) / 44f);
        if (dx == 0 && dy == 0) return;
        _drag -= new Vector2((dx - dy) * 22f, (dx + dy) * 22f);
        LookAt(_host.X + dx, _host.Y + dy);
    }

    // The character under the pointer, or the nearest mark within a few pixels.
    private void Pick(Vector2 at)
    {
        uint? best = _hover;
        float near = Px(14);
        if (best == null && _geometry != null)
        {
            foreach (GodViewPanel.Mark m in _god.Marks)
            {
                if (!InSight(m) || !_god.Shown(m.Kind)) continue;
                float d = Foot(m).DistanceTo(at);
                if (d < near) (near, best) = (d, m.Serial);
            }
        }

        _god.Choose(best);
    }

    private bool InSight(GodViewPanel.Mark m) =>
        Math.Abs(m.X - _geometry.CentreX) <= _geometry.Range && Math.Abs(m.Y - _geometry.CentreY) <= _geometry.Range;

    // The middle of the tile it stands on, mid-step where the client draws it mid-step.
    private Vector2 Foot(GodViewPanel.Mark m)
    {
        if (LiveObjects.Find(m.Serial) is not { IsDestroyed: false } live) return _geometry.Project(m.X + 0.5f, m.Y + 0.5f, m.Z);
        return _geometry.Project(live.X + 0.5f, live.Y + 0.5f, live.Z) + new Vector2(live.Offset.X, live.Offset.Y - live.Offset.Z) / _geometry.Zoom;
    }

    private void DrawMarks()
    {
        if (_geometry == null) return;
        Font font = GetThemeDefaultFont();
        int text = Px(12);
        float tile = 22f / _geometry.Zoom;
        bool far = _geometry.Zoom > 2.5f;   // people are a few pixels tall: mark them
        foreach (GodViewPanel.Mark m in _god.Marks)
        {
            if (!InSight(m)) continue;
            bool chosen = _god.Selected == m.Serial;
            if (!_god.Shown(m.Kind) && !chosen) continue;
            Vector2 foot = Foot(m);
            if (!new Rect2(Vector2.Zero, Size).Grow(80).HasPoint(foot)) continue;
            if (chosen)
            {
                Vector2[] ring = { foot - new Vector2(0, tile), foot + new Vector2(tile, 0), foot + new Vector2(0, tile), foot - new Vector2(tile, 0), foot - new Vector2(0, tile) };
                _marks.DrawPolyline(ring, GodViewPanel.Outline, Px(4));
                _marks.DrawPolyline(ring, GodViewPanel.SelectColour, Px(2));
            }

            if (m.Kind == "spawner")
            {
                var box = new Rect2(foot - Vector2.One * Px(4), Vector2.One * Px(8));
                _marks.DrawRect(box.Grow(Px(1)), GodViewPanel.Outline, false, Px(1));
                _marks.DrawRect(box, m.Colour, false, Px(1));
            }
            else if (far)
            {
                int side = m.Kind == "player" ? Px(7) : Px(4);
                var dot = new Rect2((foot - Vector2.One * side / 2).Floor(), Vector2.One * side);
                _marks.DrawRect(dot.Grow(Px(1)), GodViewPanel.Outline);
                _marks.DrawRect(dot, m.Colour);
            }

            // Players carry their name; anything else says it when pointed at or picked.
            if (m.Kind != "player" && !chosen && _hover != m.Serial) continue;
            float width = font.GetStringSize(m.Name, HorizontalAlignment.Left, -1, text).X;
            Vector2 line = (foot + new Vector2(-width / 2, m.Kind == "spawner" || far ? -Px(9) : -86f / _geometry.Zoom)).Floor();
            _marks.DrawStringOutline(font, line, m.Name, HorizontalAlignment.Left, -1, text, Px(4), GodViewPanel.Outline);
            _marks.DrawString(font, line, m.Name, HorizontalAlignment.Left, -1, text, m.Colour);
        }
    }

    /// <summary>The corners of what is in view, in cells, or null.</summary>
    public Vector2[] Frame()
    {
        if (_geometry is not { } g) return null;
        Vector2 Cell(float x, float y)
        {
            (float cx, float cy) = g.CellAt(new Vector2(x, y), g.CentreZ);
            return new Vector2(cx, cy);
        }

        return new[] { Cell(0, 0), Cell(g.Width, 0), Cell(g.Width, g.Height), Cell(0, g.Height), Cell(0, 0) };
    }

    private static int Px(int size) => (int)Math.Round(size * EditorInterface.Singleton.GetEditorScale());
}
#endif
