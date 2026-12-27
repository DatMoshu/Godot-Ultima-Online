using System;
using System.IO;
using System.Linq;

namespace GUO.Host;

/// <summary>
/// The rules of an agent run (<c>--agent "who: what for"</c>) and of the window
/// title. No Godot types: tools/agent_run_tests compiles this file on its own.
/// </summary>
internal static class AgentRun
{
    public const int MaxText = 100;

    public const string Usage =
        "--agent needs to say who is running and what for, as one argument: --agent \"who: what for\" "
        + "(for example --agent \"lighting-worker: capture the bank at night\").";

    /// <summary>One line of free text made safe for a title bar; '|' separates the title's fields.</summary>
    public static string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        string line = new string(text.Select(c => char.IsControl(c) ? ' ' : c == '|' ? '/' : c).ToArray()).Trim();

        return line.Length <= MaxText ? line : line.Substring(0, MaxText).TrimEnd();
    }

    /// <summary>Null when the text names who and what for; otherwise what to tell the caller.</summary>
    public static string LabelError(string label)
    {
        string text = Clean(label);
        int colon = text.IndexOf(':');

        if (text.StartsWith("--", StringComparison.Ordinal) || colon <= 0 || text.Substring(colon + 1).Trim().Length == 0)
        {
            return Usage;
        }

        return null;
    }

    public static string AgentTitle(string label, string account, string revision) =>
        $"AGENT | {Clean(label)} | {(string.IsNullOrWhiteSpace(account) ? "no account" : Clean(account))} | {revision}";

    public static string PlayerTitle(string note, string revision)
    {
        string text = Clean(note);

        return $"PLAYER BUILD | {(text.Length == 0 ? "no note given" : text)} | {revision}";
    }

    /// <summary>
    /// "branch@commit" of the checkout that holds <paramref name="start"/>, read
    /// from the git files so no process is started. A worktree's .git is a file
    /// that names its own folder; refs live in the shared one.
    /// </summary>
    public static string Revision(string start)
    {
        const string Unknown = "unknown revision";

        try
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                string dotGit = Path.Combine(dir.FullName, ".git");
                string gitDir;

                if (Directory.Exists(dotGit))
                {
                    gitDir = dotGit;
                }
                else if (File.Exists(dotGit))
                {
                    string pointer = File.ReadAllText(dotGit).Trim();

                    if (!pointer.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                    {
                        return Unknown;
                    }

                    gitDir = Path.GetFullPath(Path.Combine(dir.FullName, pointer.Substring(7).Trim()));
                }
                else
                {
                    continue;
                }

                string head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();

                if (!head.StartsWith("ref:", StringComparison.Ordinal))
                {
                    return "detached@" + Short(head);
                }

                string name = head.Substring(4).Trim();
                string branch = name.StartsWith("refs/heads/", StringComparison.Ordinal) ? name.Substring(11) : name;
                string common = gitDir;
                string commonFile = Path.Combine(gitDir, "commondir");

                if (File.Exists(commonFile))
                {
                    common = Path.GetFullPath(Path.Combine(gitDir, File.ReadAllText(commonFile).Trim()));
                }

                string loose = Path.Combine(common, name);

                if (File.Exists(loose))
                {
                    return branch + "@" + Short(File.ReadAllText(loose).Trim());
                }

                string packed = Path.Combine(common, "packed-refs");
                string line = File.Exists(packed)
                    ? File.ReadLines(packed).FirstOrDefault(l => l.EndsWith(" " + name, StringComparison.Ordinal))
                    : null;

                return line == null ? branch + "@no commit" : branch + "@" + Short(line);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return Unknown;
    }

    private static string Short(string commit) => commit.Length <= 8 ? commit : commit.Substring(0, 8);
}
