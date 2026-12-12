// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
// GUO Labs (L4): the Light Explorer window (a plain developer panel, like the mobile frame
// inspector) and its in-scene markers. All state lives in LightExplorer; this is a view.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;
using GUO.Game;
using GUO.Game.Scenes;

namespace GUO.Labs.LightExplorer;

internal partial class LightExplorerWindow : CanvasLayer
{
    private static LightExplorerWindow _instance;
    private World _world;
    internal Window Panel;
    private OptionButton _view;
    private Label _legend, _status, _note;
    private Tree _tree;
    private CheckBox _isolate, _markers, _proxy, _spill, _enabled;
    private SpinBox _energy, _radius, _x, _y, _z;
    private ColorPickerButton _colour;
    private Button _delete, _revert, _undo, _redo, _pick, _apply;
    private LightExplorerOverlay _overlay;
    private double _refresh;
    private string _signature = "";
    private bool _updating, _picking;
    internal static bool IsOpen => _instance != null && IsInstanceValid(_instance);

    internal static void Open(World world)
    {
        LightExplorer.Enable();
        if (IsOpen) { _instance.Panel.Show(); return; }
        _instance = new LightExplorerWindow { _world = world };
        Client.Game.AddChild(_instance);
    }

    internal static void Close()
    {
        if (IsOpen) _instance.QueueFree();
        _instance = null;
    }

    public override void _Ready()
    {
        Layer = 100;
        _overlay = new LightExplorerOverlay();
        AddChild(_overlay);
        Panel = new Window { Visible = false, ForceNative = true, Title = "GUO Labs — Light Explorer",
            Size = new(900, 640), MinSize = new(720, 420) };
        AddChild(Panel);
        Panel.CloseRequested += () => { _instance = null; QueueFree(); };
        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "top", "right", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, 10);
        Panel.AddChild(margin);
        var root = new VBoxContainer();
        margin.AddChild(root);

        var top = new HBoxContainer();
        root.AddChild(top);
        top.AddChild(new Label { Text = "View" });
        _view = new OptionButton();
        foreach (var (view, name, _) in LightExplorer.Views) _view.AddItem($"{(int)view} {name}", (int)view);
        _view.ItemSelected += index => { LightExplorer.SetView((LightView)(int)index); _legend.Text = LightExplorer.Legend; };
        top.AddChild(_view);
        _isolate = Check(top, "Isolate selected", v => LightExplorer.Isolate = v);
        _markers = Check(top, "Markers", v => LightExplorer.ShowMarkers = v);
        _proxy = Check(top, "Proxy shape", v => LightExplorer.ShowProxy = v);
        _spill = Check(top, "Opening spill", v => LightExplorer.ApertureSpill = v);
        _pick = Push(top, "Pick in scene", () => { _picking = true; LightExplorer.Status = "Click a light marker in the game window."; });

        _legend = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Text = LightExplorer.Legend };
        root.AddChild(_legend);

        _tree = new Tree { Columns = 9, ColumnTitlesVisible = true, HideRoot = true, SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        string[] titles = { "On", "Id", "Source", "Position x,y,z", "Colour", "Intensity", "Range (tiles)", "Bleed", "Clip" };
        int[] widths = { 40, 190, 110, 130, 60, 80, 90, 60, 60 };
        for (int i = 0; i < titles.Length; i++)
        {
            _tree.SetColumnTitle(i, titles[i]);
            _tree.SetColumnCustomMinimumWidth(i, widths[i]);
            _tree.SetColumnExpand(i, i == 1);
        }
        _tree.ItemSelected += () =>
        {
            if (_updating) return;
            LightExplorer.SelectedId = _tree.GetSelected()?.GetMetadata(1).AsString();
            FillEditor();
        };
        _tree.ItemEdited += () =>
        {
            if (_updating) return;
            var item = _tree.GetEdited();
            if (item != null) LightExplorer.Edit(item.GetMetadata(1).AsString(), enabled: item.IsChecked(0));
        };
        root.AddChild(_tree);

        var edit = new HBoxContainer();
        root.AddChild(edit);
        _enabled = Check(edit, "Enabled", v => Commit(enabled: v));
        _energy = Spin(edit, "Intensity", LightStore.MinEnergy, LightStore.MaxEnergy, 0.05, v => Commit(energy: (float)v));
        _radius = Spin(edit, "Range", LightStore.MinRadius, LightStore.MaxRadius, 1, v => Commit(radius: (int)v));
        edit.AddChild(new Label { Text = "Colour" });
        _colour = new ColorPickerButton { CustomMinimumSize = new(48, 0), EditAlpha = false };
        _colour.PopupClosed += () => { if (!_updating) Commit(color: _colour.Color); };
        edit.AddChild(_colour);
        _x = Spin(edit, "X", 0, 8191, 1, v => Commit(x: (int)v));
        _y = Spin(edit, "Y", 0, 8191, 1, v => Commit(y: (int)v));
        _z = Spin(edit, "Z", -128, 127, 1, v => Commit(z: (int)v));

        var actions = new HBoxContainer();
        root.AddChild(actions);
        Push(actions, "Add light at player", () =>
        {
            var scene = Client.Game.GetScene<GameScene>();
            if (scene == null) return;
            var (px, py, pz) = scene.LightExplorerPlayer;
            LightExplorer.AddAt(px, py, pz);
        });
        _delete = Push(actions, "Delete", () => { if (LightExplorer.SelectedId != null) LightExplorer.Delete(LightExplorer.SelectedId); });
        _revert = Push(actions, "Revert edits", () => { if (LightExplorer.SelectedId != null) LightExplorer.Revert(LightExplorer.SelectedId); });
        _undo = Push(actions, "Undo", () => LightExplorer.Store.Undo());
        _redo = Push(actions, "Redo", () => LightExplorer.Store.Redo());
        Push(actions, "Save", () => LightExplorer.Save());
        Push(actions, "Reload", () => LightExplorer.Reload());
        actions.AddChild(new VSeparator());
        Push(actions, "This house: preview lights", () => LightExplorer.PreviewHeuristic());
        Push(actions, "All rooms in view", () => LightExplorer.PreviewHeuristic(true));
        _apply = Push(actions, "Accept preview", () => LightExplorer.ApplyHeuristic());
        Push(actions, "Clear preview", () => { LightExplorer.Preview.Clear(); LightExplorer.Status = "Preview cleared."; });

        _note = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        root.AddChild(_note);
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        root.AddChild(_status);
        Panel.PopupCentered();
    }

    private CheckBox Check(Container parent, string text, Action<bool> changed)
    {
        var box = new CheckBox { Text = text };
        box.Toggled += value => { if (!_updating) changed(value); };
        parent.AddChild(box); return box;
    }
    private static Button Push(Container parent, string text, Action pressed)
    {
        var button = new Button { Text = text };
        button.Pressed += pressed;
        parent.AddChild(button); return button;
    }
    private SpinBox Spin(Container parent, string label, double min, double max, double step, Action<double> changed)
    {
        parent.AddChild(new Label { Text = label });
        var spin = new SpinBox { MinValue = min, MaxValue = max, Step = step };
        spin.ValueChanged += value => { if (!_updating) changed(value); };
        parent.AddChild(spin); return spin;
    }

    private void Commit(bool? enabled = null, int? radius = null, float? energy = null, Color? color = null,
        int? x = null, int? y = null, int? z = null)
    {
        if (LightExplorer.SelectedId == null) return;
        LightExplorer.Edit(LightExplorer.SelectedId, enabled, radius, energy, color, x, y, z);
    }

    public override void _Process(double delta)
    {
        _overlay.QueueRedraw();
        _refresh -= delta;
        if (_refresh > 0) return;
        _refresh = 0.25;
        _updating = true;
        try
        {
            _view.Select((int)LightExplorer.View);
            _legend.Text = LightExplorer.Legend;
            _isolate.SetPressedNoSignal(LightExplorer.Isolate);
            _markers.SetPressedNoSignal(LightExplorer.ShowMarkers);
            _proxy.SetPressedNoSignal(LightExplorer.ShowProxy);
            _spill.SetPressedNoSignal(LightExplorer.ApertureSpill);
            _undo.Disabled = !LightExplorer.Store.CanUndo; _redo.Disabled = !LightExplorer.Store.CanRedo;
            _apply.Disabled = LightExplorer.Preview.Count == 0;
            var proxy = LightExplorer.Proxy;
            string shape = proxy == null ? "no proxy shape (turn on Lighting speed mode)"
                : $"proxy: {proxy.Rooms.Count} rooms, {proxy.Apertures.Count} openings ({proxy.UnknownDoors} doors of unknown state), {proxy.WallEdges} wall edges, floor Z {proxy.FloorZ:0}";
            _status.Text = $"{LightExplorer.Rows.Count} lights | {shape}{(LightExplorer.Store.Dirty ? " | unsaved changes" : "")}\n{LightExplorer.Status}";
            string signature = Signature();
            if (signature != _signature) { _signature = signature; FillTree(); FillEditor(); }
        }
        finally { _updating = false; }
    }

    private static string Signature()
    {
        var text = new StringBuilder(LightExplorer.SelectedId).Append('|');
        foreach (var row in LightExplorer.Rows)
            text.Append(row.Id).Append(row.Enabled ? '1' : '0').Append(row.Edited ? 'e' : '-').Append(row.Preview ? 'p' : '-')
                .Append(row.X).Append(',').Append(row.Y).Append(',').Append(row.Z).Append(row.Radius)
                .Append(row.Energy.ToString("0.00")).Append(row.Color.ToHtml(false))
                .Append(row.Bleed.ToString("0.00")).Append(row.Clip.ToString("0.00")).Append(';');
        return text.ToString();
    }

    private static string OriginName(LightRow row) => row.Origin switch
    {
        LightOrigin.Static => "static", LightOrigin.Item => "item", LightOrigin.Mobile => "mobile (carried)",
        LightOrigin.Effect => "effect", LightOrigin.Custom => "custom", LightOrigin.Spill => "spill (derived)",
        _ => row.Preview ? "heuristic (preview)" : "heuristic"
    };

    private void FillTree()
    {
        bool wasUpdating = _updating; _updating = true;
        _tree.Clear();
        var rootItem = _tree.CreateItem();
        foreach (var row in LightExplorer.Rows.OrderBy(r => r.Origin).ThenBy(r => r.Id, StringComparer.Ordinal))
        {
            var item = _tree.CreateItem(rootItem);
            item.SetCellMode(0, TreeItem.TreeCellMode.Check);
            item.SetChecked(0, row.Enabled);
            item.SetEditable(0, !row.Preview && row.Origin != LightOrigin.Spill);
            item.SetText(1, row.Id + (row.Edited ? "  (edited)" : ""));
            item.SetMetadata(1, row.Id);
            item.SetText(2, (row.WindowGlow ? "static (window glow)" : OriginName(row)) + (row.Indoor ? ", indoor" : ""));
            item.SetText(3, $"{row.X},{row.Y},{row.Z}");
            item.SetCustomBgColor(4, row.Color);
            item.SetText(5, row.Energy.ToString("0.00"));
            item.SetText(6, row.Radius.ToString());
            item.SetText(7, row.Bleed < 0 ? "-" : $"{row.Bleed * 100:0}%");
            item.SetText(8, row.Clip < 0 ? "-" : $"{row.Clip * 100:0}%");
            if (!row.InFrame) for (int c = 1; c < 9; c++) item.SetCustomColor(c, new Color(0.6f, 0.6f, 0.6f));
            if (row.Id == LightExplorer.SelectedId) item.Select(1);
        }
        _updating = wasUpdating;
    }

    private void FillEditor()
    {
        bool wasUpdating = _updating; _updating = true;
        var row = LightExplorer.Selected;
        bool any = row != null && !row.Preview && row.Origin != LightOrigin.Spill, authored = row?.Editable == true;
        foreach (Control control in new Control[] { _enabled, _energy, _radius, _colour })
            SetDisabled(control, !any);
        foreach (var spin in new[] { _x, _y, _z }) spin.Editable = authored;
        _delete.Disabled = !authored; _revert.Disabled = !(any && row.Edited);
        if (row != null)
        {
            _enabled.SetPressedNoSignal(row.Enabled);
            _energy.SetValueNoSignal(row.Energy); _radius.SetValueNoSignal(row.Radius);
            _colour.Color = row.Color;
            _x.SetValueNoSignal(row.X); _y.SetValueNoSignal(row.Y); _z.SetValueNoSignal(row.Z);
            _note.Text = row.Origin switch
            {
                LightOrigin.Item => $"Item 0x{row.Serial:X8}, graphic 0x{row.Graphic:X4}. Follows its item; edits are stored as an override and can be reverted.",
                LightOrigin.Mobile => $"Carried by mobile 0x{row.Serial:X8}. Follows the mobile; edits are stored as an override.",
                LightOrigin.Static => $"Static graphic 0x{row.Graphic:X4}. Edits are stored as an override and can be reverted.",
                LightOrigin.Effect => "Spell, showcase or Labs effect light; it has no stable owner.",
                LightOrigin.Spill => row.Note + " Derived every frame; tune the lamp, not this row.",
                _ => row.Note
            };
        }
        else _note.Text = "Select a light. World lights can be switched off or tuned (an override); authored lights can also be moved and deleted.";
        _updating = wasUpdating;
    }

    private static void SetDisabled(Control control, bool disabled)
    {
        switch (control)
        {
            case BaseButton button: button.Disabled = disabled; break;
            case SpinBox spin: spin.Editable = !disabled; break;
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (!_picking || @event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
        _picking = false;
        var scene = Client.Game.GetScene<GameScene>();
        if (scene == null) return;
        LightRow best = null; float bestDistance = 28f;
        foreach (var row in LightExplorer.Rows)
        {
            float d = scene.LightExplorerScreen(row.X + 0.5f + row.OffsetX, row.Y + 0.5f + row.OffsetY, row.Z + 10).DistanceTo(click.Position);
            if (d < bestDistance) { bestDistance = d; best = row; }
        }
        LightExplorer.SelectedId = best?.Id;
        LightExplorer.Status = best == null ? "No light marker under the click." : "Selected " + best.Id;
        GetViewport().SetInputAsHandled();
    }

    public override void _ExitTree() { if (_instance == this) _instance = null; }
}

/// <summary>Markers, the selected light's range and the proxy shape, drawn over the game window.</summary>
internal partial class LightExplorerOverlay : Node2D
{
    private static Color OriginColor(LightRow row) => row.Origin switch
    {
        LightOrigin.Static => Colors.Cyan, LightOrigin.Item => Colors.Orange, LightOrigin.Mobile => Colors.White,
        LightOrigin.Effect => Colors.Gray, LightOrigin.Custom => Colors.Lime, LightOrigin.Spill => Colors.Yellow, _ => Colors.Magenta
    };

    public override void _Draw()
    {
        if (!LightExplorer.Enabled) return;
        var scene = Client.Game.GetScene<GameScene>();
        if (scene == null) return;
        var proxy = LightExplorer.Proxy;
        if (LightExplorer.ShowProxy && proxy != null) DrawProxy(scene, proxy);
        if (!LightExplorer.ShowMarkers) return;
        foreach (var row in LightExplorer.Rows)
        {
            if (!row.Enabled && row.Id != LightExplorer.SelectedId) continue;
            float lx = row.X + 0.5f + row.OffsetX, ly = row.Y + 0.5f + row.OffsetY;
            var at = scene.LightExplorerScreen(lx, ly, row.Z + 10);
            var colour = OriginColor(row);
            bool selected = row.Id == LightExplorer.SelectedId;
            DrawArc(at, selected ? 9 : 5, 0, Mathf.Tau, 16, colour, selected ? 3 : 2);
            if (row.Preview) DrawArc(at, 12, 0, Mathf.Tau, 16, colour, 1);
            if (!selected) continue;
            var foot = scene.LightExplorerScreen(lx, ly, row.Z);
            DrawLine(at, foot, colour, 1);
            var ring = new Vector2[33];
            for (int i = 0; i <= 32; i++)
            {
                float a = i / 32f * Mathf.Tau;
                ring[i] = scene.LightExplorerScreen(lx + MathF.Cos(a) * row.Radius, ly + MathF.Sin(a) * row.Radius, row.Z);
            }
            DrawPolyline(ring, colour, 1.5f);
            DrawString(ThemeDB.FallbackFont, at + new Vector2(12, -12),
                $"{row.Id}  I {row.Energy:0.00}  R {row.Radius}", fontSize: 14);
            if (proxy != null) DrawFindings(scene, proxy, row);
        }
    }

    // Per tile of the selected light: red = the proxy says a wall blocks it, yellow = it is
    // seen through an opening. Compare with what the frame shows there.
    private void DrawFindings(GameScene scene, LightProxy proxy, LightRow row)
    {
        float lx = row.X + 0.5f, ly = row.Y + 0.5f;
        for (int y = row.Y - row.Radius; y <= row.Y + row.Radius; y++)
            for (int x = row.X - row.Radius; x <= row.X + row.Radius; x++)
            {
                float d = MathF.Sqrt((x + 0.5f - lx) * (x + 0.5f - lx) + (y + 0.5f - ly) * (y + 0.5f - ly));
                if (d > row.Radius || d < 0.75f) continue;
                var seen = proxy.Visible(lx, ly, row.Z + 10, x + 0.5f, y + 0.5f, row.Z + 1);
                if (seen is ProxyVisibility.Clear or ProxyVisibility.Unknown) continue;
                var at = scene.LightExplorerScreen(x + 0.5f, y + 0.5f, row.Z);
                DrawCircle(at, 2.5f, seen == ProxyVisibility.Blocked ? new Color(1, 0.2f, 0.2f, 0.9f) : new Color(1, 0.9f, 0.1f, 0.9f));
            }
    }

    private void DrawProxy(GameScene scene, LightProxy proxy)
    {
        var (px, py, _) = scene.LightExplorerPlayer;
        const int range = 26;
        foreach (var (alongX, x, y, length, kind, zBase, zTop) in proxy.EdgeRuns())
        {
            if (Math.Abs(x - px) > range + length || Math.Abs(y - py) > range + length) continue;
            var colour = kind switch
            {
                ProxyEdge.Wall => new Color(1, 1, 1, 0.8f), ProxyEdge.Window => new Color(1, 0.9f, 0.1f),
                ProxyEdge.DoorOpen => Colors.Lime, ProxyEdge.DoorClosed => Colors.Red, _ => Colors.Orange
            };
            float ex = alongX ? x + length : x, ey = alongX ? y : y + length;
            // Each line at its own base: a street and the floors beside it differ in height.
            DrawLine(scene.LightExplorerScreen(x, y, zBase), scene.LightExplorerScreen(ex, ey, zBase), colour, kind == ProxyEdge.Wall ? 1 : 3);
            if (kind == ProxyEdge.Wall) continue;
            foreach (var aperture in proxy.Apertures)
            {
                if (aperture.AlongX != alongX || aperture.X != x || aperture.Y != y) continue;
                // The opening itself, at its own height.
                var a = scene.LightExplorerScreen(x, y, aperture.ZBase); var b = scene.LightExplorerScreen(ex, ey, aperture.ZBase);
                var c = scene.LightExplorerScreen(ex, ey, aperture.ZTop); var d = scene.LightExplorerScreen(x, y, aperture.ZTop);
                DrawPolyline(new[] { a, b, c, d, a }, colour, 1.5f);
            }
            _ = zTop;
        }
        foreach (var room in proxy.Rooms)
        {
            if (room.Area < 6 || Math.Abs(room.MinX - px) > range || Math.Abs(room.MinY - py) > range) continue;
            var at = scene.LightExplorerScreen((room.MinX + room.MaxX + 1) * 0.5f, (room.MinY + room.MaxY + 1) * 0.5f, proxy.FloorZ);
            DrawString(ThemeDB.FallbackFont, at, $"room {room.Id}: {room.Width}x{room.Height}{(room.OpenSides > 0 ? " porch" : "")}{(room.Clipped ? " (clipped)" : "")}", fontSize: 12);
        }
    }
}
#endif
