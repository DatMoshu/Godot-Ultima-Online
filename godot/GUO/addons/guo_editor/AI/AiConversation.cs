#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

/// <summary>One step a model or agent took during an answer: a tool call and, once it ends, what came back.</summary>
/// <param name="Id">Tells updates of one call apart from another call's.</param>
/// <param name="State">running, done or failed.</param>
public sealed record ToolStep(string Id, string Name, string Args, string State, string Result);

/// <summary>Something from the editor that goes with a question: an asset, a map cell or a scene.</summary>
public sealed class ChatContext
{
    /// <summary>asset, cell or scene.</summary>
    public string Kind = "";

    /// <summary>What the chip says, e.g. "Statics 0x0E75".</summary>
    public string Label = "";

    /// <summary>What the model reads about it.</summary>
    public string Text = "";

    /// <summary>The asset's picture (client art), or null. Never written to disk.</summary>
    public byte[] Png;
}

/// <summary>A piece of an answer, in the order it arrived.</summary>
public sealed class ChatPart
{
    /// <summary>text, thinking or tool.</summary>
    public string Kind = "text";

    public StringBuilder Text = new();
    public ToolStep Tool;
    public double Seconds;
}

/// <summary>A question with its context, or an answer with its steps.</summary>
public sealed class ChatTurn
{
    public string Role = "user";
    public string Text = "";
    public List<ChatContext> Context = new();
    public List<ChatPart> Parts = new();

    /// <summary>Who answered, as shown under the answer.</summary>
    public string Model = "";

    /// <summary>A line about how it was sent (client art, details only), or null.</summary>
    public string Note;

    /// <summary>Why the answer failed, or null.</summary>
    public string Error;

    public bool Stopped;
    public double Seconds;

    /// <summary>The answer's text without its thinking and tool calls.</summary>
    public string AnswerText => string.Join("\n\n", Parts.Where(p => p.Kind == "text" && p.Text.Length > 0).Select(p => p.Text.ToString()));

    /// <summary>The question as the model gets it: the context first, then the words.</summary>
    public ChatMessage ToMessage()
    {
        if (Role != "user") return new ChatMessage("assistant", AnswerText);
        string context = string.Join("\n\n", Context.Where(c => c.Text.Length > 0).Select(c => $"[{c.Label}]\n{c.Text}"));
        byte[][] images = Context.Where(c => c.Png != null).Select(c => c.Png).ToArray();
        return new ChatMessage("user", Text)
        {
            Context = context.Length > 0 ? "Context from the editor:\n" + context : null,
            Images = images.Length > 0 ? images : null,
        };
    }
}

/// <summary>One chat: its turns and what it is called.</summary>
public sealed class AiConversation
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title = "";
    public DateTime Updated = DateTime.UtcNow;
    public List<ChatTurn> Turns { get; } = new();

    /// <summary>
    /// What a provider is sent. A question that failed without an answer is left out unless it is the
    /// newest one: sending it again beside the next question would be two questions in a row.
    /// </summary>
    public List<ChatMessage> Messages()
    {
        var list = new List<ChatMessage>();
        for (int i = 0; i < Turns.Count; i++)
        {
            ChatTurn t = Turns[i];
            ChatTurn answer = t.Role == "user" && i + 1 < Turns.Count ? Turns[i + 1] : null;
            if (answer?.Error != null && answer.AnswerText.Length == 0 && i + 2 < Turns.Count)
            {
                i++;
                continue;
            }

            if (t.Role == "user" || t.AnswerText.Length > 0) list.Add(t.ToMessage());
        }

        return list;
    }

    /// <summary>A title from the first question: its first line, cut at a word.</summary>
    public static string TitleFrom(string text)
    {
        string line = (text ?? "").Trim().Split('\n')[0].Trim();
        if (line.Length <= 48) return line;
        int cut = line.LastIndexOf(' ', 48);
        return line[..(cut > 20 ? cut : 48)].TrimEnd(',', '.', ';', ':') + "...";
    }

    // Hand-written JSON, as EndpointBook: the typed serializer's caches would keep this assembly from unloading.
    internal JsonObject ToJson()
    {
        var turns = new JsonArray();
        foreach (ChatTurn t in Turns)
        {
            var o = new JsonObject { ["role"] = t.Role };
            if (t.Text.Length > 0) o["text"] = t.Text;
            if (t.Context.Count > 0)
                o["context"] = new JsonArray(t.Context.Select(c => (JsonNode)new JsonObject { ["kind"] = c.Kind, ["label"] = c.Label, ["text"] = c.Text }).ToArray());
            if (t.Parts.Count > 0)
                o["parts"] = new JsonArray(t.Parts.Select(p => (JsonNode)(p.Tool != null
                    ? new JsonObject { ["kind"] = "tool", ["name"] = p.Tool.Name, ["args"] = p.Tool.Args, ["state"] = p.Tool.State, ["result"] = p.Tool.Result }
                    : new JsonObject { ["kind"] = p.Kind, ["text"] = p.Text.ToString(), ["seconds"] = Math.Round(p.Seconds, 1) })).ToArray());
            if (t.Model.Length > 0) o["model"] = t.Model;
            if (t.Note != null) o["note"] = t.Note;
            if (t.Error != null) o["error"] = t.Error;
            if (t.Stopped) o["stopped"] = true;
            if (t.Seconds > 0) o["seconds"] = Math.Round(t.Seconds, 1);
            turns.Add(o);
        }

        return new JsonObject
        {
            ["format"] = 1, ["id"] = Id, ["title"] = Title,
            ["updated"] = Updated.ToString("o", CultureInfo.InvariantCulture), ["turns"] = turns,
        };
    }

    internal static AiConversation FromJson(JsonNode j)
    {
        if ((int?)j?["format"] != 1 || (string)j["id"] is not { Length: > 0 } id) return null;
        var c = new AiConversation { Id = id, Title = (string)j["title"] ?? "" };
        if (DateTime.TryParse((string)j["updated"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime at)) c.Updated = at.ToUniversalTime();
        foreach (JsonNode n in j["turns"] as JsonArray ?? new JsonArray())
        {
            var t = new ChatTurn
            {
                Role = (string)n?["role"] ?? "user", Text = (string)n?["text"] ?? "", Model = (string)n?["model"] ?? "",
                Note = (string)n?["note"], Error = (string)n?["error"], Stopped = (bool?)n?["stopped"] == true, Seconds = (double?)n?["seconds"] ?? 0,
            };
            foreach (JsonNode x in n?["context"] as JsonArray ?? new JsonArray())
                t.Context.Add(new ChatContext { Kind = (string)x?["kind"] ?? "", Label = (string)x?["label"] ?? "", Text = (string)x?["text"] ?? "" });
            foreach (JsonNode p in n?["parts"] as JsonArray ?? new JsonArray())
            {
                var part = new ChatPart { Kind = (string)p?["kind"] ?? "text", Seconds = (double?)p?["seconds"] ?? 0 };
                part.Text.Append((string)p?["text"]);
                if (part.Kind == "tool")
                    part.Tool = new ToolStep("", (string)p?["name"] ?? "", (string)p?["args"] ?? "", (string)p?["state"] ?? "done", (string)p?["result"] ?? "");
                t.Parts.Add(part);
            }

            c.Turns.Add(t);
        }

        return c;
    }
}

/// <summary>
/// The chats kept on this computer (data_formats section 22): one JSON file each in the user's own
/// configuration folder (<c>%APPDATA%/GUO/ai_chats</c>), never in a project. Pictures are not kept.
/// </summary>
public sealed class AiChatStore
{
    /// <summary>A stored chat as the history lists it.</summary>
    public sealed record Entry(string Id, string Title, DateTime Updated);

    /// <summary>The oldest chats beyond this many are dropped.</summary>
    public const int Most = 100;

    private readonly string _dir;
    private readonly HashSet<string> _deleted = new();

    public AiChatStore(string dir = null) => _dir = dir ?? DefaultPath;

    /// <summary>The output folder of a scripted editor (smoke, tour, screens), or null in the user's own.</summary>
    internal static string ScriptedOut => EditorSmoke.OutDirFromArgs() ?? EditorTour.OutDirFromArgs() ?? EditorSmoke.ArgValue(EditorScreens.Flag);

    /// <summary>A scripted editor (smoke, tour, screens) keeps its chats in its own output, away from the user's.</summary>
    public static string DefaultPath
    {
        get
        {
            string scripted = ScriptedOut;
            return scripted != null
                ? Path.Combine(scripted, "ai", "chats")
                : Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "GUO", "ai_chats");
        }
    }

    public string Folder => _dir;

    private string FileOf(string id) => Path.Combine(_dir, id + ".json");

    private static bool ValidId(string id) => !string.IsNullOrEmpty(id) && id.All(char.IsAsciiLetterOrDigit);

    /// <summary>The stored chats, newest first. A file that cannot be read is skipped and left alone.</summary>
    public List<Entry> List()
    {
        var all = new List<Entry>();
        if (!Directory.Exists(_dir)) return all;
        foreach (string file in Directory.GetFiles(_dir, "*.json"))
        {
            if (Read(file) is { } c && ValidId(c.Id)) all.Add(new Entry(c.Id, c.Title, c.Updated));
        }

        all.Sort((a, b) => b.Updated.CompareTo(a.Updated));
        return all;
    }

    public AiConversation Load(string id) => ValidId(id) ? Read(FileOf(id)) : null;

    private static AiConversation Read(string file)
    {
        try
        {
            return AiConversation.FromJson(JsonNode.Parse(File.ReadAllText(file)));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Writes a chat (through a temporary file, so a crash never leaves half of one). Null, or why it was not kept.</summary>
    public string Save(AiConversation c)
    {
        // An answer that was still streaming when its chat was deleted must not bring the file back.
        if (c.Turns.Count == 0 || _deleted.Contains(c.Id)) return null;
        try
        {
            Directory.CreateDirectory(_dir);
            string file = FileOf(c.Id), temp = file + ".tmp";
            bool isNew = !File.Exists(file);
            File.WriteAllText(temp, c.ToJson().ToJsonString());
            File.Move(temp, file, overwrite: true);
            if (isNew)
            {
                foreach (Entry old in List().Skip(Most)) File.Delete(FileOf(old.Id));
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    public void Delete(string id)
    {
        if (!ValidId(id)) return;
        _deleted.Add(id);
        File.Delete(FileOf(id));
    }
}
#endif
