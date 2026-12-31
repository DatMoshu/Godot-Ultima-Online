// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using GUO.Configuration;
using GUO.Game.WorldModels;

namespace GUO.Renderer.Uohd;

/// <summary>
///     The one installed model pack: a file in the 3D view's shared folder (<see cref="UohdAssets.Root" />). The player
///     installs it from a file they have. GUO starts no download by itself.
/// </summary>
internal static class ModelPackFile
{
    internal const string UseLabel = "Use downloaded models", InstallLabel = "Install", RemoveLabel = "Remove", PageLabel = "Get models";
    private const string FileName = "model_pack.zip";

    internal static string Installed => Path.Combine(Folder ?? UohdAssets.Root, FileName);

    /// <summary>Set by the offline check only, which must not touch a pack the player installed.</summary>
    internal static string Folder { get; set; }

    /// <summary>Goes up when a pack is installed or removed. An open view then reads it again.</summary>
    internal static int Revision { get; private set; }

    /// <summary>The page to get a pack from: GUO_MODEL_PACK_URL env override, else GUO Settings model_pack_url.</summary>
    internal static string Address
    {
        get
        {
            string env = System.Environment.GetEnvironmentVariable("GUO_MODEL_PACK_URL")?.Trim();
            if (Uri.TryCreate(env, UriKind.Absolute, out var envAddr) && envAddr.Scheme == Uri.UriSchemeHttps)
                return envAddr.AbsoluteUri;
            string configured = GuoSettingsStore.Current.ModelPackUrl?.Trim();
            return Uri.TryCreate(configured, UriKind.Absolute, out var cfgAddr) && cfgAddr.Scheme == Uri.UriSchemeHttps
                ? cfgAddr.AbsoluteUri
                : null;
        }
    }

    private static volatile string _problem;
    private static (string Path, long Size, DateTime Time, string[] Lines) _described;

    private static string Reason(Exception ex) => ex.Message.TrimEnd('.', ' ');

    internal static void Reject(Exception why)
    {
        _problem = Reason(why);
        Godot.GD.PushWarning($"[UOHD] Downloaded models: not usable, {why.Message}. Using the shapes from your UO art.");
    }

    internal static void Accept() => _problem = null;

    /// <summary>What the options page says: whether a pack is there, which, how large, and who made it.</summary>
    internal static string[] Describe()
    {
        var file = new FileInfo(Installed);
        if (!file.Exists) return ["No downloaded models. Buildings are shaped from your UO art."];
        if (_problem != null) return [$"The installed models cannot be used: {_problem}."];
        if (_described.Lines != null && _described.Path == file.FullName && _described.Size == file.Length && _described.Time == file.LastWriteTimeUtc)
            return _described.Lines;
        string[] lines;
        try
        {
            var pack = ModelPack.Load(file.FullName);
            lines = new string[pack.Sources.Count + 1];
            lines[0] = FormattableString.Invariant($"Installed: {pack.Name} ({Math.Max(.1, file.Length / 1048576.0):F1} MB)");
            for (int i = 0; i < pack.Sources.Count; i++)
                lines[i + 1] = $"{pack.Sources[i].Objects} shapes. {pack.Sources[i].Credit}. Licence: {pack.Sources[i].Licence}";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return [$"The installed models cannot be used: {Reason(ex)}."];
        }
        _described = (file.FullName, file.Length, file.LastWriteTimeUtc, lines);
        return lines;
    }

    /// <summary>
    ///     Checks a pack and puts a copy in place. The one before stays until the new one is complete. Returns what to
    ///     tell the player.
    /// </summary>
    internal static string Install(string path)
    {
        string part = Installed + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(Installed), StringComparison.OrdinalIgnoreCase))
                return "That is the installed file.";
            // The copy is what gets checked, so what is installed is what was checked.
            long size = new FileInfo(path).Length;
            if (size > ModelPack.MaxFileBytes) return "Not installed: the file is too large for a model pack.";
            Directory.CreateDirectory(Path.GetDirectoryName(Installed)!);
            File.Copy(path, part, true);
            if (CharacterPack.TryInstall(part, out string message)) return message;
            string name = ModelPack.Load(part).Name;
            File.Move(part, Installed, true);
            Accept();
            Revision++;
            return $"Installed {name}.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"Not installed: {Reason(ex)}.";
        }
        finally
        {
            try { File.Delete(part); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static Task<string> InstallAsync(string path) => Task.Run(() => Install(path));

    internal static async Task<string> DownloadAndInstallAsync(string url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps)
            return "Not installed: model pack URL must use https://.";

        string dlPart = Installed + "." + Guid.NewGuid().ToString("N") + ".download.part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Installed)!);
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GUO-ModelPack/1");
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                return "Not installed: redirect left https://.";
            if (!response.IsSuccessStatusCode)
                return $"Not installed: HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";

            long total = 0;
            byte[] buffer = new byte[64 * 1024];
            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var output = File.Create(dlPart))
            {
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > ModelPack.MaxFileBytes)
                        return "Not installed: the file is too large for a model pack.";
                    await output.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                }
            }
            return Install(dlPart);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return $"Not installed: {Reason(ex)}.";
        }
        finally
        {
            try { File.Delete(dlPart); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static string Remove()
    {
        try
        {
            if (!File.Exists(Installed)) return "No downloaded models are installed.";
            File.Delete(Installed);
            Accept();
            Revision++;
            return "The downloaded models are removed.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Not removed: {Reason(ex)}.";
        }
    }
}
