// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using GUO.Host;
using GUO.Renderer.Uohd;

namespace GUO.Configuration;

/// <summary>
/// Shared player-facing GUO settings state (#3858), persisted in
/// <c>guo_settings.json</c> inside the active workspace. Synchronizes cleanly
/// with ClassicUO <see cref="Settings"/>, <see cref="Profile"/>, and
/// <see cref="GuoBuildFeatures"/> without requiring a terminal.
/// </summary>
internal static class GuoSettingsStore
{
    public const string FileName = "guo_settings.json";
    private const string SchemaVersion = "guo/settings@1";

    internal sealed class State
    {
        [JsonPropertyName("schema")] public string Schema { get; set; } = SchemaVersion;
        [JsonPropertyName("uo_data_directory")] public string UoDataDirectory { get; set; } = "";
        [JsonPropertyName("enable_uohd_3d")] public bool EnableUohd3D { get; set; }
        [JsonPropertyName("preferred_view")] public int PreferredView { get; set; }
        [JsonPropertyName("uohd_world_models")] public bool UohdWorldModels { get; set; } = true;
        [JsonPropertyName("uohd_lighting")] public bool UohdLighting { get; set; } = true;
        [JsonPropertyName("uohd_smooth_art")] public bool UohdSmoothArt { get; set; }
        [JsonPropertyName("uohd_follow_heading")] public bool UohdFollowHeading { get; set; }
        [JsonPropertyName("use_downloaded_models")] public bool UseDownloadedModels { get; set; } = true;
        [JsonPropertyName("model_pack_url")] public string ModelPackUrl { get; set; } = "";
        [JsonPropertyName("active_store_packs")] public List<string> ActiveStorePacks { get; set; } = new();
        [JsonPropertyName("build_preset")] public GuoBuildFeatures.Preset BuildPreset { get; set; } = GuoBuildFeatures.CurrentBuild();
        [JsonPropertyName("server_host")] public string ServerHost { get; set; } = "";
        [JsonPropertyName("server_port")] public int ServerPort { get; set; } = 2593;
        [JsonPropertyName("last_recovery_reason")] public string LastRecoveryReason { get; set; } = "";

        public State Clone() => new()
        {
            Schema = Schema,
            UoDataDirectory = UoDataDirectory ?? "",
            EnableUohd3D = EnableUohd3D,
            PreferredView = PreferredView,
            UohdWorldModels = UohdWorldModels,
            UohdLighting = UohdLighting,
            UohdSmoothArt = UohdSmoothArt,
            UohdFollowHeading = UohdFollowHeading,
            UseDownloadedModels = UseDownloadedModels,
            ModelPackUrl = ModelPackUrl ?? "",
            ActiveStorePacks = ActiveStorePacks != null ? new List<string>(ActiveStorePacks) : new List<string>(),
            BuildPreset = BuildPreset?.Clone() ?? GuoBuildFeatures.CurrentBuild(),
            ServerHost = ServerHost ?? "",
            ServerPort = ServerPort > 0 ? ServerPort : 2593,
            LastRecoveryReason = LastRecoveryReason ?? "",
        };

        public bool Matches(State other)
        {
            if (other == null) return false;
            return string.Equals(UoDataDirectory ?? "", other.UoDataDirectory ?? "", StringComparison.Ordinal)
                && EnableUohd3D == other.EnableUohd3D
                && PreferredView == other.PreferredView
                && UohdWorldModels == other.UohdWorldModels
                && UohdLighting == other.UohdLighting
                && UohdSmoothArt == other.UohdSmoothArt
                && UohdFollowHeading == other.UohdFollowHeading
                && UseDownloadedModels == other.UseDownloadedModels
                && string.Equals(ModelPackUrl ?? "", other.ModelPackUrl ?? "", StringComparison.Ordinal)
                && string.Equals(ServerHost ?? "", other.ServerHost ?? "", StringComparison.Ordinal)
                && ServerPort == other.ServerPort
                && (BuildPreset?.Matches(other.BuildPreset) ?? other.BuildPreset == null)
                && SetEquals(ActiveStorePacks, other.ActiveStorePacks);
        }

        private static bool SetEquals(List<string> a, List<string> b)
        {
            var left = new HashSet<string>(a ?? new(), StringComparer.OrdinalIgnoreCase);
            var right = new HashSet<string>(b ?? new(), StringComparer.OrdinalIgnoreCase);
            return left.SetEquals(right);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static State _committed;
    private static State _draft;
    private static string _loadedPath;

    public static event Action Changed;

    public static string FilePath => Path.Combine(GUO.Workspace.Workspace.Root, FileName);

    public static State Current
    {
        get
        {
            EnsureLoaded();
            return _committed;
        }
    }

    public static State Draft
    {
        get
        {
            EnsureLoaded();
            return _draft;
        }
    }

    public static bool HasPendingChanges => !Draft.Matches(Current);

    public static void ResetForWorkspaceChange()
    {
        _committed = null;
        _draft = null;
        _loadedPath = null;
    }

    public static void EnsureLoaded()
    {
        string path = FilePath;
        if (_committed != null && string.Equals(_loadedPath, path, StringComparison.Ordinal))
            return;

        _loadedPath = path;
        State loaded = null;
        try
        {
            if (File.Exists(path))
                loaded = JsonSerializer.Deserialize<State>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[GUO] guo_settings.json unreadable ({ex.Message}); using defaults.");
        }

        _committed = loaded ?? new State();
        _committed.BuildPreset ??= GuoBuildFeatures.CurrentBuild();
        _committed.ActiveStorePacks ??= new List<string>();
        SyncFromRuntime(_committed);
        _draft = _committed.Clone();
    }

    public static void BeginEdit()
    {
        EnsureLoaded();
        SyncFromRuntime(_committed);
        _draft = _committed.Clone();
    }

    public static void Revert()
    {
        EnsureLoaded();
        _draft = _committed.Clone();
    }

    /// <summary>
    /// Restores GUO settings in the staged draft to safe defaults on Original
    /// without deleting player UO data, profiles, or installed packs.
    /// </summary>
    public static void RestoreDefaultsInDraft()
    {
        EnsureLoaded();
        string preservedData = _draft.UoDataDirectory;
        string preservedHost = _draft.ServerHost;
        int preservedPort = _draft.ServerPort;
        _draft = new State
        {
            UoDataDirectory = preservedData,
            EnableUohd3D = false,
            PreferredView = 0,
            UohdWorldModels = true,
            UohdLighting = true,
            UohdSmoothArt = false,
            UohdFollowHeading = false,
            UseDownloadedModels = true,
            ModelPackUrl = "",
            ActiveStorePacks = new List<string>(),
            BuildPreset = GuoBuildFeatures.CurrentBuild(),
            ServerHost = preservedHost,
            ServerPort = preservedPort > 0 ? preservedPort : 2593,
            LastRecoveryReason = "",
        };
    }

    public static void Apply()
    {
        EnsureLoaded();
        if (!GuoBuildFeatures.Uohd3DIncluded)
        {
            _draft.EnableUohd3D = false;
            _draft.PreferredView = 0;
        }
        else if (!_draft.EnableUohd3D)
        {
            _draft.PreferredView = 0;
        }
        else
        {
            _draft.PreferredView = Math.Clamp(_draft.PreferredView, 0, 3);
        }

        _committed = _draft.Clone();
        SyncToRuntime(_committed);
        Save(_committed);
        Changed?.Invoke();
    }

    public static void RecoverToOriginal(string reason)
    {
        EnsureLoaded();
        _committed.PreferredView = 0;
        _committed.LastRecoveryReason = reason ?? "3D view initialization failed";
        _draft = _committed.Clone();

        Profile p = ProfileManager.CurrentProfile;
        if (p != null)
        {
            p.UohdView = (int)WorldProjection.Original;
            if (!string.IsNullOrEmpty(ProfileManager.ProfilePath))
                try { ProfileManager.Save(p, ProfileManager.ProfilePath); } catch (Exception) { }
        }

        Save(_committed);
        Changed?.Invoke();
    }

    public static long PendingBuildByteDelta()
    {
        EnsureLoaded();
        long current = GuoBuildFeatures.SelectedOptionalBytes(GuoBuildFeatures.CurrentBuild());
        long target = GuoBuildFeatures.SelectedOptionalBytes(_draft.BuildPreset ?? GuoBuildFeatures.CurrentBuild());
        return target - current;
    }

    public static bool IsValidHttpsUrl(string raw, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = "";
            return true;
        }
        if (Uri.TryCreate(raw.Trim(), UriKind.Absolute, out Uri uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            normalized = uri.AbsoluteUri;
            return true;
        }
        normalized = "";
        return false;
    }

    public static (bool Ok, string Message) ValidateUoFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return (false, "No UO folder selected.");
        if (!Directory.Exists(folder))
            return (false, $"Folder does not exist: {folder}");

        string missing = DataSources.Validate(folder);
        if (missing == null)
            return (true, "Valid UO install (required client files verified).");

        if (DataSources.HasCustomMapFiles(folder))
        {
            return (false,
                $"Custom MUL/UOP map files detected, but required base client files are missing ({missing}). " +
                DataSources.CustomMapPairingHint);
        }

        return (false, $"Missing required UO files: {missing}.");
    }

    public static string FreeSpaceText(string folder)
    {
        try
        {
            string probe = Path.GetFullPath(string.IsNullOrWhiteSpace(folder) ? GUO.Workspace.Workspace.Root : folder);
            DriveInfo best = null;
            int bestLen = -1;
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    string root = d.RootDirectory.FullName;
                    if (probe.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                        && root.Length > bestLen)
                    {
                        best = d;
                        bestLen = root.Length;
                    }
                }
                catch (Exception) { }
            }
            if (best == null)
            {
                string root = Path.GetPathRoot(probe);
                if (!string.IsNullOrEmpty(root))
                {
                    var d = new DriveInfo(root);
                    if (d.IsReady) best = d;
                }
            }
            if (best == null) return "unknown";
            return $"{best.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0):F1} GB free on {best.Name}";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    /// <summary>
    /// Explicit server-authority boundary: client controls cannot enable or
    /// mutate host-owned shard rules.
    /// </summary>
    public static bool TryMutateServerAuthority(string ruleName, out string denial)
    {
        denial = $"Refused: '{ruleName}' is server-authoritative and controlled only by the shard operator.";
        return false;
    }

    private static void SyncFromRuntime(State s)
    {
        Settings g = Settings.GlobalSettings;
        if (g != null)
        {
            if (string.IsNullOrWhiteSpace(s.UoDataDirectory) && !string.IsNullOrWhiteSpace(g.UltimaOnlineDirectory))
                s.UoDataDirectory = g.UltimaOnlineDirectory;
            if (string.IsNullOrWhiteSpace(s.ServerHost) && !string.IsNullOrWhiteSpace(g.IP))
                s.ServerHost = g.IP;
            if (g.Port > 0 && s.ServerPort <= 0)
                s.ServerPort = g.Port;
        }

        Profile p = ProfileManager.CurrentProfile;
        if (p != null)
        {
            if (p.UohdView is >= 1 and <= 3 && WorldView.Offered)
                s.EnableUohd3D = true;
            s.PreferredView = Math.Clamp(p.UohdView, 0, 3);
            s.UohdWorldModels = p.UohdWorldModels;
            s.UohdLighting = p.UohdLighting;
            s.UohdSmoothArt = p.UohdSmoothArt;
            s.UohdFollowHeading = p.UohdFollowHeading;
            s.UseDownloadedModels = p.UohdDownloadedModels;
        }
    }

    private static void SyncToRuntime(State s)
    {
        Settings g = Settings.GlobalSettings;
        if (g != null)
        {
            bool dirty = false;
            if (!string.IsNullOrWhiteSpace(s.UoDataDirectory) &&
                !string.Equals(g.UltimaOnlineDirectory, s.UoDataDirectory, StringComparison.Ordinal))
            {
                g.UltimaOnlineDirectory = s.UoDataDirectory;
                dirty = true;
            }
            if (!string.IsNullOrWhiteSpace(s.ServerHost) &&
                !string.Equals(g.IP, s.ServerHost, StringComparison.Ordinal))
            {
                g.IP = s.ServerHost;
                dirty = true;
            }
            if (s.ServerPort > 0 && g.Port != s.ServerPort)
            {
                g.Port = (ushort)Math.Clamp(s.ServerPort, 1, 65535);
                dirty = true;
            }
            if (dirty)
            {
                try { g.Save(); } catch (Exception) { }
            }
        }

        Profile p = ProfileManager.CurrentProfile;
        if (p != null)
        {
            p.UohdView = s.EnableUohd3D && WorldView.Offered ? Math.Clamp(s.PreferredView, 0, 3) : 0;
            p.UohdWorldModels = s.UohdWorldModels;
            p.UohdLighting = s.UohdLighting;
            p.UohdSmoothArt = s.UohdSmoothArt;
            p.UohdFollowHeading = s.UohdFollowHeading;
            p.UohdDownloadedModels = s.UseDownloadedModels;
            if (!string.IsNullOrEmpty(ProfileManager.ProfilePath))
                try { ProfileManager.Save(p, ProfileManager.ProfilePath); } catch (Exception) { }
        }
    }

    public static void OnProfileLoaded(Profile p)
    {
        if (p == null) return;
        EnsureLoaded();
        if (!File.Exists(FilePath)) return;
        p.UohdView = _committed.EnableUohd3D && WorldView.Offered ? Math.Clamp(_committed.PreferredView, 0, 3) : 0;
        p.UohdWorldModels = _committed.UohdWorldModels;
        p.UohdLighting = _committed.UohdLighting;
        p.UohdSmoothArt = _committed.UohdSmoothArt;
        p.UohdFollowHeading = _committed.UohdFollowHeading;
        p.UohdDownloadedModels = _committed.UseDownloadedModels;
    }

    private static void Save(State s)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            GUO.Workspace.Workspace.WriteAtomic(FilePath, JsonSerializer.Serialize(s, JsonOptions) + "\n");
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[GUO] Could not write {FilePath}: {ex.Message}");
        }
    }
}
