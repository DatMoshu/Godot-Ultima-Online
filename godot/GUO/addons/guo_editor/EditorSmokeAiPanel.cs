#if TOOLS
namespace GUO.Editor;

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// The AI panel as a person uses it: where it sits, the tabs that hide side docks, the conversation's
/// scrolling, Stop, Retry, the history on disk, Markdown and how narrow it goes. Answers come from the
/// stage's stub server; no model runs.
/// </summary>
public partial class EditorSmoke
{
    private async Task CheckAiPanelAsync(StubServer stub, string temp)
    {
        AiChatTab chat = Ai.Chat;
        await CheckAiPlaceAsync();
        CheckAiMarkdown();

        AiCheck("panel_tools_off_at_first", !chat.ToolsEnabled);

        // --- following the answer, and leaving the user where they scrolled ---
        chat.NewChat();
        chat.SendText("answer slowly");
        VScrollBar bar = chat.Scroll.GetVScrollBar();
        bool grew = await Until(() => bar.MaxValue > bar.Page + 200, 10);
        AiCheck("panel_follows_answer", grew && bar.Value >= bar.MaxValue - bar.Page - 40, $"{bar.Value} of {bar.MaxValue - bar.Page}");
        chat.Scroll.ScrollVertical = 0;
        await Delay(0.5);
        double length = bar.MaxValue;
        await Until(() => bar.MaxValue > length, 5);
        AiCheck("panel_scrolled_up_stays", bar.Value == 0 && bar.MaxValue > length && chat.LatestButton.Visible, $"at {bar.Value}, {length} to {bar.MaxValue}");
        chat.LatestButton.EmitSignal(BaseButton.SignalName.Pressed);
        await Delay(0.2);
        AiCheck("panel_jump_to_latest", bar.Value >= bar.MaxValue - bar.Page - 40 && !chat.LatestButton.Visible, $"{bar.Value} of {bar.MaxValue - bar.Page}");

        // --- a service saved in the middle of an answer must not end it ---
        Ai.Hub.NotifySessions();
        await Delay(0.3);
        AiCheck("panel_answer_survives_new_service", chat.Busy, chat.LastError);

        // --- Stop keeps what arrived ---
        chat.SendButton.EmitSignal(BaseButton.SignalName.Pressed);
        bool stopped = await Until(() => !chat.Busy, 5);
        AiCheck("panel_stop_keeps_text", stopped && chat.LastError == null && chat.Transcript.Contains("Line 0 of a slow answer") && chat.Transcript.Contains("Stopped")
            && chat.SendButton.AccessibilityName == "Send", chat.Transcript);

        // --- a new chat in the middle of an answer: the late words stay in their own chat ---
        chat.NewChat();
        string first = chat.Conversation.Id;
        chat.SendText("answer slowly again");
        await Until(() => chat.Transcript.Contains("Line 2"), 5);
        Ai.NewChat();
        AiCheck("panel_new_chat_is_empty", !chat.Busy && chat.History.Count == 0 && chat.Conversation.Id != first);
        await Delay(0.6);
        AiCheck("panel_late_words_do_not_leak", chat.History.Count == 0 && !chat.Transcript.Contains("Line"), chat.Transcript);
        AiCheck("panel_chat_kept", Ai.Hub.Chats.List().Any(e => e.Id == first && e.Title == "answer slowly again")
            && Path.GetFullPath(Ai.Hub.Chats.Folder).StartsWith(Path.GetFullPath(_out), StringComparison.OrdinalIgnoreCase), Ai.Hub.Chats.Folder);

        // --- an error, then Retry in its place ---
        string url = chat.OllamaUrl;
        chat.OllamaUrl = "http://127.0.0.1:1";
        chat.SendText("will this fail");
        await Until(() => !chat.Busy, 10);
        AiCheck("panel_error_says_what_to_do", chat.Transcript.Contains("Start Ollama") && GodotUi.All<Button>(chat).Any(b => b.Text == "Retry" && b.IsVisibleInTree()), chat.Transcript);
        chat.OllamaUrl = url;
        GodotUi.All<Button>(chat).First(b => b.Text == "Retry").EmitSignal(BaseButton.SignalName.Pressed);
        await Until(() => !chat.Busy, 10);
        AiCheck("panel_retry_replaces_error", chat.History.Count == 2 && chat.Transcript.Contains("Hello from the stub.") && !chat.Transcript.Contains("Start Ollama"), chat.Transcript);
        AiCheck("panel_thinking_folds", GodotUi.All<Button>(chat).Any(b => b.Text.StartsWith("Thought")), chat.Transcript);

        // --- the history opens the earlier chat, and a stored chat holds no picture ---
        AiCheck("panel_open_from_history", chat.OpenChat(first) && chat.Transcript.Contains("Line 0") && chat.Transcript.Contains("answer slowly again"));
        var kept = new AiConversation { Title = "picture" };
        kept.Turns.Add(new ChatTurn { Text = "look", Context = { new ChatContext { Kind = "asset", Label = "Statics 0x0E75", Text = "backpack", Png = new byte[] { 1, 2, 3 } } } });
        string json = kept.ToJson().ToJsonString();
        AiConversation back = AiConversation.FromJson(kept.ToJson());
        AiCheck("panel_history_without_pictures", !json.Contains("png", StringComparison.OrdinalIgnoreCase) && !json.Contains("AQID") && back.Turns[0].Context[0].Png == null && back.Turns[0].Context[0].Text == "backpack");
        Ai.ShowTab("History");
        await Delay(0.1);
        AiCheck("panel_history_lists", Ai.HistoryPage.ListText.Contains("answer slowly again"), Ai.HistoryPage.ListText);
        Ai.Hub.Chats.Delete(first);
        AiCheck("panel_history_deletes", Ai.Hub.Chats.List().All(e => e.Id != first));

        chat.NewChat();
        string doomed = chat.Conversation.Id;
        chat.SendText("answer slowly, then vanish");
        await Until(() => chat.Transcript.Contains("Line 1"), 5);
        Ai.Hub.Chats.Delete(doomed);
        chat.NewChat();
        await Delay(0.6);
        AiCheck("panel_deleted_chat_stays_deleted", Ai.Hub.Chats.List().All(e => e.Id != doomed));

        // --- context: the words go with the question and the transcript shows only the chip ---
        Ai.ShowTab("Chat");
        chat.NewChat();
        chat.Box.Add(new ChatContext { Kind = "cell", Label = "Map 0 at 1, 2", Text = "land grass" });
        chat.SendText("what is here");
        string sent = (string)stub.LastChatBody?["messages"]?[0]?["content"];
        await Until(() => !chat.Busy, 10);
        sent = (string)stub.LastChatBody?["messages"]?[0]?["content"];
        AiCheck("panel_context_is_sent", sent != null && sent.Contains("land grass") && sent.EndsWith("what is here") && !chat.Transcript.Contains("land grass")
            && chat.Transcript.Contains("Map 0 at 1, 2") && chat.Box.Context.Count == 0, sent);

        // --- a scripted editor's choices are not the user's ---
        EditorSettings mine = EditorInterface.Singleton.GetEditorSettings();
        string kept0 = mine.GetProjectMetadata("guo_ai", "provider", "").AsString();
        chat.Remember();
        AiCheck("panel_smoke_leaves_choice", kept0 == mine.GetProjectMetadata("guo_ai", "provider", "").AsString() && kept0 != chat.Current?.Id, kept0);

        // --- keyboard ---
        chat.Composer.GrabFocus();
        chat.Composer.EmitSignal(Control.SignalName.GuiInput, new InputEventKey { Keycode = Key.Tab, Pressed = true });
        AiCheck("panel_tab_leaves_composer", chat.GetViewport().GuiGetFocusOwner() is { } focus && focus != chat.Composer && Ai.Content.IsAncestorOf(focus) && chat.Composer.Text.Length == 0);

        // --- the picker lists the stub's models and the way to add more ---
        chat.FillModelMenu();
        string menu = string.Join("|", Enumerable.Range(0, chat.Menu.ItemCount).Select(i => chat.Menu.GetItemText(i)));
        AiCheck("panel_model_menu", menu.Contains("stub:1b") && menu.Contains("stub:7b") && menu.Contains("Set up an assistant"), menu);

        // --- 320 px at the editor's scale, on every page ---
        // An empty home first: showing the Sessions page reads it, and the user's own sessions are not the smoke's.
        Ai.Sessions.Home = Path.Combine(temp, "no_sessions");
        Directory.CreateDirectory(Ai.Sessions.Home);
        int most = AiUi.Px(320);
        foreach (string page in new[] { "Chat", "History", "Settings", "Setup", "Agents", "Services", "Queue", "Sessions" })
        {
            Ai.ShowTab(page);
            await Delay(0.05);
            float wide = Ai.Content.GetCombinedMinimumSize().X;
            AiCheck($"panel_narrow_{page.ToLowerInvariant()}", Ai.Page == page && wide <= most, $"{wide} px of {most}: {Widest(Ai.Content)}");
        }

        await Ai.Sessions.RefreshAsync();

        Ai.ShowTab("Chat");
        chat.NewChat();
        int spec = Ai.Hub.Tools.Specs().ToJsonString().Length;
        _aiReport["tool_spec_chars"] = spec;
        GD.Print($"[GUO editor] smoke AI tool specs: {Ai.Hub.Tools.Tools.Count} tools, {spec} characters");
    }

    /// <summary>Follows the widest child down, to name the control that makes a page too wide.</summary>
    private static string Widest(Control from)
    {
        string path = "";
        for (Control at = from; at != null;)
        {
            path += $"/{at.GetClass()} {at.GetCombinedMinimumSize().X:0}";
            at = at.GetChildren().OfType<Control>().Where(c => c.Visible).OrderByDescending(c => c.GetCombinedMinimumSize().X).FirstOrDefault();
        }

        return path;
    }

    private async Task CheckAiPlaceAsync()
    {
        var plugin = GetParent() as GuoEditorPlugin;
        Node column = Ai.GetParent();
        AiCheck("panel_in_side_column", column is TabContainer && !column.Name.ToString().Contains("Bottom") && Ai.DefaultSlot == EditorDock.DockSlot.RightUr, column?.Name);
        EditorSettings settings = EditorInterface.Singleton.GetEditorSettings();
        AiCheck("panel_shortcut", settings.HasShortcut(GuoEditorPlugin.AiShortcutPath) && plugin.AiButton.Shortcut != null);
        foreach (string tab in new[] { "2D", GuoEditorPlugin.WorldTabName, AssetsView.TabName, StoreView.TabName, MapGenView.TabName, MultiEditView.TabName })
        {
            EditorInterface.Singleton.SetMainScreenEditor(tab);
            await Delay(0.15);
            bool shown = Ai.Shown, hidesDocks = EditorInterface.Singleton.DistractionFreeMode;
            plugin.AiButton.EmitSignal(BaseButton.SignalName.Pressed);
            await Delay(0.1);
            bool hidden = !Ai.Shown && !plugin.AiButton.ButtonPressed;
            plugin.AiButton.EmitSignal(BaseButton.SignalName.Pressed);
            await Delay(0.1);
            AiCheck($"panel_on_{tab.ToLowerInvariant().Replace(' ', '_')}", shown && hidden && Ai.Shown && plugin.AiButton.ButtonPressed && hidesDocks == (tab != "2D"),
                $"shown {shown}, hidden {hidden}, shown again {Ai.Shown}, distraction-free {hidesDocks}");
        }

        // A small window cannot hold World's toolbar and the column: the panel lies over the view instead.
        EditorInterface.Singleton.SetMainScreenEditor(GuoEditorPlugin.WorldTabName);
        await Delay(0.2);
        Rect2 window = Ai.GetViewport().GetVisibleRect();
        AiCheck("panel_world_inside_window", Ai.Shown && window.Grow(1).Encloses(Ai.Content.GetGlobalRect()), $"{Ai.Content.GetGlobalRect()} in {window}, drawer {Ai.InDrawer}");
        AiCheck("panel_drawer_can_close", !Ai.InDrawer || GodotUi.All<Button>(Ai.Content).Any(b => b.AccessibilityName == "Hide the AI panel" && b.IsVisibleInTree()));
        _aiReport["world_drawer"] = Ai.InDrawer ? "drawer" : "column";
        EditorInterface.Singleton.SetMainScreenEditor("2D");
        await Delay(0.2);
        AiCheck("panel_leaves_drawer", !Ai.InDrawer && Ai.IsAncestorOf(Ai.Content) && Ai.Shown);

        // The answer goes on while the panel is hidden.
        Ai.HidePanel();
        int before = Ai.Chat.History.Count;
        Ai.Chat.SendText("hi while hidden");
        bool done = await Until(() => !Ai.Chat.Busy && Ai.Chat.History.Count == before + 2, 10);
        AiCheck("panel_answers_while_hidden", done && !Ai.Shown);
        Ai.ShowPanel();
        EditorInterface.Singleton.SetMainScreenEditor(AssetsView.TabName);
        await Delay(0.1);
    }

    private void CheckAiMarkdown()
    {
        var blocks = AiMarkdown.Parse("Intro **bold** and `x[0]`\n\n- one\n- two\n\n```csharp\nint a = 1; // [b]\n```\n\nAfter [site](https://example.com) and [bad](file:///c:/x)");
        AiCheck("markdown_blocks", blocks.Count == 3 && blocks[1].Code && blocks[1].Language == "csharp" && blocks[1].Text == "int a = 1; // [b]" && blocks[0].Text.Contains("[b]bold[/b]"),
            string.Join(" / ", blocks.Select(b => b.Text)));
        AiCheck("markdown_links", blocks[2].Text.Contains("[url=\"https://example.com\"]") && !blocks[2].Text.Contains("[url=\"file"), blocks[2].Text);
        var label = new RichTextLabel { BbcodeEnabled = true, Text = AiMarkdown.Parse("[img]res://icon.png[/img] [url=file:///x]go[/url]")[0].Text };
        string shown = label.GetParsedText();
        AiCheck("markdown_escapes_bbcode", shown.Contains("[img]res://icon.png[/img]") && shown.Contains("[url=file:///x]"), shown);
        label.Free();
        AiCheck("markdown_open_fence_streams", AiMarkdown.Parse("Look:\n```py\nx = 1") is { Count: 2 } open && open[1].Code && open[1].Text == "x = 1");
        AiCheck("markdown_safe_links", AiMarkdown.SafeLink("https://a.example/x") && !AiMarkdown.SafeLink("javascript:alert(1)") && !AiMarkdown.SafeLink("https://u:p@a.example") && !AiMarkdown.SafeLink("https://a\"]x"));
    }
}
#endif
