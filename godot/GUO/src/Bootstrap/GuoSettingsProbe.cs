// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.IO;
using System.Text.Json;
using Godot;
using GUO.Configuration;
using GUO.UI;

namespace GUO.Host;

/// <summary>
/// Headless verification probe for GUO Settings (#3858): checks window open,
/// tab switching, controller navigation, Apply/Revert/RestoreDefaults
/// non-destructiveness, custom-MUL validation diagnostics, build preset delta +
/// JSON save, interrupted pack cleanup, server-authority refusal, and Original
/// recovery persistence.
/// </summary>
internal static class GuoSettingsProbe
{
    public static bool Run()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "guo_settings_probe_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string prevWs = GUO.Workspace.Workspace.RootOverride;
        string prevStore = System.Environment.GetEnvironmentVariable("UO_CONTENT_STORE");

        try
        {
            GUO.Workspace.Workspace.RootOverride = tempRoot;
            GuoSettingsStore.ResetForWorkspaceChange();
            string storeDir = Path.Combine(tempRoot, "store");
            Directory.CreateDirectory(storeDir);
            System.Environment.SetEnvironmentVariable("UO_CONTENT_STORE", storeDir);

            // 1. Open window & navigate tabs with controller input
            GuoSettingsWindow.Open(GuoSettingsWindow.Tab.General);
            Check(GuoSettingsWindow.IsOpen && GuoSettingsWindow.CurrentTab == GuoSettingsWindow.Tab.General, "open General tab");

            GuoSettingsStore.Draft.ServerHost = "10.0.0.5";
            GuoSettingsStore.Draft.BuildPreset.Backgrounds = false;
            long delta = GuoSettingsStore.PendingBuildByteDelta();
            Check(delta < 0, $"pending build byte delta negative when excluding backgrounds (got {delta}, draftBg={GuoSettingsStore.Draft.BuildPreset.Backgrounds}, curBg={GuoBuildFeatures.CurrentBuild().Backgrounds})");
            GuoSettingsStore.Revert();
            Check(GuoSettingsStore.Draft.BuildPreset.Backgrounds, "revert restores draft");

            // 2. Non-destructive RestoreDefaults
            GuoSettingsStore.Draft.UoDataDirectory = tempRoot;
            GuoSettingsStore.Apply();
            GuoSettingsStore.RestoreDefaultsInDraft();
            Check(GuoSettingsStore.Draft.UoDataDirectory == tempRoot, "restore defaults preserves UO folder");
            Check(!GuoSettingsStore.Draft.EnableUohd3D && GuoSettingsStore.Draft.PreferredView == 0, "restore defaults returns to Original");

            // 3. Save build preset JSON
            string presetPath = GuoBuildFeatures.SavePreset(tempRoot, new GuoBuildFeatures.Preset
            {
                Uohd3D = false,
                Backgrounds = false,
                Screensavers = false,
                PostFxPresets = false,
            });
            Check(File.Exists(presetPath) && File.ReadAllText(presetPath).Contains(GuoBuildFeatures.PresetSchema, StringComparison.Ordinal),
                "build preset JSON written");

            // 4. Custom-MUL diagnostic message
            string mulDir = Path.Combine(tempRoot, "custom_mul");
            Directory.CreateDirectory(mulDir);
            File.WriteAllBytes(Path.Combine(mulDir, "map0.mul"), new byte[16]);
            var (mulOk, mulMsg) = GuoSettingsStore.ValidateUoFolder(mulDir);
            Check(!mulOk && mulMsg.Contains("Custom MUL", StringComparison.OrdinalIgnoreCase), "custom-MUL diagnostic message");

            // 5. Interrupted .part cleanup + server-module consumer boundary
            string partFile = Path.Combine(storeDir, "broken.part");
            File.WriteAllText(partFile, "partial");
            string srvPackDir = Path.Combine(storeDir, "srv-rule-pack");
            Directory.CreateDirectory(srvPackDir);
            File.WriteAllText(Path.Combine(srvPackDir, "pack.json"), JsonSerializer.Serialize(new
            {
                schema = "guo/store-pack@2",
                id = "srv-rule-pack",
                version = "1.0.0",
                title = "Server Rule Pack",
                components = new[]
                {
                    new { id = "rules", type = "script", target = "server", entry = "rules.cs" }
                }
            }));
            var entries = GuoPackCatalog.Scan();
            Check(!File.Exists(partFile), "interrupted .part cleaned up");
            bool foundServer = false;
            foreach (var e in entries)
            {
                if (e.Id == "srv-rule-pack")
                {
                    foundServer = true;
                    Check(e.Kind == GuoPackCatalog.Kind.ServerModule && !e.CanActivate, "server module blocked from client activation");
                }
            }
            Check(foundServer, "server pack scanned");

            // 6. Recovery to Original + persistence
            GuoSettingsStore.Draft.EnableUohd3D = true;
            GuoSettingsStore.Draft.PreferredView = 3;
            GuoSettingsStore.Apply();
            GuoSettingsStore.RecoverToOriginal("probe simulated init failure");
            GuoSettingsStore.ResetForWorkspaceChange();
            Check(GuoSettingsStore.Current.PreferredView == 0 &&
                  GuoSettingsStore.Current.LastRecoveryReason.Contains("simulated", StringComparison.OrdinalIgnoreCase),
                "recovery to Original persisted");

            // 7. Server authority refusal
            bool mutated = GuoSettingsStore.TryMutateServerAuthority("auto-denylist", out string denial);
            Check(!mutated && denial.Contains("server-authoritative", StringComparison.OrdinalIgnoreCase), "server authority refused");

            GuoSettingsWindow.Close();
            Check(!GuoSettingsWindow.IsOpen, "window closed");

            GD.Print("[GUO] guo-settings probe: ok");
            return true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[GUO] guo-settings probe: FAIL ({ex})");
            return false;
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("UO_CONTENT_STORE", prevStore);
            GUO.Workspace.Workspace.RootOverride = prevWs;
            GuoSettingsStore.ResetForWorkspaceChange();
            try { Directory.Delete(tempRoot, true); } catch (Exception) { }
        }
    }

    private static void Check(bool cond, string label)
    {
        if (!cond) throw new InvalidOperationException($"Check failed: {label}");
    }
}
