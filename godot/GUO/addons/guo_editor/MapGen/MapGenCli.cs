#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Runs the map generator CLI (tools/mapgen, ADR-0030) as a process: <c>python tools/mapgen/run.py</c>
/// makes the map and builds its C# step on first use. Every stdout line is one JSON value (docs/data_formats.md §26); callbacks run on the
/// reader thread, so a UI marshals them itself.
/// </summary>
public static class MapGenCli
{
    /// <summary>Where the tab's runs go under UO_BUILD_DIR, never the install.</summary>
    public static string RunsRoot => Path.Combine(EditorData.BuildDirectory, "mapgen", "runs");

    /// <summary>A fresh folder name for a map: time, land shape and seed.</summary>
    public static string NewRunDir(string land, long seed) => Fresh(Path.Combine(RunsRoot, $"{DateTime.Now:yyyyMMdd-HHmmss}-{land}-{seed}"));

    /// <summary>The path itself, or with -2, -3 ... when it is taken.</summary>
    public static string Fresh(string dir)
    {
        string free = dir;
        for (int i = 2; Directory.Exists(free); i++) free = $"{dir}-{i}";
        return free;
    }

    /// <summary>A fresh world project folder beside the editor's own (UO_WORLD_PROJECT's parent).</summary>
    public static string NewWorldProjectDir(string runDir)
    {
        string parent = Path.GetDirectoryName(Path.GetFullPath(EditorData.ProjectRoot())) ?? Path.Combine(EditorData.RepoRoot, "build", "world");
        string name = "generated-" + Path.GetFileName(runDir.TrimEnd('\\', '/'));
        return Fresh(Path.Combine(parent, name));
    }

    /// <summary>
    /// The world project an export of <paramref name="runDir"/> wrote: a generated-* folder beside the
    /// editor's own whose generated.json names this run and hash. Null when there is none.
    /// </summary>
    public static string FindWorldProject(string runDir, string hash)
    {
        string parent = Path.GetDirectoryName(Path.GetFullPath(EditorData.ProjectRoot())) ?? Path.Combine(EditorData.RepoRoot, "build", "world");
        string name = "generated-" + Path.GetFileName(runDir.TrimEnd('\\', '/'));
        if (!Directory.Exists(parent)) return null;
        string run = Path.GetFullPath(runDir).TrimEnd('\\', '/');
        foreach (string dir in Directory.GetDirectories(parent, name + "*").OrderByDescending(Directory.GetLastWriteTimeUtc))
        {
            string marker = Path.Combine(dir, "generated.json");
            if (!File.Exists(marker)) continue;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(marker));
                var root = doc.RootElement;
                if (root.GetProperty("hash").GetString() != hash) continue;
                if (root.TryGetProperty("run", out var r) && r.GetString() is string named
                    && !string.Equals(Path.GetFullPath(named).TrimEnd('\\', '/'), run, StringComparison.OrdinalIgnoreCase)) continue;
                return dir;
            }
            catch (IOException) { }
            catch (System.Text.Json.JsonException) { }
        }

        return null;
    }

    /// <summary>Runs one command to completion. <paramref name="onJson"/> gets each stdout line parsed; stderr goes to <paramref name="onLog"/>.</summary>
    public static Task<int> RunAsync(IReadOnlyList<string> args, Action<JsonElement> onJson, Action<string> onLog, CancellationToken cancel)
    {
        return Task.Run(() =>
        {
            if (cancel.IsCancellationRequested) return -1;
            string python = EditorData.Python();
            string entryPoint = Path.Combine(EditorData.RepoRoot, "tools", "mapgen", "run.py");
            if (!File.Exists(entryPoint))
            {
                onLog("MapGen's tools/mapgen/run.py is missing. Open the Godot project from a complete GUO checkout.");
                return 2;
            }
            var psi = new ProcessStartInfo(python)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = EditorData.RepoRoot,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["PYTHONUNBUFFERED"] = "1";
            psi.ArgumentList.Add(entryPoint);
            foreach (string a in args)
            {
                psi.ArgumentList.Add(a);
            }

            using var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data))
                {
                    return;
                }

                try
                {
                    using JsonDocument doc = JsonDocument.Parse(e.Data);
                    onJson(doc.RootElement.Clone());
                }
                catch (JsonException)
                {
                    onLog(e.Data);
                }
            };
            p.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    onLog(e.Data);
                }
            };
            try
            {
                p.Start();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                string message = $"Could not start Python ({python}). Install Python 3.12 or set UO_PYTHON, then retry.";
                onLog(message);
                onJson(JsonSerializer.SerializeToElement(new { @event = "error", message }));
                return 2;
            }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using (cancel.Register(() =>
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                    }
                }
                catch (InvalidOperationException)
                {
                }
            }))
            {
                p.WaitForExit();
            }

            return cancel.IsCancellationRequested ? -1 : p.ExitCode;
        }, CancellationToken.None);
    }
}
#endif
