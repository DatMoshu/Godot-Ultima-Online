// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Gumps;
using GUO.Host;
using GUO.Input.Touch;
using GUO.Input.Touch.Pregame;
using GUO.Network;
using GUO.Renderer.Uohd;

namespace GUO.UI;

/// <summary>
/// Discoverable GUO Settings window (#3858): General / Client / Server tabs
/// exposed before login and from Options, navigable by controller, touch, and
/// keyboard, fitting 1280x800 without requiring a terminal.
/// </summary>
internal sealed partial class GuoSettingsWindow : CanvasLayer
{
    internal enum Tab { General = 0, Client = 1, Server = 2 }

    private static GuoSettingsWindow _instance;
    private readonly FingerAsMouse _finger = new();

    private ColorRect _backdrop;
    private PanelContainer _card;
    private Tab _tab = Tab.General;
    private readonly Button[] _tabButtons = new Button[3];
    private readonly ScrollContainer[] _scrolls = new ScrollContainer[3];
    private readonly VBoxContainer[] _pages = new VBoxContainer[3];
    private Label _pendingLabel, _statusBanner, _hintLabel;
    private Button _restoreBtn, _revertBtn, _applyBtn, _backBtn;
    private LineEdit _hostEdit, _portEdit, _modelPackUrlEdit;
    private OptionButton _serverSelect;
    private FileDialog _folderDialog, _packDialog;
    private readonly List<ServerEntry> _serverEntries = new();
    private float _stickCooldown;

    public static bool IsOpen => _instance != null && IsInstanceValid(_instance) && _instance.IsInsideTree() && _instance.Visible;

    public static Tab CurrentTab => IsOpen ? _instance._tab : Tab.General;

    public static void Open(Tab initialTab = Tab.General)
    {
        SceneTree tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null) return;

        GuoSettingsStore.BeginEdit();
        if (_instance == null || !IsInstanceValid(_instance))
        {
            _instance = new GuoSettingsWindow { Layer = 129 };
            tree.Root.AddChild(_instance);
        }

        _instance.Visible = true;
        _instance.SwitchTab(initialTab);
        _instance.RebuildAll();
        _instance.FocusFirstInTab();
        GD.Print($"[GUO] guo-settings: opened ({initialTab})");
    }

    public static void Close()
    {
        if (_instance == null || !IsInstanceValid(_instance)) return;
        _instance.Visible = false;
        GD.Print("[GUO] guo-settings: closed");
    }

    public static void Toggle(Tab initialTab = Tab.General)
    {
        if (IsOpen) Close();
        else Open(initialTab);
    }

    public static bool OwnsInput(InputEvent e)
    {
        if (!IsOpen) return false;
        if (_instance._finger.Pushing) return true;
        if (e is InputEventScreenTouch or InputEventScreenDrag)
        {
            _instance._finger.Take(e, new Rect2(Vector2.Zero, _instance.GetViewport().GetVisibleRect().Size), _instance.GetViewport());
            return true;
        }
        return e is InputEventMouse or InputEventKey or InputEventJoypadButton or InputEventJoypadMotion;
    }

    public override void _Ready()
    {
        BuildChrome();
        GetViewport().SizeChanged += LayoutCard;
        LayoutCard();
    }

    public override void _ExitTree()
    {
        if (_instance == this) _instance = null;
    }

    public override void _Process(double delta)
    {
        if (_stickCooldown > 0) _stickCooldown = Math.Max(0, _stickCooldown - (float)delta);
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible) return;
        if ((_folderDialog != null && _folderDialog.Visible) || (_packDialog != null && _packDialog.Visible))
            return;

        if (e is InputEventKey k && k.Pressed && !k.Echo)
        {
            if (k.Keycode == Key.Escape)
            {
                Close();
                GetViewport().SetInputAsHandled();
                return;
            }
            if (k.Keycode == Key.S && k.CtrlPressed)
            {
                DoApply();
                GetViewport().SetInputAsHandled();
                return;
            }
            if (k.Keycode == Key.F10)
            {
                Close();
                GetViewport().SetInputAsHandled();
                return;
            }
        }
        else if (e is InputEventJoypadButton jb && jb.Pressed)
        {
            switch (jb.ButtonIndex)
            {
                case JoyButton.LeftShoulder:
                    SwitchTab((Tab)(((int)_tab + 2) % 3));
                    FocusFirstInTab();
                    GetViewport().SetInputAsHandled();
                    return;
                case JoyButton.RightShoulder:
                    SwitchTab((Tab)(((int)_tab + 1) % 3));
                    FocusFirstInTab();
                    GetViewport().SetInputAsHandled();
                    return;
                case JoyButton.B:
                    Close();
                    GetViewport().SetInputAsHandled();
                    return;
                case JoyButton.X:
                    DoRevert();
                    GetViewport().SetInputAsHandled();
                    return;
                case JoyButton.Start:
                    DoApply();
                    GetViewport().SetInputAsHandled();
                    return;
                case JoyButton.A:
                    ActivateFocused();
                    GetViewport().SetInputAsHandled();
                    return;
                case JoyButton.DpadUp:
                    MoveFocus(-1);
                    GetViewport().SetInputAsHandled();
                    return;
                case JoyButton.DpadDown:
                    MoveFocus(1);
                    GetViewport().SetInputAsHandled();
                    return;
                case JoyButton.DpadLeft:
                    StepFocused(-1);
                    GetViewport().SetInputAsHandled();
                    return;
                case JoyButton.DpadRight:
                    StepFocused(1);
                    GetViewport().SetInputAsHandled();
                    return;
            }
        }
        else if (e is InputEventJoypadMotion jm && _stickCooldown <= 0 && Math.Abs(jm.AxisValue) > 0.65f)
        {
            if (jm.Axis == JoyAxis.LeftY)
            {
                MoveFocus(jm.AxisValue > 0 ? 1 : -1);
                _stickCooldown = 0.22f;
                GetViewport().SetInputAsHandled();
            }
            else if (jm.Axis == JoyAxis.LeftX)
            {
                StepFocused(jm.AxisValue > 0 ? 1 : -1);
                _stickCooldown = 0.22f;
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private void BuildChrome()
    {
        _backdrop = new ColorRect
        {
            Color = new Color(0.02f, 0.03f, 0.04f, 0.78f),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        _backdrop.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_backdrop);

        _card = new PanelContainer
        {
            Theme = UoTheme.Theme,
            TextureFilter = CanvasItem.TextureFilterEnum.Nearest,
        };
        var panelStyle = new StyleBoxFlat
        {
            BgColor = new Color("15191d"),
            BorderColor = new Color("c8a45c"),
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            ContentMarginLeft = 14,
            ContentMarginRight = 14,
            ContentMarginTop = 12,
            ContentMarginBottom = 12,
        };
        _card.AddThemeStyleboxOverride("panel", panelStyle);
        AddChild(_card);

        var rootCol = new VBoxContainer();
        rootCol.AddThemeConstantOverride("separation", 8);
        _card.AddChild(rootCol);

        // Header row
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 8);
        rootCol.AddChild(header);

        var title = MakeLabel("GUO Settings", new Color("f0cf88"), 20);
        header.AddChild(title);

        string[] tabNames = { "General", "Client", "Server" };
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            Button btn = MakeButton(tabNames[i], () =>
            {
                SwitchTab((Tab)idx);
                FocusFirstInTab();
            });
            btn.CustomMinimumSize = new Vector2(110, 32);
            header.AddChild(btn);
            _tabButtons[i] = btn;
        }

        header.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _pendingLabel = MakeLabel("", new Color("abb5ac"), 14);
        header.AddChild(_pendingLabel);

        _statusBanner = MakeLabel("", new Color("8fc79a"), 14);
        _statusBanner.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _statusBanner.Visible = false;
        rootCol.AddChild(_statusBanner);

        // Tab scroll containers
        for (int i = 0; i < 3; i++)
        {
            var scroll = new ScrollContainer
            {
                SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                FollowFocus = true,
                Visible = i == 0,
            };
            var vbox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            vbox.AddThemeConstantOverride("separation", 8);
            scroll.AddChild(vbox);
            rootCol.AddChild(scroll);
            _scrolls[i] = scroll;
            _pages[i] = vbox;
        }

        // Footer row
        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 8);
        rootCol.AddChild(footer);

        _hintLabel = MakeLabel("Controller: D-Pad Move | LB/RB Tab | A Select | X Revert | Start Apply | B Back", new Color("abb5ac"), 13);
        _hintLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _hintLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        footer.AddChild(_hintLabel);

        _restoreBtn = MakeButton("Restore defaults", DoRestoreDefaults);
        _revertBtn = MakeButton("Revert", DoRevert);
        _applyBtn = MakeButton("Apply", DoApply);
        _backBtn = MakeButton("Back", Close);
        footer.AddChild(_restoreBtn);
        footer.AddChild(_revertBtn);
        footer.AddChild(_applyBtn);
        footer.AddChild(_backBtn);
    }

    private void LayoutCard()
    {
        if (_card == null || !IsInsideTree()) return;
        Vector2 vp = GetViewport().GetVisibleRect().Size;
        float w = Math.Min(1120f, Math.Max(420f, vp.X - 32f));
        float h = Math.Min(710f, Math.Max(340f, vp.Y - 32f));
        _card.Position = ((vp - new Vector2(w, h)) / 2f).Floor();
        _card.Size = new Vector2(w, h);
    }

    internal void SwitchTab(Tab tab)
    {
        _tab = tab;
        for (int i = 0; i < 3; i++)
        {
            bool active = i == (int)tab;
            _scrolls[i].Visible = active;
            ApplyButtonStyle(_tabButtons[i], active);
        }
    }

    private void RebuildAll()
    {
        BuildGeneralTab();
        BuildClientTab();
        BuildServerTab();
        UpdatePendingSummary();
    }

    private void BuildGeneralTab()
    {
        VBoxContainer page = _pages[0];
        ClearChildren(page);
        GuoSettingsStore.State draft = GuoSettingsStore.Draft;

        AddSectionHeader(page, "UO Client Data & Discovery");
        var (ok, dataMsg) = GuoSettingsStore.ValidateUoFolder(draft.UoDataDirectory);
        AddSettingRow(
            page,
            "Selected UO install",
            string.IsNullOrWhiteSpace(draft.UoDataDirectory) ? "(none selected)" : draft.UoDataDirectory,
            $"{dataMsg} Storage: {GuoSettingsStore.FreeSpaceText(draft.UoDataDirectory)}.",
            "Applies after restart",
            MakeButton("Choose folder...", PickUoFolder),
            unavailableReason: null,
            valueColor: ok ? new Color("8fc79a") : new Color("e08a7a"));

        // Auto-discovered folders
        IReadOnlyList<string> candidates = DataSources.PlatformDefaults();
        if (candidates.Count > 0)
        {
            var candBox = new HBoxContainer();
            candBox.AddThemeConstantOverride("separation", 6);
            foreach (string cand in candidates)
            {
                var check = GuoSettingsStore.ValidateUoFolder(cand);
                if (!check.Ok) continue;
                string captured = cand;
                Button useBtn = MakeButton($"Use {Path.GetFileName(cand.TrimEnd('/', '\\'))}", () =>
                {
                    draft.UoDataDirectory = captured;
                    RebuildAll();
                    SetStatus($"Staged UO folder: {captured}. Click Apply to save.", true);
                });
                candBox.AddChild(useBtn);
            }
            if (candBox.GetChildCount() > 0)
            {
                AddSettingRow(
                    page,
                    "Discovered installs",
                    $"{candBox.GetChildCount()} valid install(s) found",
                    "Detected standard UO folders on this machine. Selecting one stages it without copying or deleting files.",
                    "Applies after restart",
                    candBox,
                    null);
            }
        }

        AddSectionHeader(page, "Optional Build Components & Packs (Source Build Presets)");
        GuoBuildFeatures.Preset preset = draft.BuildPreset ?? GuoBuildFeatures.CurrentBuild();

        foreach (GuoBuildFeatures.ComponentInfo comp in GuoBuildFeatures.OptionalComponents())
        {
            bool selected = comp.Get(preset);
            var cb = new CheckBox
            {
                Text = selected ? "Included in preset" : "Excluded in preset",
                ButtonPressed = selected,
                FocusMode = Control.FocusModeEnum.All,
            };
            cb.Toggled += on =>
            {
                comp.Set(preset, on);
                cb.Text = on ? "Included in preset" : "Excluded in preset";
                UpdatePendingSummary();
            };
            string status = comp.CompiledIn
                ? $"Compiled in this build ({GuoBuildFeatures.FormatBytes(comp.EstimatedBytes)})"
                : $"Excluded from this build (saves {GuoBuildFeatures.FormatBytes(comp.EstimatedBytes)})";
            AddSettingRow(
                page,
                comp.Title,
                status,
                comp.Description + " Core client, network, classic renderer, fonts and notices remain protected.",
                "Applies at build time",
                cb,
                null,
                comp.CompiledIn ? new Color("eeeade") : new Color("dfbb77"));
        }

        Button savePresetBtn = MakeButton("Save build preset JSON", () =>
        {
            string outPath = GuoBuildFeatures.SavePreset(GUO.Workspace.Workspace.Root, preset);
            SetStatus($"Saved build preset to {outPath}", true);
        });
        long delta = GuoSettingsStore.PendingBuildByteDelta();
        AddSettingRow(
            page,
            "Build preset export",
            $"Selected optional size: {GuoBuildFeatures.FormatBytes(GuoBuildFeatures.SelectedOptionalBytes(preset))} (delta vs this build: {GuoBuildFeatures.FormatBytes(delta)})",
            "Saves guo/build-preset@1 for source builds and Steam Deck export (--build-preset).",
            "Applies at build time",
            savePresetBtn,
            null);

        AddSectionHeader(page, "Installed Optional Content Packs");
        IReadOnlyList<GuoPackCatalog.Entry> packs = GuoPackCatalog.Scan();
        foreach (GuoPackCatalog.Entry pack in packs)
        {
            string sizeStr = pack.Bytes > 0 ? GuoBuildFeatures.FormatBytes(pack.Bytes) : "0 B";
            string kindStr = pack.Kind switch
            {
                GuoPackCatalog.Kind.ServerModule => "Server Module",
                GuoPackCatalog.Kind.ClientAssetPack => "Optional Client Asset",
                _ => "Build Module",
            };
            AddSettingRow(
                page,
                $"{pack.Name} [{kindStr}]",
                $"{sizeStr} — {pack.Status}",
                pack.Kind == GuoPackCatalog.Kind.ServerModule
                    ? "Server-side pack components are never executed or activated by the client."
                    : "Verified against client consumers before activation.",
                "Applies immediately",
                null,
                string.IsNullOrEmpty(pack.UnavailableReason) ? null : pack.UnavailableReason);
        }
    }

    private void BuildClientTab()
    {
        VBoxContainer page = _pages[1];
        ClearChildren(page);
        GuoSettingsStore.State draft = GuoSettingsStore.Draft;

        AddSectionHeader(page, "Renderer & View Mode (Original & Foo's 3D)");

        // Distinct Graphics Support vs Model Pack status
        string gfxStatus = !WorldView.BuildIncluded
            ? "Excluded in this reduced build (uohd_3d=false)"
            : WorldView.GraphicsSupported
                ? "Supported on this GPU / build"
                : "Unavailable (no 3D rendering device)";
        AddSettingRow(
            page,
            "Graphics support",
            gfxStatus,
            "Reports whether 3D rendering code and GPU support are present, separate from optional model packs.",
            "Status",
            null,
            WorldView.GraphicsSupported ? null : gfxStatus,
            WorldView.GraphicsSupported ? new Color("8fc79a") : new Color("e08a7a"));

        string mpStatus = string.Join(" ", ModelPackFile.Describe());
        AddSettingRow(
            page,
            "3D scenery pack",
            mpStatus,
            "Optional BSD-2 Foo model archive (model_pack.zip). When absent, 3D views fall back to shapes extruded from your UO art.",
            "Status",
            null,
            mpStatus.Contains("No downloaded", StringComparison.OrdinalIgnoreCase) ? "No scenery pack. Buildings use local UO art." : null);

        if (WorldView.AdminOverride != null)
        {
            AddSettingRow(
                page,
                "Environment override active",
                WorldView.AdminOverride,
                "Explicit administrator/test environment override is active and takes precedence.",
                "Override",
                null,
                null,
                new Color("dfbb77"));
        }

        if (!string.IsNullOrWhiteSpace(draft.LastRecoveryReason))
        {
            AddSettingRow(
                page,
                "Last automatic recovery",
                $"Recovered to Original ({draft.LastRecoveryReason})",
                "If 3D initialization fails, GUO automatically recovers to the Classic 2D Original view.",
                "Status",
                null,
                null,
                new Color("dfbb77"));
        }

        bool canOptIn = WorldView.BuildIncluded && WorldView.GraphicsSupported;
        var enable3d = new CheckBox
        {
            Text = draft.EnableUohd3D ? "Enabled (no shell flag needed)" : "Off (Original 2D only)",
            ButtonPressed = draft.EnableUohd3D && canOptIn,
            Disabled = !canOptIn,
            FocusMode = Control.FocusModeEnum.All,
        };
        enable3d.Toggled += on =>
        {
            draft.EnableUohd3D = on;
            if (!on) draft.PreferredView = 0;
            enable3d.Text = on ? "Enabled (no shell flag needed)" : "Off (Original 2D only)";
            RebuildAll();
        };
        AddSettingRow(
            page,
            "Enable Foo's 3D on this device",
            draft.EnableUohd3D && canOptIn ? "Opted in" : "Off (starts on Original)",
            "Exposes Classic, Isometric, and Perspective 3D views on Steam Deck and Linux without setting GUO_UOHD_WORLD=1.",
            "Applies immediately",
            enable3d,
            canOptIn ? null : gfxStatus);

        var viewChoice = new OptionButton { FocusMode = Control.FocusModeEnum.All, Disabled = !canOptIn || !draft.EnableUohd3D };
        foreach (string v in WorldView.Views) viewChoice.AddItem(v);
        viewChoice.Selected = Math.Clamp(draft.PreferredView, 0, WorldView.Views.Length - 1);
        viewChoice.ItemSelected += idx =>
        {
            draft.PreferredView = (int)idx;
            UpdatePendingSummary();
        };
        AddSettingRow(
            page,
            "World view mode",
            WorldView.Views[viewChoice.Selected],
            "Original = Classic 2D renderer. Classic / Isometric / Perspective = Foo's 3D renderer.",
            "Applies immediately",
            viewChoice,
            !canOptIn ? gfxStatus : !draft.EnableUohd3D ? "Enable Foo's 3D above first." : null);

        AddBoolDraftRow(page, WorldView.WorldModelsLabel, "Builds 3D walls and roofs from UO art or installed model pack.", "Applies immediately",
            () => draft.UohdWorldModels, v => draft.UohdWorldModels = v, !canOptIn || !draft.EnableUohd3D, !canOptIn ? gfxStatus : "Enable Foo's 3D first.");
        AddBoolDraftRow(page, WorldView.LightingLabel, "Enables dynamic 3D local lights and shadows.", "Applies immediately",
            () => draft.UohdLighting, v => draft.UohdLighting = v, !canOptIn || !draft.EnableUohd3D, !canOptIn ? gfxStatus : "Enable Foo's 3D first.");
        AddBoolDraftRow(page, WorldView.SmoothLabel, "Off preserves nearest-neighbour pixel art; on smooths 3D textures.", "Applies immediately",
            () => draft.UohdSmoothArt, v => draft.UohdSmoothArt = v, !canOptIn || !draft.EnableUohd3D, !canOptIn ? gfxStatus : "Enable Foo's 3D first.");
        AddBoolDraftRow(page, WorldView.FollowLabel, "Rotates the 3D camera heading with your character.", "Applies immediately",
            () => draft.UohdFollowHeading, v => draft.UohdFollowHeading = v, !canOptIn || !draft.EnableUohd3D, !canOptIn ? gfxStatus : "Enable Foo's 3D first.");
        AddBoolDraftRow(page, ModelPackFile.UseLabel, "Uses installed model_pack.zip shapes when present.", "Applies immediately",
            () => draft.UseDownloadedModels, v => draft.UseDownloadedModels = v, !canOptIn || !draft.EnableUohd3D, !canOptIn ? gfxStatus : "Enable Foo's 3D first.");

        bool urlValid = GuoSettingsStore.IsValidHttpsUrl(draft.ModelPackUrl, out string normalizedUrl);
        bool hasHttpsUrl = urlValid && !string.IsNullOrEmpty(normalizedUrl);
        var urlBox = new HBoxContainer();
        urlBox.AddThemeConstantOverride("separation", 6);
        _modelPackUrlEdit = new LineEdit
        {
            Text = draft.ModelPackUrl ?? "",
            PlaceholderText = "https://.../model_pack.zip",
            CustomMinimumSize = new Vector2(240, 30),
            FocusMode = Control.FocusModeEnum.All,
        };
        Button openPageBtn = MakeButton(ModelPackFile.PageLabel, () =>
        {
            string addr = GuoSettingsStore.IsValidHttpsUrl(_modelPackUrlEdit.Text, out string norm) && !string.IsNullOrEmpty(norm)
                ? norm
                : ModelPackFile.Address;
            if (!string.IsNullOrEmpty(addr)) OS.ShellOpen(addr);
        });
        openPageBtn.Disabled = !hasHttpsUrl && string.IsNullOrEmpty(ModelPackFile.Address);
        Button downloadPackBtn = MakeButton("Download & install", () =>
        {
            if (!GuoSettingsStore.IsValidHttpsUrl(_modelPackUrlEdit.Text, out string target) || string.IsNullOrEmpty(target))
            {
                SetStatus("Model pack URL must start with https://.", false);
                return;
            }
            SetStatus("Downloading and verifying 3D pack...", true);
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                string msg = await ModelPackFile.DownloadAndInstallAsync(target).ConfigureAwait(false);
                Callable.From(() =>
                {
                    if (!IsInstanceValid(this)) return;
                    RebuildAll();
                    SetStatus(msg, msg.StartsWith("Installed", StringComparison.OrdinalIgnoreCase));
                }).CallDeferred();
            });
        });
        downloadPackBtn.Disabled = !canOptIn || !hasHttpsUrl;
        _modelPackUrlEdit.TextChanged += txt =>
        {
            draft.ModelPackUrl = txt.Trim();
            bool validNow = GuoSettingsStore.IsValidHttpsUrl(draft.ModelPackUrl, out string normNow) && !string.IsNullOrEmpty(normNow);
            openPageBtn.Disabled = !validNow && string.IsNullOrEmpty(ModelPackFile.Address);
            downloadPackBtn.Disabled = !canOptIn || !validNow;
            UpdatePendingSummary();
        };
        urlBox.AddChild(_modelPackUrlEdit);
        urlBox.AddChild(openPageBtn);
        urlBox.AddChild(downloadPackBtn);
        AddSettingRow(
            page,
            "3D pack URL (optional HTTPS)",
            string.IsNullOrWhiteSpace(draft.ModelPackUrl) ? "(none configured)" : draft.ModelPackUrl,
            "Direct HTTPS link to a scenery or character ZIP. Downloads only when clicked.",
            "Applies immediately",
            urlBox,
            !urlValid ? "URL must start with https://." : !canOptIn ? gfxStatus : null);

        var packActions = new HBoxContainer();
        packActions.AddThemeConstantOverride("separation", 6);
        Button installPackBtn = MakeButton("Import 3D ZIP...", PickModelPack);
        installPackBtn.Disabled = !canOptIn;
        Button removePackBtn = MakeButton("Remove scenery", () =>
        {
            string msg = ModelPackFile.Remove();
            RebuildAll();
            SetStatus(msg, true);
        });
        removePackBtn.Disabled = !canOptIn || !File.Exists(ModelPackFile.Installed);
        Button recoverBtn = MakeButton("Recover to Original", () =>
        {
            GuoSettingsStore.RecoverToOriginal("Manual recovery from GUO Settings");
            RebuildAll();
            SetStatus("Recovered to Original 2D view and persisted.", true);
        });
        packActions.AddChild(installPackBtn);
        packActions.AddChild(removePackBtn);
        packActions.AddChild(recoverBtn);
        AddSettingRow(
            page,
            "Model pack & recovery",
            File.Exists(ModelPackFile.Installed) ? "model_pack.zip installed" : "No model_pack.zip",
            "Import a scenery or character ZIP. Removing scenery keeps your characters.",
            "Applies immediately",
            packActions,
            canOptIn ? null : gfxStatus);

        var removeCharacters = MakeButton("Remove characters", async () =>
        {
            SetStatus("Checking installed character files...", true);
            string message = await System.Threading.Tasks.Task.Run(CharacterPack.Remove);
            if (!IsInstanceValid(this)) return;
            RebuildAll();
            SetStatus(message, message.StartsWith("Removed", StringComparison.Ordinal));
        });
        removeCharacters.Disabled = !CharacterPack.Installed;
        AddSettingRow(page, "Characters and creatures", CharacterPack.Status,
            "Use Import 3D ZIP above, then enable Foo's 3D and choose Perspective. Loose model files stay untouched.",
            "Applies immediately", removeCharacters, null);

        AddSectionHeader(page, "Water & Surface Tuning");
        bool inWorld = Client.Game?.UO?.World?.InGame == true;
        Button waterBtn = MakeButton("Open Water Tuning (live)...", () =>
        {
            if (Client.Game?.UO?.World is { InGame: true } world)
            {
                Close();
                WaterQuickGump.Open(world);
            }
        });
        waterBtn.Disabled = !inWorld;
        AddSettingRow(
            page,
            "Water & surface presets",
            inWorld ? "Available in world" : "Not in world yet",
            "Opens the live water panel (Calm, Coastal, Rough, Custom or Classic, with preview and undo) while watching the sea.",
            "Applies immediately",
            waterBtn,
            inWorld ? null : "Unavailable before entering a world — open after logging in.");

        AddSectionHeader(page, "Shard-Required 3D Capabilities");
        bool shardUohd = NetClient.Socket?.PacketsTable?.UsesUohdProtocol == true;
        AddSettingRow(
            page,
            "UOHD shard protocol extensions",
            shardUohd ? "Supported by connected shard" : "Unavailable on current shard",
            "Sub-tile movement, world clock sky cycle, and shard-synchronized ship physics require a UOHD-capable shard.",
            "Shard controlled",
            null,
            shardUohd ? null : "Unavailable: not connected to a shard advertising UOHD protocol extensions.");
    }

    private void BuildServerTab()
    {
        VBoxContainer page = _pages[2];
        ClearChildren(page);
        GuoSettingsStore.State draft = GuoSettingsStore.Draft;

        AddSectionHeader(page, "Shard Endpoint Selection");
        _serverEntries.Clear();
        _serverSelect = new OptionButton { FocusMode = Control.FocusModeEnum.All };
        if (ServerBook.DevEntry != null) _serverEntries.Add(ServerBook.DevEntry);
        foreach (ServerEntry e in ServerBook.Favourites.Concat(ServerBook.Own).Concat(ServerBook.Recent))
        {
            if (!_serverEntries.Exists(x => string.Equals(x.Host, e.Host, StringComparison.OrdinalIgnoreCase) && x.Port == e.Port))
                _serverEntries.Add(e);
        }
        foreach (ServerEntry e in _serverEntries)
            _serverSelect.AddItem($"{e.Name} ({e.Host}:{e.Port})");
        _serverSelect.AddItem("Custom endpoint");

        int selectedIdx = _serverEntries.FindIndex(e => string.Equals(e.Host, draft.ServerHost, StringComparison.OrdinalIgnoreCase) && e.Port == draft.ServerPort);
        _serverSelect.Selected = selectedIdx >= 0 ? selectedIdx : _serverEntries.Count;
        _serverSelect.ItemSelected += idx =>
        {
            if (idx >= 0 && idx < _serverEntries.Count)
            {
                ServerEntry chosen = _serverEntries[(int)idx];
                draft.ServerHost = chosen.Host;
                draft.ServerPort = chosen.Port;
                if (_hostEdit != null) _hostEdit.Text = chosen.Host;
                if (_portEdit != null) _portEdit.Text = chosen.Port.ToString();
                UpdatePendingSummary();
            }
        };
        AddSettingRow(
            page,
            "Saved shards",
            _serverSelect.GetItemText(_serverSelect.Selected),
            "Choose a configured shard from ServerBook or type a custom host and port below.",
            "Applies before login",
            _serverSelect,
            null);

        var endpointBox = new HBoxContainer();
        endpointBox.AddThemeConstantOverride("separation", 6);
        _hostEdit = new LineEdit { Text = draft.ServerHost ?? "", PlaceholderText = "127.0.0.1", CustomMinimumSize = new Vector2(210, 30), FocusMode = Control.FocusModeEnum.All };
        _hostEdit.TextChanged += txt => { draft.ServerHost = txt.Trim(); UpdatePendingSummary(); };
        _portEdit = new LineEdit { Text = (draft.ServerPort > 0 ? draft.ServerPort : 2593).ToString(), PlaceholderText = "2593", CustomMinimumSize = new Vector2(80, 30), FocusMode = Control.FocusModeEnum.All };
        _portEdit.TextChanged += txt =>
        {
            if (int.TryParse(txt.Trim(), out int p) && p is >= 1 and <= 65535) draft.ServerPort = p;
            UpdatePendingSummary();
        };
        endpointBox.AddChild(_hostEdit);
        endpointBox.AddChild(_portEdit);
        AddSettingRow(
            page,
            "Host & port",
            $"{(string.IsNullOrWhiteSpace(draft.ServerHost) ? "127.0.0.1" : draft.ServerHost)}:{draft.ServerPort}",
            "Sets the shard address and TCP port used when logging in.",
            "Applies before login",
            endpointBox,
            null);

        AddSectionHeader(page, "Features Offered by Shard (Read-Only)");
        bool connected = NetClient.Socket?.IsConnected == true;
        bool uohdShard = NetClient.Socket?.PacketsTable?.UsesUohdProtocol == true;
        AddSettingRow(
            page,
            "Connection & protocol",
            connected ? (uohdShard ? "Connected (UOHD extensions)" : "Connected (Classic UO protocol)") : "Not connected",
            "Shows capabilities advertised by the shard. Downloaded store content never executes code automatically.",
            "Read-only",
            null,
            null);

        AddSectionHeader(page, "Server Authority (Host-Controlled — Read-Only)");
        string[] rules =
        {
            "Connection rate limit & auto-denylist (shard host only)",
            "Movement, combat & anti-cheat validation (shard host only)",
            "Account privilege, GM commands & world saves (shard host only)",
        };
        foreach (string rule in rules)
        {
            AddSettingRow(
                page,
                rule,
                "Controlled by shard operator",
                "A client cannot enable, bypass, or modify server-authoritative rules.",
                "Server authority",
                null,
                "Locked to shard host configuration.");
        }
    }

    private void AddBoolDraftRow(VBoxContainer page, string title, string desc, string timing, Func<bool> get, Action<bool> set, bool disabled, string unavail)
    {
        var cb = new CheckBox
        {
            Text = get() ? "On" : "Off",
            ButtonPressed = get(),
            Disabled = disabled,
            FocusMode = Control.FocusModeEnum.All,
        };
        cb.Toggled += on =>
        {
            set(on);
            cb.Text = on ? "On" : "Off";
            UpdatePendingSummary();
        };
        AddSettingRow(page, title, get() ? "On" : "Off", desc, timing, cb, disabled ? unavail : null);
    }

    private void AddSectionHeader(VBoxContainer page, string text)
    {
        var lbl = MakeLabel(text, new Color("dfbb77"), 16);
        page.AddChild(lbl);
    }

    private void AddSettingRow(VBoxContainer page, string title, string valueText, string desc, string timing, Control actionControl, string unavailableReason, Color? valueColor = null)
    {
        var rowPanel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        rowPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("1c2227"),
            BorderColor = new Color("353f48"),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 7,
            ContentMarginBottom = 7,
        });
        page.AddChild(rowPanel);

        var hbox = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        hbox.AddThemeConstantOverride("separation", 10);
        rowPanel.AddChild(hbox);

        var left = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 2);
        hbox.AddChild(left);

        var topLine = new HBoxContainer();
        topLine.AddThemeConstantOverride("separation", 8);
        left.AddChild(topLine);
        topLine.AddChild(MakeLabel(title, new Color("eeeade"), 14));
        topLine.AddChild(MakeLabel($"[{timing}]", new Color("8ea2b3"), 12));

        var valLbl = MakeLabel(valueText, valueColor ?? new Color("cfd6d0"), 13);
        valLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        left.AddChild(valLbl);

        var descLbl = MakeLabel(desc, new Color("9aa5ad"), 12);
        descLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        left.AddChild(descLbl);

        if (!string.IsNullOrWhiteSpace(unavailableReason))
        {
            var unavailLbl = MakeLabel("Unavailable: " + unavailableReason, new Color("e0a96d"), 12);
            unavailLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            left.AddChild(unavailLbl);
        }

        if (actionControl != null)
        {
            actionControl.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
            hbox.AddChild(actionControl);
        }
    }

    private void UpdatePendingSummary()
    {
        bool dirty = GuoSettingsStore.HasPendingChanges;
        long delta = GuoSettingsStore.PendingBuildByteDelta();
        string deltaText = delta == 0 ? "0 B build delta" : $"{GuoBuildFeatures.FormatBytes(delta)} build delta";
        _pendingLabel.Text = dirty ? $"Unsaved changes ({deltaText})" : $"Saved ({deltaText})";
        _pendingLabel.AddThemeColorOverride("font_color", dirty ? new Color("dfbb77") : new Color("8fc79a"));
        _applyBtn.Disabled = !dirty;
        _revertBtn.Disabled = !dirty;
    }

    private void DoApply()
    {
        GuoSettingsStore.Apply();
        RebuildAll();
        SetStatus("Settings applied and saved.", true);
    }

    private void DoRevert()
    {
        GuoSettingsStore.Revert();
        RebuildAll();
        SetStatus("Reverted unsaved changes.", false);
    }

    private void DoRestoreDefaults()
    {
        GuoSettingsStore.RestoreDefaultsInDraft();
        RebuildAll();
        SetStatus("Staged safe defaults (Original 2D). Player data and packs were not deleted. Click Apply to save.", false);
    }

    private void SetStatus(string text, bool good)
    {
        _statusBanner.Text = text;
        _statusBanner.AddThemeColorOverride("font_color", good ? new Color("8fc79a") : new Color("dfbb77"));
        _statusBanner.Visible = !string.IsNullOrWhiteSpace(text);
    }

    private void PickUoFolder()
    {
        if (_folderDialog == null)
        {
            _folderDialog = new FileDialog
            {
                FileMode = FileDialog.FileModeEnum.OpenDir,
                Access = FileDialog.AccessEnum.Filesystem,
                Title = "Choose Ultima Online folder",
                UseNativeDialog = true,
            };
            _folderDialog.DirSelected += dir =>
            {
                GuoSettingsStore.Draft.UoDataDirectory = dir;
                RebuildAll();
                SetStatus($"Staged UO folder: {dir}. Click Apply to save.", true);
            };
            AddChild(_folderDialog);
        }
        _folderDialog.PopupCenteredRatio(0.65f);
    }

    private void PickModelPack()
    {
        if (_packDialog == null)
        {
            _packDialog = new FileDialog
            {
                FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem,
                Title = "Import scenery or character models",
                Filters = new[] { "*.zip ; Model Pack Archives" },
                UseNativeDialog = true,
            };
            _packDialog.FileSelected += async path =>
            {
                SetStatus("Verifying 3D pack...", true);
                string msg = await ModelPackFile.InstallAsync(path);
                if (!IsInstanceValid(this)) return;
                RebuildAll();
                SetStatus(msg, msg.StartsWith("Installed", StringComparison.OrdinalIgnoreCase));
            };
            AddChild(_packDialog);
        }
        _packDialog.PopupCenteredRatio(0.65f);
    }

    private List<Control> FocusableInCurrentTab()
    {
        var list = new List<Control>();
        CollectFocusable(_pages[(int)_tab], list);
        list.Add(_restoreBtn);
        list.Add(_revertBtn);
        list.Add(_applyBtn);
        list.Add(_backBtn);
        return list;
    }

    private static void CollectFocusable(Node node, List<Control> outList)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is Control c && c.Visible && c.FocusMode == Control.FocusModeEnum.All)
            {
                bool disabled = (c is BaseButton b && b.Disabled) || (c is OptionButton ob && ob.Disabled);
                if (!disabled) outList.Add(c);
            }
            CollectFocusable(child, outList);
        }
    }

    private void FocusFirstInTab()
    {
        List<Control> items = FocusableInCurrentTab();
        if (items.Count > 0) items[0].GrabFocus();
    }

    private void MoveFocus(int delta)
    {
        List<Control> items = FocusableInCurrentTab();
        if (items.Count == 0) return;
        Control current = GetViewport().GuiGetFocusOwner();
        int idx = items.IndexOf(current);
        int next = idx < 0 ? 0 : (idx + delta + items.Count) % items.Count;
        items[next].GrabFocus();
        _scrolls[(int)_tab].EnsureControlVisible(items[next]);
    }

    private void StepFocused(int delta)
    {
        Control current = GetViewport().GuiGetFocusOwner();
        if (current is OptionButton ob && ob.ItemCount > 0)
        {
            int next = Math.Clamp(ob.Selected + delta, 0, ob.ItemCount - 1);
            ob.Select(next);
            ob.EmitSignal(OptionButton.SignalName.ItemSelected, next);
        }
    }

    private void ActivateFocused()
    {
        Control current = GetViewport().GuiGetFocusOwner();
        if (current is BaseButton b && !b.Disabled)
        {
            if (b is CheckBox cb) cb.ButtonPressed = !cb.ButtonPressed;
            else b.EmitSignal(BaseButton.SignalName.Pressed);
        }
    }

    private static Label MakeLabel(string text, Color color, int size)
    {
        var l = new Label { Text = text };
        l.AddThemeColorOverride("font_color", color);
        l.AddThemeFontSizeOverride("font_size", size);
        return l;
    }

    private static Button MakeButton(string text, Action onPressed)
    {
        var b = new Button { Text = text, FocusMode = Control.FocusModeEnum.All };
        b.Pressed += onPressed;
        ApplyButtonStyle(b, false);
        return b;
    }

    private static void ApplyButtonStyle(Button b, bool selected)
    {
        b.AddThemeStyleboxOverride("normal", new StyleBoxFlat
        {
            BgColor = selected ? new Color("3b311e") : new Color("242b31"),
            BorderColor = selected ? new Color("dfbb77") : new Color("4d5963"),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 5,
            ContentMarginBottom = 5,
        });
        b.AddThemeStyleboxOverride("focus", new StyleBoxFlat
        {
            BgColor = new Color("363022"),
            BorderColor = new Color("f7d486"),
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 5,
            ContentMarginBottom = 5,
        });
    }

    private static void ClearChildren(Node parent)
    {
        foreach (Node c in parent.GetChildren())
        {
            parent.RemoveChild(c);
            c.QueueFree();
        }
    }
}
