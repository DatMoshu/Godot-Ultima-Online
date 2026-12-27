#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

/// <summary>One named place on a generated map.</summary>
internal sealed record MapPlace(string Name, string Rank, Vector2I At, int Buildings)
{
    public int Order => Rank switch { "city" => 0, "town" => 1, "village" => 2, _ => 3 };
}

/// <summary>
/// The map itself: drag to move, wheel to zoom at the pointer, place names lettered on it. Zoomed in, the shaded land gives way to the
/// client's own map colours. It only shows; the tab decides what a pick or a double click does.
/// </summary>
[Tool]
internal sealed partial class MapGenCanvas : Control
{
    public enum Look { Auto, Shaded, Tiles }

    public Action<Vector2I?> Hovered;
    public Action<MapPlace> PlacePicked;
    public Action<Vector2I> Entered;
    public Action ViewChanged;

    private static readonly Color Sea = new("18345f");
    private const float MaxZoom = 24f, CloseFrom = 2.2f, CloseTo = 4.5f;
    private const float AutoLight = 1.55f; // the client's map colours are dark; without this the map dims as it comes closer
    private Texture2D _shaded, _tiles;
    private Vector2 _centre, _goalCentre;
    private float _zoom = 1, _goalZoom = 1;
    private bool _dragging, _moved, _fitted = true;
    private Vector2 _pressed;
    private Vector2I? _mark;
    private MapPlace _under;
    private List<MapPlace> _places = new();
    private readonly List<(Rect2 Box, MapPlace Place)> _hits = new();

    public Vector2I MapSize { get; private set; }
    public bool HasMap => _shaded != null || _tiles != null;
    public float Zoom => _zoom;
    public Vector2I Centre => !HasMap ? Vector2I.Zero : (Vector2I)_centre.Clamp(Vector2.Zero, MapSize - Vector2I.One);
    public Look Mode { get; private set; }

    public MapGenCanvas()
    {
        ClipContents = true;
        FocusMode = FocusModeEnum.All;
        AccessibilityName = "Map";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        MouseExited += () => { Hovered?.Invoke(null); Under(null); };
        Resized += () => { if (_fitted) Fit(false); };
    }

    /// <summary>Shows a map. The view stays where it is when the size is the same and <paramref name="keepView"/> is set.</summary>
    public void Show(Texture2D shaded, Texture2D tiles, Vector2I size, IEnumerable<MapPlace> places, bool keepView = false)
    {
        bool stay = keepView && size == MapSize && HasMap;
        (_shaded, _tiles, MapSize) = (shaded, tiles, size);
        _places = places.OrderBy(p => p.Order).ThenByDescending(p => p.Buildings).ToList();
        _mark = null;
        if (!stay) Fit(false);
        QueueRedraw();
    }

    public void SetLook(Look look) { Mode = look; QueueRedraw(); }

    private float FitZoom => HasMap ? Math.Min(Size.X / MapSize.X, Size.Y / MapSize.Y) * 0.96f : 1;

    public void Fit(bool animate = true)
    {
        if (!HasMap || Size.X < 2 || Size.Y < 2) return;
        Go((Vector2)MapSize / 2, FitZoom, animate);
        _fitted = true;
    }

    /// <summary>Glides to a spot and rings it.</summary>
    public void FlyTo(Vector2I at, float zoom = 5f)
    {
        _mark = at;
        Go(at, Math.Max(zoom, _zoom), true);
    }

    public void ZoomBy(float factor) => ZoomAt(Size / 2, factor);

    private void Go(Vector2 centre, float zoom, bool animate)
    {
        _fitted = false;
        _goalCentre = centre;
        _goalZoom = Math.Clamp(zoom, Math.Min(FitZoom * 0.5f, 1), MaxZoom);
        if (!animate) (_centre, _zoom) = (_goalCentre, _goalZoom);
        SetProcess(animate);
        Changed();
    }

    public override void _Process(double delta)
    {
        float t = 1 - Mathf.Exp(-(float)delta * 9);
        _zoom = Mathf.Exp(Mathf.Lerp(Mathf.Log(_zoom), Mathf.Log(_goalZoom), t));
        _centre = _centre.Lerp(_goalCentre, t);
        if (_centre.DistanceTo(_goalCentre) * _zoom < 0.5f && Math.Abs(_zoom / _goalZoom - 1) < 0.002f)
        {
            (_centre, _zoom) = (_goalCentre, _goalZoom);
            SetProcess(false);
        }
        Changed();
    }

    private void Changed() { QueueRedraw(); ViewChanged?.Invoke(); }

    private Vector2 ToMap(Vector2 at) => (at - Size / 2) / _zoom + _centre;
    private Vector2 ToScreen(Vector2 cell) => ((cell - _centre) * _zoom + Size / 2).Round();

    private void ZoomAt(Vector2 at, float factor)
    {
        if (!HasMap) return;
        Vector2 held = ToMap(at);
        float zoom = Math.Clamp(_zoom * factor, Math.Min(FitZoom * 0.5f, 1), MaxZoom);
        Go(held - (at - Size / 2) / zoom, zoom, false);
    }

    public override void _GuiInput(InputEvent e)
    {
        if (!HasMap) return;
        switch (e)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } w: ZoomAt(w.Position, 1.25f); break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } w: ZoomAt(w.Position, 0.8f); break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Middle or MouseButton.Right } b:
                GrabFocus();
                if (b is { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left }) { _dragging = false; Enter(b.Position); break; }
                if (b.Pressed) { (_dragging, _moved, _pressed) = (true, false, b.Position); SetProcess(false); }
                else
                {
                    if (_dragging && !_moved && b.ButtonIndex == MouseButton.Left && PlaceAt(b.Position) is { } place) PlacePicked?.Invoke(place);
                    _dragging = false;
                }
                break;
            case InputEventMouseMotion m:
                if (_dragging && (_moved || m.Position.DistanceTo(_pressed) > 4))
                {
                    _moved = true;
                    Go(_centre - m.Relative / _zoom, _zoom, false);
                }
                Vector2I cell = (Vector2I)ToMap(m.Position).Floor();
                Hovered?.Invoke(new Rect2I(Vector2I.Zero, MapSize).HasPoint(cell) ? cell : null);
                Under(PlaceAt(m.Position));
                break;
            case InputEventMagnifyGesture g: ZoomAt(g.Position, g.Factor); break;
            case InputEventPanGesture p: Go(_centre + p.Delta * 24 / _zoom, _zoom, false); break;
            case InputEventKey { Pressed: true } k:
                Vector2 step = k.Keycode switch { Key.Left => Vector2.Left, Key.Right => Vector2.Right, Key.Up => Vector2.Up, Key.Down => Vector2.Down, _ => Vector2.Zero };
                if (step != Vector2.Zero) Go(_goalCentreOr() + step * 90 / _zoom, _zoom, true);
                else if (k.Keycode is Key.Equal or Key.Plus or Key.KpAdd) ZoomBy(1.4f);
                else if (k.Keycode is Key.Minus or Key.KpSubtract) ZoomBy(1 / 1.4f);
                else if (k.Keycode is Key.Home or Key.Key0) Fit();
                else if (k.Keycode is Key.Enter or Key.KpEnter) Entered?.Invoke(Centre);
                else return;
                break;
            default: return;
        }
        AcceptEvent();
    }

    private Vector2 _goalCentreOr() => IsProcessing() ? _goalCentre : _centre;

    private void Enter(Vector2 at)
    {
        MapPlace place = PlaceAt(at);
        Vector2I cell = place?.At ?? (Vector2I)ToMap(at).Floor();
        if (new Rect2I(Vector2I.Zero, MapSize).HasPoint(cell)) Entered?.Invoke(cell);
    }

    private MapPlace PlaceAt(Vector2 at)
    {
        foreach (var (box, place) in _hits) if (box.HasPoint(at)) return place;
        return null;
    }

    private void Under(MapPlace place)
    {
        if (place == _under) return;
        _under = place;
        MouseDefaultCursorShape = place != null ? CursorShape.PointingHand : CursorShape.Arrow;
        TooltipText = place != null ? $"{place.Name}, a {place.Rank} with {place.Buildings} buildings. Double-click to see it in game art." : "";
        QueueRedraw();
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), Sea);
        _hits.Clear();
        if (!HasMap) return;
        var where = new Rect2(ToScreen(Vector2.Zero), (Vector2)MapSize * _zoom);
        // Rule 7: the map's pixels are never smoothed when they are enlarged; made smaller, they would only flicker.
        TextureFilter = _zoom < 1 ? TextureFilterEnum.LinearWithMipmaps : TextureFilterEnum.Nearest;
        float close = _tiles == null ? 0 : _shaded == null ? 1 : Mode switch { Look.Shaded => 0, Look.Tiles => 1, _ => Mathf.SmoothStep(CloseFrom, CloseTo, _zoom) };
        if (close < 1) DrawTextureRect(_shaded, where, false);
        if (close > 0) DrawTextureRect(_tiles, where, false, Mode == Look.Tiles ? Colors.White : new Color(AutoLight, AutoLight, AutoLight, close));
        if (_mark is { } spot) DrawArc(ToScreen(spot), Math.Max(14, 9 * _zoom), 0, Mathf.Tau, 48, new Color(1, 1, 1, 0.85f), 2, true);
        DrawPlaces();
    }

    private void DrawPlaces()
    {
        Font bold = GetThemeFont("bold", "EditorFonts"), plain = GetThemeFont("main", "EditorFonts");
        int body = GetThemeFontSize("main_size", "EditorFonts");
        var used = new List<Rect2>();
        foreach (MapPlace p in _places)
        {
            float from = p.Order switch { 0 => 0, 1 => 0.3f, 2 => 0.8f, _ => 1.5f };
            Vector2 at = ToScreen(p.At);
            if (_zoom < from && p != _under || !new Rect2(-200, -50, Size.X + 400, Size.Y + 100).HasPoint(at)) continue;
            Font font = p.Order < 2 ? bold : plain;
            int size = p.Order switch { 0 => body + 6, 1 => body + 2, _ => body };
            Vector2 text = font.GetStringSize(p.Name, fontSize: size);
            // Close up, the name stands above the town and not on its square.
            float lift = Math.Clamp(_zoom * 6, 8, 60);
            var box = new Rect2(at.X - text.X / 2, at.Y - lift - text.Y, text.X, text.Y);
            if (p != _under && used.Any(u => u.Intersects(box.Grow(3)))) continue;
            used.Add(box);
            _hits.Add((box.Grow(4).Merge(new Rect2(at - new Vector2(8, 8), new Vector2(16, 16))), p));
            if (_zoom < 3)
            {
                float dot = p.Order switch { 0 => 5, 1 => 4, _ => 3 };
                DrawCircle(at, dot + 1.5f, new Color(0.08f, 0.07f, 0.06f), antialiased: true);
                DrawCircle(at, dot, p == _under ? new Color("ffe08a") : Colors.White, antialiased: true);
            }
            var line = new Vector2(box.Position.X, box.Position.Y + font.GetAscent(size));
            DrawStringOutline(font, line, p.Name, fontSize: size, size: 7, modulate: new Color(0.07f, 0.08f, 0.09f, 0.9f));
            DrawString(font, line, p.Name, fontSize: size, modulate: p == _under ? new Color("ffe08a") : Colors.White);
        }
    }
}
#endif
