#if TOOLS
namespace GUO.Editor;

using System;
using System.IO;
using System.Linq;

/// <summary>
/// The benchmark edits the map and saves it, so it only ever works in a project its launcher made for this run: an empty
/// folder holding one marker file with a random token. The launcher passes the folder and the token; anything else is
/// refused before a window or a cell is changed.
/// </summary>
internal static class BenchSafety
{
    public const string Marker = "guo-map-bench.token";
    /// <summary>Written when a run takes the folder, so no second run (a reload, a reuse) can take it again.</summary>
    public const string Claimed = "guo-map-bench.claimed";

    /// <summary>The path with every link in it followed.</summary>
    public static string RealPath(string path) => Resolve(Path.GetFullPath(path), 0).TrimEnd('/', '\\');

    private static string Resolve(string full, int depth)
    {
        if (depth > 32) throw new IOException($"too many links in {full}");
        string at = Path.GetPathRoot(full);
        foreach (string part in full.Substring(at.Length).Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
        {
            at = Path.Combine(at, part);
            FileSystemInfo info = Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at);
            if (info.LinkTarget != null) at = Resolve(info.ResolveLinkTarget(true).FullName, depth + 1);
        }

        return at;
    }

    private static bool Same(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>A run writes only into its own new folder: the one that holds its project, with no result in it.</summary>
    public static void Fresh(string outDir, string project)
    {
        if (string.IsNullOrWhiteSpace(project) || !Same(RealPath(Path.GetDirectoryName(RealPath(project))), RealPath(outDir)))
            throw new InvalidOperationException("refused: the output folder is not the run's own, the one that holds its world project");
        if (File.Exists(Path.Combine(outDir, "result.json")) || Directory.Exists(Path.Combine(outDir, "pictures")))
            throw new InvalidOperationException("refused: the output folder already holds a run");
    }

    /// <summary>Before anything: the project the editor will open is this run's own fresh folder. Takes it.</summary>
    public static void Claim(string configured, string project, string token)
    {
        if (string.IsNullOrWhiteSpace(project) || string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("refused: no throwaway project and token; start the benchmark with tools/map_editor_bench/run.py");
        Match(configured, project, token);
        string[] found = Directory.EnumerateFileSystemEntries(RealPath(project)).Select(Path.GetFileName).ToArray();
        if (found.Length != 1 || found[0] != Marker)
            throw new InvalidOperationException($"refused: the world project folder is not fresh, it holds: {string.Join(", ", found.Take(8))}");
        using var claim = new FileStream(Path.Combine(RealPath(project), Claimed), FileMode.CreateNew);
    }

    /// <summary><paramref name="open"/> is the folder <paramref name="project"/> names, links followed, and it holds the token.</summary>
    public static void Match(string open, string project, string token)
    {
        if (string.IsNullOrWhiteSpace(open))
            throw new InvalidOperationException("refused: no world project is configured or open");
        string want = RealPath(project);
        if (!Same(RealPath(open), want))
            throw new InvalidOperationException("refused: the world project that is open is not the one made for this run");
        string marker = Path.Combine(want, Marker);
        if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != token)
            throw new InvalidOperationException("refused: the world project does not hold this run's token");
    }
}
#endif
