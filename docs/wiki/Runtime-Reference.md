# Runtime switches and environment reference

Source-literal inventory at `6e58e2d1` (2026-12-03), covering C# under
`godot/GUO`. This is a developer index, **not a recommended launch profile**.
It includes test/probe switches, fixtures, internal experiments and editor-only
arguments. A literal's presence is not proof that its code is compiled,
accepted in every mode, safe on a live shard, or enabled by default.

The source links and adjacent guards determine the contract. A file outside
`Labs/` can still have a `GUO_LABS`, `TOOLS` or target-platform guard. The category describes where the references occur. Read conditional branches and indirect registrations in source to confirm availability. Repeated
references are limited to the first three links for readability.

For normal use choose [Renderer and Performance](Renderer-and-Performance.md),
[Gameplay and Settings](Gameplay-and-Settings.md), [Configuration](Configuration.md)
or the target guide. Do not use fault injection, staff commands or synthetic
probe accounts in a real play session. Secrets remain environment-only; this
reference lists names and never resolved values.

## User-argument literals

Put Godot engine flags before `--` and client user flags after it when invoking
the engine/export directly. The play launcher routes its own supported flags;
read [the play tool](../../tools/play/README.md) before composing commands.
Some options take the next value, some take `=value`, and a listed prefix may
not be a complete option by itself. Read the parser instead of guessing.

| Literal | Source category | First references |
|---|---|---|
| `--account` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/LoginPreflightProbe.cs#L95) / [source](../../godot/GUO/src/Bootstrap/LoginPreflightProbe.cs#L96) / [source](../../godot/GUO/src/Bootstrap/LoginPreflightProbe.cs#L107) |
| `--accounts-restart` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2539) |
| `--adapter-slots` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L403) |
| `--adaptive-layout` | Runtime or diagnostic source | [source](../../godot/GUO/src/Platform/Android/AdaptiveLayout.cs#L38) |
| `--all` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/SplashProof.cs#L58) |
| `--ambient-particles-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L115) |
| `--art-sample` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2207) |
| `--art-set` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ArtSetParityProbe.cs#L272) / [source](../../godot/GUO/src/Assets/Extracted/ExtractedArtSource.cs#L77) |
| `--art-shard` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ArtSetParityProbe.cs#L360) / [source](../../godot/GUO/src/Assets/Extracted/ExtractedArtSource.cs#L105) |
| `--as` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L428) |
| `--asset-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2444) |
| `--asset-probe-ids` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2447) |
| `--attach` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/QueueClient.cs#L130) |
| `--audio-content-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L130) |
| `--auth` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Tests/AiSetupAuthProbe.cs#L27) |
| `--auto-login` | Runtime or diagnostic source | [source](../../godot/GUO/src/Labs/CompetitionBench/CompetitionBenchProbe.cs#L172) / [source](../../godot/GUO/src/Labs/LightingClock/GlowLightInputProbe.cs#L153) / [source](../../godot/GUO/src/Labs/LightingClock/GlowResizeFlashProbe.cs#L148) |
| `--autologin` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/LoginPreflightProbe.cs#L107) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2580) / [source](../../godot/GUO/src/Labs/CompetitionBench/CompetitionBenchProbe.cs#L172) |
| `--backend` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L389) |
| `--background` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2736) |
| `--banner` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L162) |
| `--batched-world` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2368) |
| `--batcher-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2197) / [source](../../godot/GUO/src/Render/DepthWorldProbe.cs#L24) |
| `--bind` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L398) |
| `--boat-demo` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2674) |
| `--brushes` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L68) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L73) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L151) |
| `--cache-dir` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/RunBar.cs#L392) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2643) / [source](../../godot/GUO/src/Labs/CompetitionBench/CompetitionBenchProbe.cs#L174) |
| `--canvas-world` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L506) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2201) / [source](../../godot/GUO/src/Render/DepthWorldProbe.cs#L21) |
| `--catalogue` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L390) |
| `--character` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2583) |
| `--chunk-skip` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2284) |
| `--click-splat` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2766) |
| `--client` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/ParityPanel.cs#L169) |
| `--client-data` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L1549) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2630) |
| `--client-version` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/Panels/BatchStaticDialog.cs#L158) / [source](../../godot/GUO/addons/guo_editor/Panels/ClilocStageDialog.cs#L125) / [source](../../godot/GUO/addons/guo_editor/Panels/HueStageDialog.cs#L107) |
| `--companion-tabs` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2494) |
| `--confirm` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/BatchStaticDialog.cs#L151) / [source](../../godot/GUO/addons/guo_editor/Panels/BatchStaticDialog.cs#L180) / [source](../../godot/GUO/addons/guo_editor/Panels/ClilocStageDialog.cs#L140) |
| `--cover-cull` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2295) |
| `--custom-data` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2634) |
| `--db` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/QueueClient.cs#L77) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L438) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L501) |
| `--depth-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2204) |
| `--depth-world` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2200) / [source](../../godot/GUO/src/Render/DepthWorldProbe.cs#L23) |
| `--design-nearby` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2785) |
| `--disable` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L68) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L142) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L1000) |
| `--door-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2435) |
| `--dry-run` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L416) |
| `--dual-off` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2550) |
| `--dual-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2533) |
| `--dual-probe-held` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2543) |
| `--dual-screen` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2547) |
| `--editor` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/ServerManagerWindow.cs#L129) |
| `--edits` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/ClilocStageDialog.cs#L125) / [source](../../godot/GUO/addons/guo_editor/Panels/HueStageDialog.cs#L107) / [source](../../godot/GUO/addons/guo_editor/Panels/MetadataStageDialog.cs#L100) |
| `--effects-plain` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2450) |
| `--effects-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2564) |
| `--enable` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L1000) |
| `--endure` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2610) |
| `--experimental-acp` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/AgentCatalog.cs#L44) |
| `--extract-dest` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2708) |
| `--extract-feather` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2719) |
| `--extract-in` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2702) |
| `--extract-out` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2705) |
| `--extract-test` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2699) |
| `--extract-tol` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2711) |
| `--fast` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L988) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L1053) |
| `--filename` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/ClilocStageDialog.cs#L125) |
| `--files-override` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2733) |
| `--first-run-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2637) |
| `--focus` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2512) |
| `--folder` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/BatchStaticDialog.cs#L90) |
| `--frame-abort` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/BatcherProbe.cs#L84) |
| `--from` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/QueueClient.cs#L125) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L438) |
| `--from-world` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokePaintedDraft.cs#L221) / [source](../../godot/GUO/addons/guo_editor/EditorSmokePaintedDraft.cs#L239) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L973) |
| `--gamepad-clip` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2336) |
| `--gamepad-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2301) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2339) |
| `--gamepad-trace` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2497) |
| `--glyph-shots` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2333) |
| `--gpu` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Shadows/LampShadowProbe.cs#L14) / [source](../../godot/GUO/src/Render/SpeedMode/Shadows/SunShadowProbe.cs#L18) / [source](../../godot/GUO/src/Render/SpeedMode/WindowLight/WindowLightPassProbe.cs#L19) |
| `--gpu-world` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2250) |
| `--gpu-world-raw` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2262) |
| `--guo-ai-setup` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/AiDock.cs#L96) |
| `--guo-assets-workbench` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L203) |
| `--guo-editor-admin` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAdmin.cs#L33) |
| `--guo-editor-data-stage` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorData.cs#L134) / [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L662) / [source](../../godot/GUO/addons/guo_editor/EditorTourWater.cs#L72) |
| `--guo-editor-header-only` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L206) |
| `--guo-editor-lights-demo` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeLightsDemo.cs#L28) |
| `--guo-editor-live` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L62) |
| `--guo-editor-live-as` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L1068) |
| `--guo-editor-live-facet` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L976) |
| `--guo-editor-live-port` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L986) |
| `--guo-editor-live-traffic` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeLive.cs#L39) |
| `--guo-editor-live-traffic-spawn` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeLive.cs#L55) |
| `--guo-editor-manual-two-block` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L197) |
| `--guo-editor-multi-dump` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L794) |
| `--guo-editor-multi-inspect` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L279) |
| `--guo-editor-multi-max-z` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L659) |
| `--guo-editor-multi-shot` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L52) |
| `--guo-editor-overlay-only` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L517) |
| `--guo-editor-painted-draft` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L180) |
| `--guo-editor-smoke` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L33) |
| `--guo-editor-smoke-art` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L34) |
| `--guo-editor-smoke-reload` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L35) |
| `--guo-editor-tour` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorTour.cs#L38) |
| `--guo-editor-tour-live-port` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorTour.cs#L39) |
| `--guo-editor-tour-segments` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorTour.cs#L41) |
| `--guo-editor-tour-size` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorTour.cs#L40) |
| `--guo-editor-tour-water-facet` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorTourWater.cs#L77) |
| `--guo-editor-view-depth` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeViewDepth.cs#L18) |
| `--guo-editor-view-overlay` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeViewOverlay.cs#L22) |
| `--guo-editor-world-pan` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L49) |
| `--guo-editor-world-shot` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L42) |
| `--guo-gump-studio-only` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L293) |
| `--guo-gump-studio-visual` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L295) |
| `--guo-multi-text-proof` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L200) |
| `--guo-pixelorama-probe` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor_pixelorama/GuoPixeloramaPlugin.cs#L19) |
| `--hd-content-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L112) |
| `--hear-secs` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2775) |
| `--height` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L978) |
| `--hide-gumps` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2620) |
| `--highlight-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2222) |
| `--holder` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L429) |
| `--host` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeClients.cs#L70) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeClients.cs#L74) / [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L392) |
| `--id` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/StaticStageDialog.cs#L145) |
| `--ids` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/BulkPanel.cs#L118) |
| `--image` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/StaticStageDialog.cs#L145) |
| `--input-file` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/ClilocStageDialog.cs#L124) |
| `--input-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2213) |
| `--install` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor_pixelorama/PixeloramaView.cs#L72) |
| `--inventory-touch-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2456) |
| `--json` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/QueueClient.cs#L143) / [source](../../godot/GUO/addons/guo_editor/Store/StoreBench.cs#L211) / [source](../../godot/GUO/addons/guo_editor/Store/StorePublishTab.cs#L159) |
| `--keyboard-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2317) |
| `--kind` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/ParityPanel.cs#L180) |
| `--language` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2650) |
| `--layer-at` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2662) |
| `--layer-capture` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2685) |
| `--layer-light` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2668) |
| `--layer-openings` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2671) |
| `--layer-shot` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2659) |
| `--layer-swap` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2665) |
| `--layer-water` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2688) |
| `--layer-zoom` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2691) |
| `--lighting-speed-out=` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/LightingSpeedProbe.cs#L25) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2801) |
| `--lighting-speed-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L179) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2194) |
| `--limit` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/QueueClient.cs#L143) |
| `--load-mods` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2429) |
| `--login-preflight-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2405) |
| `--login-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2519) |
| `--login-probe-stay` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2529) |
| `--macro-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2480) |
| `--manage-servers` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2182) |
| `--merged-cover` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2340) |
| `--merged-land` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2237) |
| `--minutes` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L429) |
| `--mods-dir` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2432) |
| `--mods-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L124) |
| `--multi` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/ParityPanel.cs#L173) |
| `--multimesh-sprites` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2358) |
| `--music-expect` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2763) |
| `--name` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L389) |
| `--native-window-placement-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Platform/WindowPlacementProbe.cs#L36) |
| `--no-art-set` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ArtSetParityProbe.cs#L272) / [source](../../godot/GUO/src/Assets/Extracted/ExtractedArtSource.cs#L78) |
| `--no-focus` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2509) |
| `--no-install-defaults` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2640) |
| `--no-splash` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2506) |
| `--nologo` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/ServerManagerWindow.cs#L143) |
| `--objects-dump` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2441) |
| `--objects-watch` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2438) |
| `--offline` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2185) |
| `--one-screen` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2553) |
| `--one-screen-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2330) |
| `--options-touch-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2459) |
| `--origin-x` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L155) |
| `--out` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L150) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L181) / [source](../../godot/GUO/addons/guo_editor/EditorTour.cs#L1477) |
| `--own-profile` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2470) |
| `--pack` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L390) |
| `--pad-regression-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2304) |
| `--pad-wheels-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2321) |
| `--painted-draft` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokePaintedDraft.cs#L62) / [source](../../godot/GUO/addons/guo_editor/EditorSmokePaintedDraft.cs#L221) / [source](../../godot/GUO/addons/guo_editor/EditorSmokePaintedDraft.cs#L240) |
| `--password` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2577) / [source](../../godot/GUO/src/Labs/CompetitionBench/CompetitionBenchProbe.cs#L172) / [source](../../godot/GUO/src/Labs/LightingClock/GlowLightInputProbe.cs#L153) |
| `--path` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/RunBar.cs#L392) / [source](../../godot/GUO/addons/guo_editor/ServerManagerWindow.cs#L129) / [source](../../godot/GUO/src/Bootstrap/InputProbe.cs#L2058) |
| `--perf-expect-account` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/LoginPreflightProbe.cs#L95) / [source](../../godot/GUO/src/Bootstrap/LoginPreflightProbe.cs#L96) / [source](../../godot/GUO/src/Bootstrap/LoginPreflightProbe.cs#L107) |
| `--perf-expect-character` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2386) |
| `--perf-expect-map` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2393) |
| `--perf-label` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2377) |
| `--perf-out` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2374) |
| `--perf-parity` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2380) |
| `--perf-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2371) |
| `--perf-profile` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2417) |
| `--perf-quiet` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2411) |
| `--perf-scene` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2383) |
| `--perf-static-world` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2408) |
| `--perf-zoom` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2414) |
| `--plain` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/SplashProof.cs#L61) |
| `--plan` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/BatchStaticDialog.cs#L151) / [source](../../godot/GUO/addons/guo_editor/Panels/BatchStaticDialog.cs#L158) / [source](../../godot/GUO/addons/guo_editor/Panels/ClilocStageDialog.cs#L125) |
| `--play` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/InputProbe.cs#L2055) / [source](../../godot/GUO/src/Bootstrap/InputProbe.cs#L2061) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2210) |
| `--play-music` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2756) |
| `--play-sound` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2749) |
| `--port` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L392) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2739) |
| `--portrait-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2228) |
| `--postfx` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2426) |
| `--postfx-sheet` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2420) |
| `--postfx-tour` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2423) |
| `--pregame-3d` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2325) / [source](../../godot/GUO/src/Pregame3D/Pregame3DSettings.cs#L53) |
| `--pregame-classic` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2326) / [source](../../godot/GUO/src/Pregame3D/Pregame3DSettings.cs#L59) |
| `--pregame-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2536) |
| `--pregame3d-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2327) / [source](../../godot/GUO/src/Pregame3D/Pregame3DSettings.cs#L33) / [source](../../godot/GUO/src/Pregame3D/Pregame3DSettings.cs#L53) |
| `--presentation-parity` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2473) |
| `--preset` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L442) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L970) |
| `--project` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L426) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L427) / [source](../../godot/GUO/addons/guo_editor/EditorTour.cs#L1477) |
| `--provenance` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StorePublishTab.cs#L280) |
| `--purpose` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L429) |
| `--rd-content-cache` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/DepthWorld/OrderedWorldRecords.cs#L14) |
| `--rd-world` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2244) / [source](../../godot/GUO/src/Render/DepthWorld/OrderedWorldCapture.cs#L16) |
| `--realtime-lights-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L113) |
| `--reduced` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/SplashProof.cs#L55) |
| `--render-particles` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Particles/AmbientParticlesProbe.cs#L14) |
| `--resolution` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor_pixelorama/PixeloramaView.cs#L98) |
| `--run` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L155) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L160) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L1199) |
| `--saf-forget` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2515) |
| `--say` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2772) |
| `--scan` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/BatchStaticDialog.cs#L158) |
| `--scratch-profile` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2467) |
| `--screen-scale` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2557) |
| `--screenshot` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2191) |
| `--screenshot-dir` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2653) / [source](../../godot/GUO/src/Pregame3D/Pregame3DProbe.cs#L163) |
| `--screenshot-name` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2656) |
| `--scripts` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L391) |
| `--scripts-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2476) |
| `--seed` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L138) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L970) |
| `--seeded-world` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokePaintedDraft.cs#L220) / [source](../../godot/GUO/addons/guo_editor/EditorSmokePaintedDraft.cs#L239) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L979) |
| `--selection-seam-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L118) |
| `--set` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L68) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L95) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L1014) |
| `--shard-command` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2617) |
| `--shard-dir` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L391) / [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L501) / [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L559) |
| `--shard-session` | Runtime or diagnostic source | [source](../../godot/GUO/src/Labs/CompetitionBench/CompetitionBenchProbe.cs#L172) / [source](../../godot/GUO/src/Labs/LightingClock/GlowLightInputProbe.cs#L153) / [source](../../godot/GUO/src/Labs/LightingClock/GlowResizeFlashProbe.cs#L148) |
| `--shared-cover` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2266) |
| `--shared-cover-shader-parity` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2267) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2275) |
| `--shot-after` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2623) |
| `--show-touches` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2491) |
| `--sidecar` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Art/ExternalTools.cs#L140) |
| `--silent` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L206) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2500) |
| `--single-window` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor_pixelorama/PixeloramaView.cs#L98) |
| `--size` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L138) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L151) / [source](../../godot/GUO/src/Bootstrap/SplashProof.cs#L64) |
| `--skip-at` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/SplashProof.cs#L68) |
| `--sound` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2571) |
| `--source` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/BatchStaticDialog.cs#L90) / [source](../../godot/GUO/addons/guo_editor/Panels/ClilocStageDialog.cs#L124) / [source](../../godot/GUO/addons/guo_editor/Panels/HueStageDialog.cs#L106) |
| `--spell-lighting-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L114) |
| `--sphere-existing-graphic` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L410) |
| `--splash` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2503) |
| `--spritemotion-smoke` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Docks/SpriteMotionDock.cs#L49) / [source](../../godot/GUO/addons/guo_editor/Docks/SpriteMotionDock.cs#L127) |
| `--stage` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/MultiEdit/MultiEditView.Deploy.cs#L209) / [source](../../godot/GUO/addons/guo_editor/MultiEdit/MultiStore.cs#L265) / [source](../../godot/GUO/addons/guo_editor/Panels/BatchStaticDialog.cs#L90) |
| `--stay` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2219) |
| `--step-previews` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L181) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L993) |
| `--store-catalogue-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreCatalogueProbe.cs#L15) |
| `--store-dir` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StorePublishTab.cs#L156) / [source](../../godot/GUO/addons/guo_editor/Store/StorePublishTab.cs#L240) |
| `--store-install` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2730) |
| `--styles` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/MultiEdit/Generate/MultiGenerateClient.cs#L82) |
| `--theme` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2791) |
| `--theme-dir` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2788) |
| `--theme-zone` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2794) |
| `--tile` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/ParityPanel.cs#L178) |
| `--to` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/QueueClient.cs#L125) |
| `--tool` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L426) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L427) |
| `--touch` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2453) |
| `--touch-gesture-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2308) |
| `--touch-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2458) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2461) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2462) |
| `--touch-trace` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2488) |
| `--trade-partner` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/InputProbe.cs#L2055) / [source](../../godot/GUO/src/Bootstrap/InputProbe.cs#L2062) / [source](../../godot/GUO/src/Bootstrap/Main.cs#L2216) |
| `--translation-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2525) |
| `--ui-gallery` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2484) |
| `--ui-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2522) |
| `--uncapped` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/DepthWorldProbe.cs#L38) |
| `--uoplus-ui-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2313) |
| `--url` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StorePublishTab.cs#L283) |
| `--version` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L390) |
| `--voice` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2769) |
| `--voice-fake` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2782) |
| `--walk-to` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2746) |
| `--warm-cache` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2188) |
| `--water-look-only` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2682) |
| `--water-look-shot` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2678) |
| `--water-shallow` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2351) |
| `--water-style` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2347) |
| `--what` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Panels/ArtSetPanel.cs#L172) / [source](../../godot/GUO/addons/guo_editor/Panels/ArtSetPanel.cs#L179) / [source](../../godot/GUO/addons/guo_editor/Panels/BulkPanel.cs#L118) |
| `--wid` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor_pixelorama/PixeloramaView.cs#L98) |
| `--width` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokePaintedDraft.cs#L220) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L978) |
| `--window-position` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2586) |
| `--window-size` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2597) / [source](../../godot/GUO/src/Labs/CompetitionBench/CompetitionBenchProbe.cs#L172) / [source](../../godot/GUO/src/Labs/LightingClock/GlowLightInputProbe.cs#L153) |
| `--work` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Store/StoreServerTab.cs#L392) |
| `--world-project` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L155) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L160) / [source](../../godot/GUO/addons/guo_editor/MapGen/MapGenView.cs#L1199) |
| `--zoom-max=` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/DepthWorldProbe.cs#L54) |
| `--zoom-probe` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L2225) |

## Environment-variable literals

No effective default is inferred from the variable name. Some reads test
presence, some compare against `1`, and some parse a bounded number or path.
Only the linked implementation establishes that meaning. Launchers/Python
can consume additional settings: see [Configuration Reference](Configuration-Reference.md)
and the [Tool Reference](Tool-Reference.md).

| Name | Source category | First references |
|---|---|---|
| `FNA3D_FORCE_DRIVER` | Runtime or diagnostic source | [source](../../godot/GUO/src/Client/Main.cs#L223) / [source](../../godot/GUO/src/Client/Main.cs#L228) |
| `FNA_GRAPHICS_ENABLE_HIGHDPI` | Runtime or diagnostic source | [source](../../godot/GUO/src/Client/Main.cs#L101) |
| `GUO_AI_HOME` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/SessionScanner.cs#L52) |
| `GUO_AI_REAL_OLLAMA` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L395) |
| `GUO_AI_SKIP` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L54) |
| `GUO_ART_OVERRIDE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/ArtLoader.cs#L84) |
| `GUO_ATLAS_PAGE_1024` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/TextureAtlas.cs#L70) |
| `GUO_BLOOM_OUT` | Labs source | [source](../../godot/GUO/src/Labs/LightingClock/GlowLightInputProbe.cs#L60) |
| `GUO_BLOOM_PERF` | Labs source | [source](../../godot/GUO/src/Labs/LightingClock/GlowLightInputProbe.cs#L396) |
| `GUO_BOAT_CAPTURE_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/BoatDemo.cs#L21) |
| `GUO_CANVAS_CLEAR_USED` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/UltimaBatcher2D.cs#L272) |
| `GUO_CLOCK_OUT` | Labs source | [source](../../godot/GUO/src/Labs/LightingClock/NativeLightingClockProbe.cs#L45) |
| `GUO_CLOUD_COMPOSITE_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Weather/CloudCompositeContractProbe.cs#L161) / [source](../../godot/GUO/src/Render/SpeedMode/Weather/NativeCloudCompositeProbe.cs#L156) |
| `GUO_CLOUD_NATIVE_LIFETIME` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Weather/NativeCloudCompositeProbe.cs#L235) |
| `GUO_CLOUD_PROBE_PRESET` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Weather/NativeCloudSceneProbe.cs#L144) |
| `GUO_CLOUD_SCENE_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Weather/NativeCloudSceneProbe.cs#L32) |
| `GUO_DEFAULT_VOICE` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeArt.cs#L684) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeArt.cs#L690) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeArt.cs#L709) |
| `GUO_DEPTH_PROBE_DUMP` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/DepthKeyProbe.cs#L106) / [source](../../godot/GUO/src/Bootstrap/DepthKeyProbe.cs#L122) / [source](../../godot/GUO/src/Bootstrap/DepthProbe.cs#L251) |
| `GUO_DW_REUSE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Game/Scenes/GameScene.ChunkReuse.cs#L22) |
| `GUO_DW_REUSE_VERIFY` | Runtime or diagnostic source | [source](../../godot/GUO/src/Game/Scenes/GameScene.ChunkReuse.cs#L23) |
| `GUO_DW_WATER_DIAG` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/DepthWorld/OrderedWorldCapture.cs#L581) |
| `GUO_EDITOR_MCP_PORT` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpConnection.cs#L21) / [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpConnection.cs#L32) / [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpServer.cs#L46) |
| `GUO_EDITOR_MCP_PREAPPROVED` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpAccess.cs#L93) / [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpServer.cs#L172) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMcp.cs#L111) |
| `GUO_EDITOR_MCP_TOKEN` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpConnection.cs#L22) / [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpConnection.cs#L33) / [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpServer.cs#L52) |
| `GUO_EDITOR_SCRIPTED` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpAccess.cs#L92) / [source](../../godot/GUO/addons/guo_editor/Automation/EditorMcpServer.cs#L171) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMcp.cs#L110) |
| `GUO_EDITOR_WINDOW_SIZE` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorTour.cs#L1818) |
| `GUO_FLASH_OUT` | Labs source | [source](../../godot/GUO/src/Labs/LightingClock/GlowResizeFlashProbe.cs#L57) |
| `GUO_HARBOR_POSE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/BoatDemo.cs#L101) / [source](../../godot/GUO/src/Labs/HarborWater/HullPose.cs#L12) |
| `GUO_LABS_WATCH_SECONDS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L835) |
| `GUO_LAMP_SCENE_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Shadows/NativeLampSceneProbe.cs#L39) |
| `GUO_LAYERED_MULTI_FIXTURE` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMultiLayers.cs#L15) |
| `GUO_LAYERED_MULTI_ONLY` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmoke.cs#L272) |
| `GUO_LAYER_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeTerrainLayers.cs#L26) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeTerrainLayers.cs#L39) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeTerrainLayers.cs#L68) |
| `GUO_LIGHTING_STUDY` | Labs source | [source](../../godot/GUO/src/Labs/LightingStudy/LightingStudy.cs#L8) |
| `GUO_LIGHTING_STUDY_CAPTURE` | Labs source | [source](../../godot/GUO/src/Labs/LightingClock/NativeLightingClockProbe.cs#L211) |
| `GUO_LIGHT_ATTRIBUTION_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Shadows/NativeLightAttributionProbe.cs#L86) |
| `GUO_LOGS_SKIP` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeLogs.cs#L53) |
| `GUO_MAPGEN_SKIP` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMapGen.cs#L41) |
| `GUO_MCP_PORT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Automation/McpHost.cs#L43) |
| `GUO_MCP_TOKEN` | Runtime or diagnostic source | [source](../../godot/GUO/src/Automation/McpHost.cs#L51) |
| `GUO_MINIMAP_TEXTURE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Game/UI/Gumps/MiniMapGump.cs#L41) |
| `GUO_MOBILE_DEBUG_PROOF` | Labs source | [source](../../godot/GUO/src/Labs/MobileDebug/MobileDebugProbe.cs#L39) |
| `GUO_MOBILE_GIZMOS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/MobileSyncProbe.cs#L68) / [source](../../godot/GUO/src/Bootstrap/MobileSyncProbe.cs#L110) |
| `GUO_MOBILE_LAPS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/MobileSyncProbe.cs#L74) |
| `GUO_MOBILE_PROBE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L435) / [source](../../godot/GUO/src/Bootstrap/MobileSyncProbe.cs#L16) |
| `GUO_MOBILE_TRACE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/MobileRenderTrace.cs#L48) / [source](../../godot/GUO/src/Bootstrap/MobileRenderTrace.cs#L136) / [source](../../godot/GUO/src/Bootstrap/MobileSyncProbe.cs#L17) |
| `GUO_MULTIEDIT_SKIP` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMultiEdit.cs#L42) |
| `GUO_MULTIMESH_MIN_RUN` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/UltimaBatcher2D.MultiMesh.cs#L47) |
| `GUO_MULTIMESH_SPRITES` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/UltimaBatcher2D.MultiMesh.cs#L36) |
| `GUO_MUSIC_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAiToggle.cs#L178) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAiToggle.cs#L181) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAiToggle.cs#L222) |
| `GUO_NO_MMAP` | Runtime or diagnostic source | [source](../../godot/GUO/src/IO/MMFileReader.cs#L20) |
| `GUO_OPTIONS_LIVE_OUT` | Labs source | [source](../../godot/GUO/src/Labs/Options/NativeOptionsLiveProbe.cs#L38) |
| `GUO_PARTICLES_PROOF` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Particles/AmbientParticlesProbe.cs#L23) |
| `GUO_PERF_DUMP` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfDump.cs#L87) / [source](../../godot/GUO/src/Render/UltimaBatcher2D.cs#L1433) |
| `GUO_PERF_DW_CEILING` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/DepthWorldProbe.cs#L32) |
| `GUO_PERF_GAME_WINDOW` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L395) |
| `GUO_PERF_INTERVAL_COUNTERS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L218) |
| `GUO_PERF_MANIFEST` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfRuntimeIdentity.cs#L38) |
| `GUO_PERF_MINIMAP` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L407) / [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L1304) |
| `GUO_PERF_PARITY_CANVAS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L220) |
| `GUO_PERF_PARITY_COVER_CANDIDATES` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L221) |
| `GUO_PERF_PLAY_UI` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L384) |
| `GUO_PERF_QUIET` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfDump.cs#L106) |
| `GUO_PERF_RAW_FRAMES` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L806) / [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L1303) |
| `GUO_PERF_RUNTIME_ATTRIBUTION` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L219) |
| `GUO_PERF_SAMPLE_SECONDS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfDump.cs#L101) |
| `GUO_PERF_SCENES` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L411) |
| `GUO_PERF_SHOT_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L552) |
| `GUO_PERF_SORT_INPUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.SortInputs.cs#L20) |
| `GUO_PERF_WALK_ORIGIN` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L229) |
| `GUO_PERF_WALK_ROUTE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PerfProbe.cs#L230) |
| `GUO_PHYSICAL_EMITTED_WEATHER` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/NativePhysicalWorldProbe.cs#L451) |
| `GUO_PHYSICAL_PERF` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/NativePhysicalWorldProbe.cs#L50) / [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/NativePhysicalWorldProbe.cs#L320) |
| `GUO_PHYSICAL_SKY_TERMS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/NativePhysicalWorldProbe.cs#L51) / [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/NativePhysicalWorldProbe.cs#L325) |
| `GUO_PHYSICAL_SKY_TRANSITION_LEGACY` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/NativePhysicalWorldProbe.SkyTerms.cs#L191) / [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/NativePhysicalWorldProbe.cs#L45) |
| `GUO_PHYSICAL_WORLD_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/LightPresentationProbe.cs#L167) / [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/NativePhysicalWorldProbe.cs#L47) / [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/ReceiverSoftenProbe.cs#L334) |
| `GUO_PIXELORAMA_ANIMATION_SAVE` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeArt.cs#L393) |
| `GUO_PIXELORAMA_SAVE_PROOF` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeArt.cs#L204) |
| `GUO_POSTFX_TIER` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/PostFx/PostFxStack.cs#L43) |
| `GUO_PROBE_ART` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/ComfyContentProbe.cs#L33) |
| `GUO_PROBE_MUSIC` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/ComfyContentProbe.cs#L29) |
| `GUO_PROBE_REAL_RESTART` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L1239) |
| `GUO_PROBE_SFX` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/ComfyContentProbe.cs#L28) |
| `GUO_REDUCED_MOTION` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/SplashIntro.cs#L88) / [source](../../godot/GUO/src/Input/Touch/WindowMenu.cs#L44) |
| `GUO_RENDER_DUMP_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/RenderDump.cs#L82) |
| `GUO_RETAIN_CANVAS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L515) / [source](../../godot/GUO/src/Render/UltimaBatcher2D.RetainedCanvas.cs#L10) |
| `GUO_RETAIN_CANVAS_RECLAIM_EMPTY` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/UltimaBatcher2D.RetainedCanvas.cs#L12) |
| `GUO_REVIEW_FRAMES` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Review/EffectReviewVideo.cs#L25) |
| `GUO_REVIEW_MODE` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Review/EffectReviewVideo.cs#L27) |
| `GUO_REVIEW_UI_FRAMES` | Runtime or diagnostic source | [source](../../godot/GUO/src/Configuration/UoPlusProbe.cs#L212) |
| `GUO_ROOF_WEATHER_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Weather/NativeRoofWeatherProbe.cs#L34) |
| `GUO_RUST_RIPPLES` | Labs source | [source](../../godot/GUO/src/Labs/HarborWater/RustRipples.cs#L18) |
| `GUO_SCRIPT_PACK_PROBE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/ScriptsProbe.cs#L142) |
| `GUO_SHADOW_MASK_DUMP` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Lights/ProjectedShadowMaskRd.cs#L187) |
| `GUO_SHADOW_OUT` | Labs source | [source](../../godot/GUO/src/Labs/LightingClock/NativeShadowOwnershipProbe.cs#L48) |
| `GUO_SHADOW_PROBE_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Shadows/LampShadowProbe.cs#L139) / [source](../../godot/GUO/src/Render/SpeedMode/Shadows/NativeMobileShadowProbe.cs#L22) / [source](../../godot/GUO/src/Render/SpeedMode/Shadows/ShadowHookProbe.cs#L62) |
| `GUO_SHOT_DUMP` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/ShotDump.cs#L98) |
| `GUO_SHOT_VARIANT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/ShotDump.cs#L111) |
| `GUO_SPEED_WINDOW_VERIFY` | Runtime or diagnostic source | [source](../../godot/GUO/src/Game/Scenes/GameScene.SpeedModeShadows.cs#L150) |
| `GUO_SPLAT_FULL` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Splats/SplatBatcher.cs#L117) |
| `GUO_SPLAT_STAGE` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeMultiEdit.cs#L437) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMultiEdit.cs#L513) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeStudio.cs#L129) |
| `GUO_STATIC_EXPECT_LEGACY` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Shadows/NativeStaticSceneProbe.cs#L91) |
| `GUO_STATIC_SCENE_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Shadows/NativeStaticSceneProbe.cs#L31) |
| `GUO_STORE_EDITOR_PROOF` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreEditorProof.cs#L13) |
| `GUO_STORE_PROOF_SIZE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreProof.cs#L23) |
| `GUO_STORE_PROOF_VIEW` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreProof.cs#L46) |
| `GUO_STORE_SKIP` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeStore.cs#L47) |
| `GUO_TEXT_MESHES` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/UltimaBatcher2D.GlyphMesh.cs#L12) |
| `GUO_UI_SCALE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Input/Touch/UoTheme.cs#L91) |
| `GUO_UOPLUS_PROOF` | Runtime or diagnostic source | [source](../../godot/GUO/src/Configuration/UoPlusProbe.cs#L182) |
| `GUO_VARIANT_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeStudio.cs#L164) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeStudio.cs#L166) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeStudio.cs#L181) |
| `GUO_VERIFY_COVER_CANDIDATES` | Runtime or diagnostic source | [source](../../godot/GUO/src/Game/Scenes/CoverCandidateVerifier.cs#L13) |
| `GUO_VERIFY_GATHER_INPUTS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Game/Scenes/GameScene.GatherInputs.cs#L46) |
| `GUO_VOICE` | Runtime or diagnostic source | [source](../../godot/GUO/src/IO/Audio/VoiceManager.cs#L15) |
| `GUO_VOICES` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeArt.cs#L683) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeArt.cs#L689) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeArt.cs#L708) |
| `GUO_WAKE_AMPS` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/WaterLookShot.cs#L97) |
| `GUO_WAKE_CMD` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/WaterLookShot.cs#L215) |
| `GUO_WAKE_DUMP` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Water/WaterProbe.cs#L363) |
| `GUO_WAKE_REMOVE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/WaterLookShot.cs#L109) |
| `GUO_WAKE_START` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/WaterLookShot.cs#L26) |
| `GUO_WAKE_STILL` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/WaterLookShot.cs#L31) |
| `GUO_WAKE_ZOOM` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/WaterLookShot.cs#L95) |
| `GUO_WATER_BASELINE_INCLUDE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Water/WaterLightingProbe.cs#L55) |
| `GUO_WATER_DEBUG` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Water/WaterRender.cs#L823) |
| `GUO_WATER_LIGHT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/WaterLookShot.cs#L91) |
| `GUO_WATER_LOOK` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Water/WaterRender.cs#L918) |
| `GUO_WATER_PROBE_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Water/WaterLightingProbe.cs#L50) / [source](../../godot/GUO/src/Render/Water/WaterRippleProbe.cs#L83) |
| `GUO_WATER_RAIN_PROOF` | Labs source | [source](../../godot/GUO/src/Labs/WaterRain/WaterRainVisualProbe.cs#L87) |
| `GUO_WATER_STORM` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/Water/WaterRender.cs#L176) |
| `GUO_WATER_WORKBENCH_OUT` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Water/WaterWorkbenchProbe.cs#L34) |
| `GUO_WEATHER_CONTAINMENT_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Weather/WeatherContainmentProbe.cs#L31) |
| `GUO_WEATHER_EXIT_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Weather/WeatherExitRetirementProbe.cs#L25) |
| `GUO_WEATHER_OWN_OUT` | Labs source | [source](../../godot/GUO/src/Labs/Weather/NativeWeatherOwnershipProbe.cs#L47) |
| `GUO_WEATHER_PROBE_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Weather/Clouds/CloudVariantsProbe.cs#L16) / [source](../../godot/GUO/src/Render/SpeedMode/Weather/SpeedModeCloudProbe.cs#L56) / [source](../../godot/GUO/src/Render/SpeedMode/Weather/SpeedModeFogProbe.cs#L81) |
| `GUO_WEATHER_PROOF` | Labs source | [source](../../godot/GUO/src/Labs/Weather/WeatherVisualProbe.cs#L48) |
| `GUO_WEATHER_PROOF_DIR` | Labs source | [source](../../godot/GUO/src/Labs/Weather/WeatherLiveProof.cs#L22) |
| `GUO_WEATHER_SCENE_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/Weather/NativeWeatherSceneProbe.cs#L33) |
| `GUO_WINDOW_SCENE_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Render/SpeedMode/WindowLight/NativeWindowSceneProbe.cs#L47) |
| `GUO_WSS_LIGHT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/WaterLookShot.cs#L202) |
| `GUO_ZLIB` | Runtime or diagnostic source | [source](../../godot/GUO/src/Utility/ZLib.cs#L51) |
| `HOME` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/DataSources.cs#L354) |
| `LOCALAPPDATA` | Runtime or diagnostic source | [source](../../godot/GUO/src/Workspace/Workspace.cs#L72) |
| `OLLAMA_HOST` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/AI/AiChatTab.cs#L261) |
| `OPENAI_API_KEY` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L306) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L309) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAi.cs#L312) |
| `PATH` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/AI/AgentCatalog.cs#L93) / [source](../../godot/GUO/addons/guo_editor/Art/ExternalTools.cs#L30) / [source](../../godot/GUO/addons/guo_editor/Art/ExternalTools.cs#L105) |
| `UO_ART_EXCHANGE` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/Art/ArtDock.cs#L97) / [source](../../godot/GUO/addons/guo_editor/Art/ArtExchange.cs#L99) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeArt.cs#L129) |
| `UO_ART_EXTRACT_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/Panels/ArtSetPanel.cs#L117) / [source](../../godot/GUO/src/Assets/Extracted/ExtractedArtSource.cs#L85) |
| `UO_ART_KEY_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ExtractedArtSource.cs#L118) |
| `UO_ART_PARITY_MODE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ArtSetParityProbe.cs#L47) / [source](../../godot/GUO/src/Assets/Extracted/ArtSetParityProbe.cs#L48) |
| `UO_ART_PARITY_ONLY` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ArtSetParityProbe.cs#L64) |
| `UO_ART_PARITY_OUT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ArtSetParityProbe.cs#L46) |
| `UO_ART_SET` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ExtractedArtSource.cs#L74) |
| `UO_ART_SET_CACHE_MB` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ExtractedArtSource.cs#L260) |
| `UO_ART_SHARD` | Runtime or diagnostic source | [source](../../godot/GUO/src/Assets/Extracted/ExtractedArtSource.cs#L104) |
| `UO_BUILD_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorData.cs#L594) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMcp.cs#L242) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeMcp.cs#L250) |
| `UO_CACHE_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/src/Labs/CompetitionBench/CompetitionBenchProbe.cs#L132) / [source](../../godot/GUO/src/Render/SpeedMode/PhysicalWorld/NativePhysicalWorldProbe.cs#L63) / [source](../../godot/GUO/src/Render/SpeedMode/Weather/NativeCloudSceneProbe.cs#L41) |
| `UO_CLIENT_DATA` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorData.cs#L120) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeClients.cs#L80) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeCoast.cs#L61) |
| `UO_CLIENT_VERSION` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/EditorData.cs#L121) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeCoast.cs#L61) / [source](../../godot/GUO/addons/guo_editor/RunBar.cs#L129) |
| `UO_COMFY_URL` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/Art/ArtDock.cs#L144) / [source](../../godot/GUO/addons/guo_editor/Docks/LayersDock.Author.cs#L37) / [source](../../godot/GUO/addons/guo_editor/StaticStudio/StaticStudioDock.cs#L392) |
| `UO_CONTENT_LOCK` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L1447) / [source](../../godot/GUO/src/Store/StoreDeploymentProbe.cs#L20) / [source](../../godot/GUO/src/Store/StoreDeploymentProbe.cs#L47) |
| `UO_CONTENT_PROBE_COLLISION` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreContentProbe.cs#L53) |
| `UO_CONTENT_PROBE_LAND` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreContentProbe.cs#L48) |
| `UO_CONTENT_PROOF_IMAGE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreContentProbe.cs#L79) |
| `UO_CONTENT_STORE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreDeploymentProbe.cs#L20) / [source](../../godot/GUO/src/Store/StoreDeploymentWindow.cs#L83) / [source](../../godot/GUO/src/Store/StoreOptions.cs#L27) |
| `UO_CUSTOM_DATA` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L1503) / [source](../../godot/GUO/src/Workspace/ClientLaunch.cs#L51) / [source](../../godot/GUO/src/Workspace/ClientLaunch.cs#L82) |
| `UO_DEPLOYMENT_PROOF_COMPACT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreDeploymentProbe.cs#L18) |
| `UO_DEPLOYMENT_PROOF_IMAGE` | Runtime or diagnostic source | [source](../../godot/GUO/src/Store/StoreDeploymentProbe.cs#L58) |
| `UO_PROBE_SHARD_CONTENT` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PregameProbe.cs#L1626) |
| `UO_PROBE_SHARD_CONTENT_SESSION` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/PregameProbe.cs#L1683) |
| `UO_PROFILE_PLATFORM` | Runtime or diagnostic source | [source](../../godot/GUO/src/Configuration/PlatformDefaults.cs#L223) |
| `UO_PYTHON` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorTourWorld.cs#L643) / [source](../../godot/GUO/addons/guo_editor/EditorTourWorld.cs#L646) / [source](../../godot/GUO/addons/guo_editor/EditorTourWorld.cs#L654) |
| `UO_SHARD_DIST` | Editor add-on source | [source](../../godot/GUO/addons/guo_editor/EditorTourBoundaries.cs#L66) |
| `UO_SHARD_GM_ACCOUNTS` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/Admin/AccountsPanel.cs#L207) / [source](../../godot/GUO/src/Bootstrap/InputProbe.cs#L101) / [source](../../godot/GUO/src/Bootstrap/LoginPreflight.cs#L55) |
| `UO_SHARD_GM_PASSWORD` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/InputProbe.cs#L107) / [source](../../godot/GUO/src/Bootstrap/LoginPreflight.cs#L59) / [source](../../godot/GUO/src/Bootstrap/LoginPreflightProbe.cs#L66) |
| `UO_SHARD_OWNER` | Runtime or diagnostic source | [source](../../godot/GUO/addons/guo_editor/Admin/AccountsPanel.cs#L206) / [source](../../godot/GUO/addons/guo_editor/EditorSmokeAdmin.cs#L537) / [source](../../godot/GUO/src/Bootstrap/InputProbe.cs#L92) |
| `UO_SHARD_OWNER_PASSWORD` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/InputProbe.cs#L97) / [source](../../godot/GUO/src/Bootstrap/LoginPreflight.cs#L51) / [source](../../godot/GUO/src/Bootstrap/LoginPreflightProbe.cs#L65) |
| `UO_STORE_URL` | Runtime or diagnostic source | [source](../../godot/GUO/src/Bootstrap/Main.cs#L636) / [source](../../godot/GUO/src/Store/StoreOptions.cs#L18) |
| `UO_WORKSPACE_DIR` | Runtime or diagnostic source | [source](../../godot/GUO/src/Labs/CompetitionBench/CompetitionBenchProbe.cs#L131) / [source](../../godot/GUO/src/Labs/LightingClock/GlowLightInputProbe.cs#L67) / [source](../../godot/GUO/src/Labs/LightingClock/GlowResizeFlashProbe.cs#L64) |
| `XDG_DATA_HOME` | Runtime or diagnostic source | [source](../../godot/GUO/src/Workspace/Workspace.cs#L76) |
