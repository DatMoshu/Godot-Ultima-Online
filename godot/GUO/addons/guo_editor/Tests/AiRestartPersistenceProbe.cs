#if TOOLS
namespace GUO.Editor;

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// Headless cold-restart persistence probe for AI Chat provider/model selection.
/// Runs only when <c>--guo-ai-restart-probe</c> is passed (leaving <see cref="AiChatStore.ScriptedOut"/> null
/// so <see cref="AiChatTab.Remember"/> and <c>RecallChoice</c> exercise real EditorSettings persistence).
/// </summary>
[Tool]
public partial class AiRestartPersistenceProbe : Node
{
    public const string Flag = "--guo-ai-restart-probe";
    public const string PhaseFlag = "--guo-ai-restart-phase";

    private readonly string _outPath;
    private readonly string _phase;
    private readonly AiDock _ai;

    public AiRestartPersistenceProbe() : this(null, "", null) { }

    internal AiRestartPersistenceProbe(string outPath, string phase, AiDock ai)
    {
        _outPath = outPath;
        _phase = phase;
        _ai = ai;
    }

    public override void _Ready()
    {
        if (string.IsNullOrEmpty(_outPath) || _ai == null) return;
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        bool ok = false;
        string detail = "";
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            if (_phase == "save")
            {
                bool started = await _ai.Agents.StartPresetAsync(AgentCatalog.Codex);
                bool selected = started && _ai.Chat.SelectProvider("agent:" + AgentCatalog.Codex.Name);
                if (selected && _ai.Chat.Current != null)
                {
                    _ai.Chat.Current.Model = "second";
                    _ai.Chat.Remember();
                }
                EditorSettings s = EditorInterface.Singleton.GetEditorSettings();
                string savedProv = s.GetProjectMetadata("guo_ai", "provider", "").AsString();
                string savedModel = s.GetProjectMetadata("guo_ai", "model", "").AsString();
                ok = started && selected && savedProv == "start:codex" && savedModel == "second";
                detail = $"started={started} selected={selected} savedProv={savedProv} savedModel={savedModel}";
            }
            else if (_phase == "recall")
            {
                _ai.Chat.SendText("after cold restart");
                double deadline = Time.GetTicksMsec() + 15000;
                while (Time.GetTicksMsec() < deadline && (_ai.Chat.Busy || _ai.Chat.History.Count < 2))
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                string reply = _ai.Chat.History.LastOrDefault()?.Text ?? "";
                string currentModel = _ai.Chat.Current?.Model ?? "";
                ok = currentModel == "second" && reply == "echo: after cold restart";
                detail = $"currentModel={currentModel} reply={reply} err={_ai.Chat.LastError}";
            }
            else if (_phase == "override-refuse")
            {
                _ai.Chat.SendText("blocked after restart");
                for (int i = 0; i < 10; i++)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                ok = _ai.Hub.Sessions.Count == 0 && _ai.Chat.LastError == AgentCatalog.BillingOverrideMessage;
                detail = $"sessions={_ai.Hub.Sessions.Count} err={_ai.Chat.LastError}";
            }
            else
            {
                detail = $"unknown phase '{_phase}'";
            }
        }
        catch (Exception ex)
        {
            detail = ex.ToString();
            ok = false;
        }
        finally
        {
            _ai.Shutdown();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_outPath) ?? ".");
        File.WriteAllText(_outPath, JsonSerializer.Serialize(new { phase = _phase, ok, detail }));
        GetTree().Quit(ok ? 0 : 1);
    }
}
#endif
