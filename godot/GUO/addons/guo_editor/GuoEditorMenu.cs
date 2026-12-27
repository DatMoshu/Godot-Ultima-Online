#if TOOLS
namespace GUO.Editor;

using System;
using System.Linq;
using Godot;

/// <summary>The GUO entry in the editor's own menu strip, beside Scene, Project and the rest.</summary>
internal static class GuoEditorMenu
{
    private const string MenuName = "GUO";
    private const int Reset = 100, Guide = 101, Intro = 102;

    public static PopupMenu Install(Action resetLayout)
    {
        MenuBar bar = GodotUi.All<MenuBar>(GodotUi.Base).FirstOrDefault();
        if (bar == null) { GD.PushWarning("[GUO editor] the editor has no menu strip; the GUO menu is not shown"); return null; }
        foreach (PopupMenu old in bar.GetChildren().OfType<PopupMenu>().Where(m => m.Name == MenuName).ToList()) { bar.RemoveChild(old); old.QueueFree(); }

        var experimental = new PopupMenu { Name = "Experimental", HideOnCheckableItemSelection = false };
        experimental.AddItem("Unfinished tools. Expect rough edges.");
        experimental.SetItemDisabled(0, true);
        experimental.AddSeparator();
        for (int i = 0; i < ExperimentalFeatures.All.Length; i++)
        {
            var (id, label, tip) = ExperimentalFeatures.All[i];
            experimental.AddCheckItem(label, i);
            int row = experimental.GetItemIndex(i);
            experimental.SetItemTooltip(row, tip);
            experimental.SetItemChecked(row, ExperimentalFeatures.Enabled(id));
        }
        experimental.IdPressed += i =>
        {
            if (i < 0 || i >= ExperimentalFeatures.All.Length) return;
            int row = experimental.GetItemIndex((int)i);
            bool on = !experimental.IsItemChecked(row);
            experimental.SetItemChecked(row, on);
            ExperimentalFeatures.Set(ExperimentalFeatures.All[i].Id, on);
        };

        var menu = new PopupMenu { Name = MenuName };
        menu.AddSubmenuNodeItem("Experimental", experimental);
        menu.AddSeparator();
        menu.AddItem("Reset GUO layout", Reset);
        menu.AddItem("Editor guide", Guide);
        menu.AddCheckItem("Play the GUO intro on start", Intro);
        menu.SetItemChecked(menu.GetItemIndex(Intro), GUO.Host.SplashIntro.Enabled);
        menu.IdPressed += id =>
        {
            if (id == Reset) resetLayout();
            else if (id == Intro)
            {
                GUO.Host.SplashIntro.Enabled = !GUO.Host.SplashIntro.Enabled;
                menu.SetItemChecked(menu.GetItemIndex(Intro), GUO.Host.SplashIntro.Enabled);
            }
            else if (id == Guide) OS.ShellOpen("https://github.com/DatMoshu/Godot-Ultima-Online/wiki/Editor");
        };
        bar.AddChild(menu);
        return menu;
    }

    public static void Remove(PopupMenu menu)
    {
        if (menu == null || !GodotObject.IsInstanceValid(menu)) return;
        menu.GetParent()?.RemoveChild(menu);
        menu.QueueFree();
    }
}
#endif
