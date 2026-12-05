# Lighting Speed Mode: day/night target parity, 6-lamp depth occlusion, and sliced capture

Layer L1; existing `LightingSpeedMode` is off by default on new and old profiles
(exposed in Classic Options and UO+ Options). No new profile fields, chat commands
or shader-only toggles are added.

## Automated probes and smoke

1. Build `godot/GUO/GUO.csproj` with the pinned .NET SDK (`0` errors).
2. Run the headless smoke probes (also wired into `launchers/dev/smoke.bat` and `smoke.sh`):
   - `godot-console --headless --path godot/GUO res://src/Render/Lights/RealtimeLightsProbe.tscn` (`[Realtime lights] PASS`)
   - `godot-console --headless --path godot/GUO res://src/Render/SpeedMode/SkyLightTermsProbe.tscn` (`[sky-light-terms] PASS`)
   - `godot-console --headless --path godot/GUO res://src/Render/SpeedMode/WindowLight/WindowLightProbe.tscn` (`[window-light-probe] PASS`)
   - `godot-console --headless --path godot/GUO res://src/Render/SpeedMode/PhysicalWorld/PhysicalWorldProbe.tscn` (`[physical-world] PASS`)
3. Run the rendered RenderingDevice probe (no `--headless`):
   - `godot-console --path godot/GUO res://src/Render/SpeedMode/PhysicalWorld/StructuralLampProbe.tscn` (`[structural-lamp] PASS`)

## Off-state parity proof

1. Run the rendered speed-mode probe with external output:
   `godot-console --path godot/GUO -- --lighting-speed-probe "--lighting-speed-out=EVIDENCE/off_state_probe" --no-focus`
   Verify default-off persistence and byte-identical Classic colour/draw parity.
2. On a live shard at Britain Bank (`1428, 1698, 0`, `zoom=1.4`, fixed dusk/noon sun),
   capture `off_before` (`LightingSpeedMode=false`), toggle `LightingSpeedMode=true`
   (`on_mid`), and toggle `LightingSpeedMode=false` (`off_after`). Verify `off_before`
   and `off_after` are pixel-identical while `on_mid` differs.

## Visual and chunk-crossing acceptance (Britain Bank, 1280x720)

1. Verify Noon, Dusk, and Midnight with `LightingSpeedMode=true`,
   `SpeedModeLampShadows=10`, `SpeedModeSunShadows=true`, `SpeedModeWindowLight=true`:
   - Noon: PCF sun shadows across terrain, floors, roofs, walls, and cards; full-daytime
     walls match their roof trims without dark upper-wall bands; ground/roof contact AO.
   - Dusk: lower-right sun azimuth, warm/sky contrast, strict outdoor lampposts
     (`0x0B20`–`0x0B28`) active on schedule with emissive heads.
   - Midnight: 6-lamp 3D structural depth occlusion (per-slot caching, selective
     invalidation, Early-Z scissor, horizontal grazing bias) and night window facade
     glow with exterior ground spill.
2. Walk across chunk boundaries (`1428..1452..1428, 1698, 0`): confirm `IncrementalCapture`
   keeps the previous immutable snapshot active until completion with zero shadow pop
   and bounded per-frame capture time (`max < 4 ms`, `pass2_reads = 0`).
3. Record a 60 fps Movie Maker 24-hour cycle clip with startup/login frames trimmed out
   and verify distinct frame progression across noon, dusk, and midnight.
