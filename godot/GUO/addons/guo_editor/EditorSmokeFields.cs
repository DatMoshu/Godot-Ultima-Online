#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Godot;
using GUO.UI.Authoring;

/// <summary>
/// The asset fields on the real install: what the catalog suggests for a hex
/// id, a decimal id, bare hex digits and a name; that a field commits a typed
/// id and refuses one the install does not have; and that Gump Studio's
/// "Add gump art" box adds art on Enter and stays ready for the next.
/// Windowed, the gump proof also saves a frame of the suggestion list open.
/// </summary>
public partial class EditorSmoke
{
    private void CheckAssetFields()
    {
        var report = new Dictionary<string, object>();
        var failed = new List<string>();
        void Check(string name, bool ok, string got = "")
        {
            report[name] = ok ? "ok" : $"FAIL {got}";
            if (!ok)
            {
                failed.Add($"{name} ({got})");
            }
        }

        AssetCatalog cat = AssetCatalog.Of(_data);
        if (cat == null || !cat.Ready)
        {
            _failures.Add("Asset fields: the client data is not loaded");
            return;
        }

        string Top(AssetPickKind kind, string text, int n = 1) =>
            string.Join(",", cat.Query(kind, text, n).Select(h => AssetCatalog.Format(kind, h.Id)));

        var sw = Stopwatch.StartNew();
        foreach (AssetPickKind kind in new[] { AssetPickKind.Static, AssetPickKind.Gump, AssetPickKind.Hue })
        {
            sw.Restart();
            int count = cat.Ids(kind).Count;
            report[$"{kind}_ids"] = count;
            report[$"{kind}_build_ms"] = sw.ElapsedMilliseconds;
        }

        Check("static_hex", Top(AssetPickKind.Static, "0x0E75") == "0x0E75", Top(AssetPickKind.Static, "0x0E75"));
        Check("static_decimal", Top(AssetPickKind.Static, "3701") == "0x0E75", Top(AssetPickKind.Static, "3701"));
        Check("static_bare_hex", Top(AssetPickKind.Static, "e75") == "0x0E75", Top(AssetPickKind.Static, "e75"));
        Check("static_name", Top(AssetPickKind.Static, "backpack", 5).Contains("0x0E75"), Top(AssetPickKind.Static, "backpack", 5));
        Check("gump_hex", Top(AssetPickKind.Gump, "0x0BB8") == "0x0BB8", Top(AssetPickKind.Gump, "0x0BB8"));
        Check("gump_name", cat.Query(AssetPickKind.Gump, "paperdoll", 5).Count > 0, "no gump named paperdoll");
        Check("hue_decimal", Top(AssetPickKind.Hue, "33") == "0x0021", Top(AssetPickKind.Hue, "33"));
        sw.Restart();
        cat.Query(AssetPickKind.Static, "wooden chair", 40);
        report["static_name_query_ms"] = sw.ElapsedMilliseconds;
        Check("static_name_query_fast", sw.ElapsedMilliseconds < 150, $"{sw.ElapsedMilliseconds} ms");

        var field = new AssetField(_data, AssetPickKind.Gump);
        AddChild(field);
        try
        {
            int committed = -1;
            field.Committed += id => committed = id;
            field.Edit.Text = "bb8";
            field.CommitTyped();
            Check("field_commits_bare_hex", committed == 0x0BB8 && field.Value == 0x0BB8, $"0x{committed:X}");
            Check("field_shows_hex", field.Edit.Text == "0x0BB8", field.Edit.Text);

            committed = -1;
            field.Edit.Text = "0xFFFFF";
            field.CommitTyped();
            Check("field_refuses_missing_id", committed == -1 && field.Value == 0x0BB8, $"0x{committed:X}");

            field.Kind = AssetPickKind.Hue;
            field.AllowZero = true;
            committed = -1;
            field.Edit.Text = "";
            field.CommitTyped();
            Check("hue_field_empty_is_none", committed == 0, committed.ToString());
        }
        finally
        {
            RemoveChild(field);
            field.QueueFree();
        }

        GumpStudio studio = GuoEditorPlugin.GumpsMain;
        if (studio?.QuickAddField is AssetField quick)
        {
            int before = studio.Document.Elements.Count;
            quick.Edit.Text = "0x0BB8";
            quick.CommitTyped();
            GumpElement added = studio.Document.Elements.LastOrDefault();
            Check("quick_add_adds_art", studio.Document.Elements.Count == before + 1 && added?.Graphic == 0x0BB8 && added.Kind == GumpElementKind.Image,
                $"{before} -> {studio.Document.Elements.Count}, graphic {added?.Graphic}");
            Check("quick_add_clears", quick.Edit.Text.Length == 0, quick.Edit.Text);
            quick.Edit.Text = "stone";
            quick.CommitTyped();
            Check("quick_add_by_name", studio.Document.Elements.Count == before + 2, $"{studio.Document.Elements.Count - before} added");
            studio.Undo();
            studio.Undo();
            Check("quick_add_undoes", studio.Document.Elements.Count == before, studio.Document.Elements.Count.ToString());
        }
        else
        {
            Check("quick_add_present", false, "Gump Studio has no Add gump art box");
        }

        CheckSegmentedChoice(Check);
        CheckAssetReferences(Check);
        report["ok"] = failed.Count == 0;
        _report["asset_fields"] = report;
        foreach (string f in failed)
        {
            _failures.Add("Asset fields: " + f);
        }
    }

    /// <summary>Windowed gump proof: types into "Add gump art" and saves the open suggestion list.</summary>
    private void OpenQuickAddSuggestions()
    {
        AssetField quick = GuoEditorPlugin.GumpsMain?.QuickAddField;
        if (quick == null)
        {
            return;
        }

        quick.Edit.GrabFocus();
        quick.Edit.Text = "stone";
        quick.Suggest.Open("stone");
    }

    private void CaptureQuickAddSuggestions()
    {
        AssetField quick = GuoEditorPlugin.GumpsMain?.QuickAddField;
        int rows = quick?.Suggest.Ids.Count() ?? 0;
        if (rows == 0)
        {
            _failures.Add("Asset fields: the suggestion list showed no rows for \"stone\"");
        }

        using var image = _gumpProofWindow.GetTexture().GetImage();
        image.SavePng(Path.Combine(_out, $"asset_field_suggest{Suffix}.png"));
        _report["asset_field_suggest_rows"] = rows;
        quick?.Suggest.Close();
        if (quick != null)
        {
            quick.Edit.Text = "";
            quick.Edit.ReleaseFocus();
        }
    }

    /// <summary>SegmentedChoice: selection, user vs quiet selects, keyboard, a disabled item, the narrow fallback, names.</summary>
    private void CheckSegmentedChoice(Action<string, bool, string> check)
    {
        var host = new VBoxContainer();
        AddChild(host);
        var c = new SegmentedChoice { GroupName = "Art source" };
        host.AddChild(c);
        c.AddItem("All"); c.AddItem("Project"); c.AddItem("Source");
        var raised = new List<long>();
        c.ItemSelected += i => raised.Add(i);
        check("segmented_starts_on_first", c.Selected == 0 && c.ItemCount == 3, $"{c.Selected}/{c.ItemCount}");
        c.Select(2);
        check("segmented_select_is_quiet", c.Selected == 2 && raised.Count == 0 && c.ButtonAt(2).ButtonPressed, string.Join(",", raised));
        c.ButtonAt(1).EmitSignal(BaseButton.SignalName.Pressed);
        check("segmented_click_raises", c.Selected == 1 && raised.SequenceEqual(new long[] { 1 }), string.Join(",", raised));
        c.SetItemDisabled(2, true);
        c.PressItem(2);
        check("segmented_disabled_item_refused", c.Selected == 1 && raised.Count == 1, $"{c.Selected}");
        // Right from Project skips the disabled Source and wraps to All.
        c.ButtonAt(1).EmitSignal(Control.SignalName.GuiInput, new InputEventKey { Keycode = Key.Right, Pressed = true });
        check("segmented_keyboard_moves", c.Selected == 0 && raised.Last() == 0, $"{c.Selected}");
        int tabStops = Enumerable.Range(0, c.ItemCount).Count(i => c.ButtonAt(i).FocusMode == Control.FocusModeEnum.All);
        check("segmented_one_tab_stop", tabStops == 1, $"{tabStops}");
        check("segmented_accessible_names", c.AccessibilityName == "Art source" && c.ButtonAt(1).AccessibilityName == "Art source: Project",
            c.ButtonAt(1).AccessibilityName);
        var narrow = new SegmentedChoice { AllowCollapse = true, Size = new Vector2(10, 30) };
        AddChild(narrow);
        narrow.AddItem("Radar (biome colours)"); narrow.AddItem("Biomes"); narrow.AddItem("Height");
        narrow.Size = new Vector2(10, 30);
        narrow.Notification((int)Container.NotificationSortChildren);
        check("segmented_narrow_falls_back", narrow.Collapsed, $"{narrow.Size.X}");
        narrow.QueueFree();
        host.QueueFree();
    }

    /// <summary>
    /// Asset fields as references (slice 4): typed drops from the panels' own
    /// payloads, the reason a wrong kind is refused, a missing id refused, a
    /// two-kind field switching, the finder locked to the kind and opening on
    /// the value with an empty search, Enter and Escape in it, typing still
    /// committing, and the clear button where zero is allowed.
    /// </summary>
    private void CheckAssetReferences(Action<string, bool, string> check)
    {
        var host = new VBoxContainer();
        AddChild(host);
        AssetField Field(AssetPickKind kind, int value = 0)
        {
            var f = new AssetField(_data, kind, value);
            host.AddChild(f);
            return f;
        }

        Godot.Collections.Dictionary Payload(GridPanel panel, int id)
        {
            panel.Attach(_data);
            host.AddChild(panel);
            panel.OnDataLoaded();
            return panel.PayloadForSmoke(id);
        }

        var statics = new ArtPanel();
        var lands = new ArtPanel();
        var hues = new HuePanel();
        var multis = new MultiPanel();
        Godot.Collections.Dictionary staticDrag = Payload(statics, 0x0E75);
        lands.SelectKind(true);
        Godot.Collections.Dictionary landDrag = Payload(lands, 0x0003);
        lands.SelectKind(true);
        landDrag = lands.PayloadForSmoke(0x0003);
        Godot.Collections.Dictionary hueDrag = Payload(hues, 0x0021);
        Godot.Collections.Dictionary multiDrag = Payload(multis, 0x0064);

        // Compatible drops commit, one kind each.
        var results = new List<string>();
        foreach (var (kind, drag, id) in new[] { (AssetPickKind.Static, staticDrag, 0x0E75), (AssetPickKind.Land, landDrag, 0x0003),
                     (AssetPickKind.Hue, hueDrag, 0x0021), (AssetPickKind.Multi, multiDrag, 0x0064) })
        {
            AssetField f = Field(kind);
            int committed = -1;
            f.Committed += v => committed = v;
            bool can = f._CanDropData(Vector2.Zero, drag);
            f._DropData(Vector2.Zero, drag);
            if (!(can && f.Value == id && committed == id)) results.Add($"{kind}: can {can} value 0x{f.Value:X4} committed {committed}");
        }

        check("drop_compatible_commits", results.Count == 0, string.Join("; ", results));

        // A wrong kind is refused, and the field says why while the drag lasts.
        AssetField hueField = Field(AssetPickKind.Hue, 0x0021);
        bool hueRefuses = !hueField._CanDropData(Vector2.Zero, staticDrag);
        hueField.DragFeedback(staticDrag);
        string hueWhy = hueField.NameText;
        hueField.DragEnded();
        AssetField staticField = Field(AssetPickKind.Static, 0x0E75);
        bool staticRefuses = !staticField._CanDropData(Vector2.Zero, hueDrag);
        staticField.DragFeedback(hueDrag);
        string staticWhy = staticField.NameText;
        staticField.DragFeedback(staticDrag);
        bool lit = staticField.DragHighlighted;
        staticField.DragEnded();
        check("drop_incompatible_refused_with_reason", hueRefuses && staticRefuses && hueWhy == "takes a hue, not a static"
            && staticWhy == "takes a static, not a hue" && lit && !staticField.DragHighlighted, $"'{hueWhy}' / '{staticWhy}' lit {lit}");

        // An id the install lacks is refused on drop, with the usual words.
        var missing = new Godot.Collections.Dictionary { ["guo_static"] = 0xFFFE };
        AssetField missField = Field(AssetPickKind.Static, 0x0E75);
        missField._DropData(Vector2.Zero, missing);
        check("drop_missing_id_refused", missField.Value == 0x0E75 && missField.NameText == "no static 0xFFFE in this install", missField.NameText);

        // The World brush field takes statics and land; the other kind switches it.
        AssetField two = Field(AssetPickKind.Static, 0x0E75);
        two.AcceptKinds = new[] { AssetPickKind.Static, AssetPickKind.Land };
        int twoCommitted = -1;
        two.Committed += v => twoCommitted = v;
        two._DropData(Vector2.Zero, landDrag);
        bool switchedToLand = two.Kind == AssetPickKind.Land && two.Value == 0x0003 && twoCommitted == 0x0003;
        twoCommitted = -1;
        two._DropData(Vector2.Zero, staticDrag);
        check("two_kind_drop_switches", switchedToLand && two.Kind == AssetPickKind.Static && twoCommitted == 0x0E75,
            $"land {switchedToLand}, now {two.Kind} 0x{two.Value:X4}");

        // The finder: locked to the kind, empty search on the current value, focused.
        AssetField finderField = Field(AssetPickKind.Static, 0x0E75);
        finderField.OpenBrowser();
        AcceptDialog dialog = AssetPicker.Last;
        GridPanel panel = AssetPicker.LastPanel;
        bool empty = panel.SearchInput.Text.Length == 0 && panel.Selected == 0x0E75 && dialog.Title == "Choose a static";
        bool focused = panel.SearchInput.HasFocus();
        check("finder_opens_empty_and_focused", empty && focused, $"search '{panel.SearchInput.Text}' selected {panel.Selected} title '{dialog.Title}' focused {focused}");
        bool locked = panel is ArtPanel ap && !ap.KindSwitchShown && !ap.SourceSwitchShown;
        // Enter in the list picks.
        int pick = -1;
        finderField.Committed += v => pick = v;
        panel.List.Select(Math.Min(1, panel.List.ItemCount - 1));
        long target = panel.List.GetItemMetadata(Math.Min(1, panel.List.ItemCount - 1)).AsInt64();
        panel.List.EmitSignal(ItemList.SignalName.ItemActivated, Math.Min(1, panel.List.ItemCount - 1));
        bool enterPicks = pick == (int)target && finderField.Value == (int)target;
        // Escape leaves the field as it was.
        finderField.OpenBrowser();
        int before = finderField.Value;
        AssetPicker.Last.EmitSignal(AcceptDialog.SignalName.Canceled);
        bool escapeKeeps = finderField.Value == before;
        check("finder_enter_picks_escape_cancels", enterPicks && escapeKeeps, $"enter {enterPicks} (0x{target:X4}) escape {escapeKeeps}");

        two.Kind = AssetPickKind.Static;
        two.OpenBrowser();
        bool twoShowsKind = AssetPicker.LastPanel is ArtPanel twoPanel && twoPanel.KindSwitchShown;
        AssetPicker.Last.EmitSignal(AcceptDialog.SignalName.Canceled);
        AssetField hueFinder = Field(AssetPickKind.Hue, 0x0021);
        hueFinder.OpenBrowser();
        bool huePanel = AssetPicker.LastPanel is HuePanel && AssetPicker.Last.Title == "Choose a hue";
        AssetPicker.Last.EmitSignal(AcceptDialog.SignalName.Canceled);
        check("finder_locked_to_kind", locked && twoShowsKind && huePanel, $"static locked {locked}, two-kind shows kind {twoShowsKind}, hue {huePanel}");

        // Typing still commits: hex, decimal and a name, on a land field too.
        AssetField typed = Field(AssetPickKind.Land);
        typed.Edit.Text = "0x0003"; typed.CommitTyped();
        bool hex = typed.Value == 3;
        typed.Edit.Text = "4"; typed.CommitTyped();
        bool dec = typed.Value == 4;
        typed.Edit.Text = "grass"; typed.CommitTyped();
        bool byName = typed.Value > 0 && AssetCatalog.Of(_data).Name(AssetPickKind.Land, typed.Value).Contains("grass", StringComparison.OrdinalIgnoreCase);
        check("typed_hex_decimal_name_still_commit", hex && dec && byName, $"hex {hex} dec {dec} name {byName} (0x{typed.Value:X4})");

        // Clear where zero is allowed.
        AssetField clearable = Field(AssetPickKind.Hue, 0x0021);
        clearable.AllowZero = true;
        clearable.SetValue(0x0021, false);
        bool offered = clearable.ClearOffered;
        AssetField notClearable = Field(AssetPickKind.Static, 0x0E75);
        notClearable.SetValue(0x0E75, false);
        bool notOffered = !notClearable.ClearOffered;
        bool cleared = false;
        foreach (Node n in GodotUi.Walk(clearable)) if (n is Button b && b.AccessibilityName == "Clear hue") { b.EmitSignal(BaseButton.SignalName.Pressed); cleared = true; }
        check("clear_button_when_zero_allowed", offered && notOffered && cleared && clearable.Value == 0 && !clearable.ClearOffered,
            $"offered {offered} notOffered {notOffered} cleared {cleared} value {clearable.Value}");

        foreach (GridPanel p in new GridPanel[] { statics, lands, hues, multis }) p.Shutdown();
        host.QueueFree();
    }
}
#endif
