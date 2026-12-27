#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using Godot;

/// <summary>
/// The drawing board of the map maker: paint land on sea by hand, or start from a picture. What it shows is what the map maker reads:
/// two colours, land and sea.
/// </summary>
[Tool]
internal sealed partial class MapGenDrawing : VBoxContainer
{
    public Action Changed;

    private const int LongSide = 512, MaxUndo = 30;
    private static readonly Color Land = new("7aa257"), Sea = new("18345f");
    private readonly Stack<byte[]> _undo = new(), _redo = new();
    private readonly Board _board;
    private readonly Button _undoButton, _redoButton;
    private readonly SegmentedChoice _tool;
    private readonly HSlider _size;
    private byte[] _land;
    private int _w, _h;
    private Vector2? _last;
    private ImageTexture _texture;
    private EditorFileDialog _dialog;

    public bool HasLand => _land != null && Array.IndexOf(_land, (byte)255) >= 0;
    public Texture2D Picture => _texture;
    internal Vector2I GridSize => new(_w, _h);

    public MapGenDrawing()
    {
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        var bar = new HFlowContainer();
        _tool = new SegmentedChoice { GroupName = "Brush", TooltipText = "The right mouse button always paints the other one." };
        _tool.AddItem("Land");
        _tool.AddItem("Sea");
        _tool.AddItem("Fill");
        _tool.Select(0);
        bar.AddChild(_tool);
        bar.AddChild(new Label { Text = "  Brush size" });
        _size = new HSlider { MinValue = 2, MaxValue = 70, Value = 24, CustomMinimumSize = new Vector2(130, 0), SizeFlagsVertical = SizeFlags.ShrinkCenter, AccessibilityName = "Brush size", TooltipText = "Also: the mouse wheel over the drawing" };
        _size.ValueChanged += _ => _board.QueueRedraw();
        bar.AddChild(_size);
        _undoButton = Action("Undo", () => Step(_undo, _redo));
        _redoButton = Action("Redo", () => Step(_redo, _undo));
        bar.AddChild(_undoButton);
        bar.AddChild(_redoButton);
        bar.AddChild(Action("Clear", () => { Remember(); Array.Clear(_land); Refresh(); }));
        bar.AddChild(Action("Open a picture...", Pick));
        AddChild(bar);
        _board = new Board(this) { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, AccessibilityName = "Drawing" };
        AddChild(_board);
        AddChild(new Label { Text = "Paint where land should be. The map maker adds the coastline, mountains and rivers.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        SetShape(new Vector2I(1024, 1024));
    }

    private static Button Action(string text, Action pressed)
    {
        var button = new Button { Text = text };
        button.Pressed += pressed;
        return button;
    }

    /// <summary>Gives the board the map's proportions; what is drawn is stretched along.</summary>
    public void SetShape(Vector2I map)
    {
        int w = Math.Max(64, map.X >= map.Y ? LongSide : LongSide * map.X / map.Y), h = Math.Max(64, map.Y >= map.X ? LongSide : LongSide * map.Y / map.X);
        if (w == _w && h == _h) return;
        var next = new byte[w * h];
        if (_land != null)
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) next[y * w + x] = _land[y * _h / h * _w + x * _w / w];
        (_land, _w, _h) = (next, w, h);
        _undo.Clear();
        _redo.Clear();
        _texture = null;
        Refresh();
    }

    /// <summary>Reads a picture the way the map maker does: light is land, dark or see-through is sea. Null, or why it cannot.</summary>
    public string Open(string path)
    {
        using var image = new Image();
        if (image.Load(path) != Error.Ok || image.IsEmpty()) return $"{Path.GetFileName(path)} could not be read as a picture.";
        if (image.IsCompressed()) image.Decompress();
        image.Convert(Image.Format.Rgba8);
        image.Resize(_w, _h, Image.Interpolation.Bilinear);
        byte[] px = image.GetData();
        Remember();
        for (int i = 0; i < _land.Length; i++)
            _land[i] = (px[i * 4] * 0.299f + px[i * 4 + 1] * 0.587f + px[i * 4 + 2] * 0.114f) * px[i * 4 + 3] / 255f > 127 ? (byte)255 : (byte)0;
        Refresh();
        return HasLand ? null : $"{Path.GetFileName(path)} has no light areas, so there is no land yet. Paint some, or pick another picture.";
    }

    /// <summary>Writes the drawing for the map maker and returns its path.</summary>
    public string Save(string folder)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "drawing.png");
        using var image = Image.CreateFromData(_w, _h, false, Image.Format.L8, _land);
        if (image.SavePng(path) != Error.Ok) throw new IOException($"the drawing could not be written to {folder}");
        return path;
    }

    private void Pick()
    {
        if (_dialog == null)
        {
            _dialog = new EditorFileDialog { FileMode = EditorFileDialog.FileModeEnum.OpenFile, Access = EditorFileDialog.AccessEnum.Filesystem, Title = "Open a picture of the land" };
            _dialog.AddFilter("*.png, *.jpg, *.jpeg, *.bmp, *.webp", "Pictures");
            _dialog.FileSelected += path => { if (Open(path) is { } why) SearchContext.Toast(why, EditorToaster.Severity.Warning); };
            AddChild(_dialog);
        }
        _dialog.PopupCenteredRatio(0.6f);
    }

    private void Remember()
    {
        _undo.Push((byte[])_land.Clone());
        _redo.Clear();
        if (_undo.Count <= MaxUndo) return;
        byte[][] kept = _undo.ToArray();
        _undo.Clear();
        for (int i = MaxUndo - 1; i >= 0; i--) _undo.Push(kept[i]);
    }

    private void Step(Stack<byte[]> from, Stack<byte[]> to)
    {
        if (from.Count == 0) return;
        to.Push(_land);
        _land = from.Pop();
        Refresh();
    }

    private void Refresh()
    {
        var px = new byte[_land.Length * 3];
        for (int i = 0; i < _land.Length; i++)
        {
            Color c = _land[i] > 0 ? Land : Sea;
            (px[i * 3], px[i * 3 + 1], px[i * 3 + 2]) = ((byte)c.R8, (byte)c.G8, (byte)c.B8);
        }
        using var image = Image.CreateFromData(_w, _h, false, Image.Format.Rgb8, px);
        if (_texture == null) _texture = ImageTexture.CreateFromImage(image);
        else _texture.Update(image);
        if (_undoButton != null) (_undoButton.Disabled, _redoButton.Disabled) = (_undo.Count == 0, _redo.Count == 0);
        _board?.QueueRedraw();
        Changed?.Invoke();
    }

    /// <summary>A round brush stroke in drawing cells (also for the smoke check).</summary>
    internal void Stroke(Vector2 from, Vector2 to, float radius, bool land)
    {
        int steps = Math.Max(1, (int)(from.DistanceTo(to) / Math.Max(1, radius * 0.4f)));
        for (int s = 0; s <= steps; s++)
        {
            Vector2 at = from.Lerp(to, s / (float)steps);
            for (int y = Math.Max(0, (int)(at.Y - radius)); y <= Math.Min(_h - 1, (int)(at.Y + radius)); y++)
            for (int x = Math.Max(0, (int)(at.X - radius)); x <= Math.Min(_w - 1, (int)(at.X + radius)); x++)
                if (new Vector2(x, y).DistanceSquaredTo(at) <= radius * radius) _land[y * _w + x] = land ? (byte)255 : (byte)0;
        }
        Refresh();
    }

    private void Fill(Vector2I at, bool land)
    {
        byte to = land ? (byte)255 : (byte)0, was = _land[at.Y * _w + at.X];
        if (was == to) return;
        var open = new Stack<int>();
        open.Push(at.Y * _w + at.X);
        while (open.Count > 0)
        {
            int i = open.Pop();
            if (_land[i] != was) continue;
            _land[i] = to;
            int x = i % _w;
            if (x > 0) open.Push(i - 1);
            if (x < _w - 1) open.Push(i + 1);
            if (i >= _w) open.Push(i - _w);
            if (i < _land.Length - _w) open.Push(i + _w);
        }
        Refresh();
    }

    private sealed partial class Board : Control
    {
        private readonly MapGenDrawing _d;
        private Vector2? _pointer;

        public Board(MapGenDrawing d)
        {
            _d = d;
            ClipContents = true;
            FocusMode = FocusModeEnum.Click;
            TextureFilter = TextureFilterEnum.Nearest;
            MouseExited += () => { _pointer = null; QueueRedraw(); };
        }

        private float Cell => Math.Min(Size.X / _d._w, Size.Y / _d._h) * 0.97f;
        private Vector2 Origin => (Size - new Vector2(_d._w, _d._h) * Cell) / 2;

        public override void _Draw()
        {
            DrawRect(new Rect2(Origin, new Vector2(_d._w, _d._h) * Cell).Grow(1), new Color(1, 1, 1, 0.25f), false, 1);
            if (_d._texture != null) DrawTextureRect(_d._texture, new Rect2(Origin, new Vector2(_d._w, _d._h) * Cell), false);
            if (!_d.HasLand)
            {
                const string hint = "Hold the mouse button and draw";
                Font font = GetThemeFont("main", "EditorFonts");
                int size = GetThemeFontSize("main_size", "EditorFonts") + 4;
                Vector2 text = font.GetStringSize(hint, fontSize: size);
                DrawString(font, (Size - text) / 2, hint, fontSize: size, modulate: new Color(1, 1, 1, 0.7f));
            }
            if (_pointer is { } p && _d._tool.Selected != 2) DrawArc(p, (float)_d._size.Value * Cell, 0, Mathf.Tau, 48, Colors.White, 1.5f, true);
        }

        public override void _GuiInput(InputEvent e)
        {
            if (e is not InputEventMouse m) return;
            _pointer = m.Position;
            QueueRedraw();
            Vector2 at = (m.Position - Origin) / Cell;
            if (e is InputEventMouseButton b)
            {
                if (b.Pressed && b.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown) { _d._size.Value += b.ButtonIndex == MouseButton.WheelUp ? 3 : -3; AcceptEvent(); return; }
                if (b.ButtonIndex is not (MouseButton.Left or MouseButton.Right)) return;
                _d._last = null;
                if (b.Pressed)
                {
                    GrabFocus();
                    bool inside = at.X >= 0 && at.Y >= 0 && at.X < _d._w && at.Y < _d._h;
                    if (_d._tool.Selected == 2) { if (inside) { _d.Remember(); _d.Fill((Vector2I)at, b.ButtonIndex == MouseButton.Left); } }
                    else { _d.Remember(); _d.Stroke(at, at, (float)_d._size.Value, Paints(b.ButtonIndex == MouseButton.Right)); _d._last = at; }
                }
                AcceptEvent();
            }
            else if (_d._last is { } from)
            {
                _d.Stroke(from, at, (float)_d._size.Value, Paints((m.ButtonMask & MouseButtonMask.Right) != 0));
                _d._last = at;
                AcceptEvent();
            }
        }

        private bool Paints(bool other) => (_d._tool.Selected == 0) != other;
    }
}
#endif
