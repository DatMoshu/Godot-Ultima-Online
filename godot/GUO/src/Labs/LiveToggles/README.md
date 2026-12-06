# Labs live toggles (`labs fog`, `labs sparks`)

L4 Labs (`src/Labs/LiveToggles/`), compiled only with `GUO_LABS` (`-p:GuoLabs=true`, Debug). Never in an export.

- **Commands:** `labs fog on|off`, `labs sparks on|off|burst`, usage line on anything else. Registered through
  `LabsRegistration.RegisterLiveToggles` on the shared `Context.Command` and `Context.Option` seam.
- **Options:** two action rows, `Labs: Fog (Volumetrics, Britain plaza)` and `Labs: Sparks (bursts near lights)`.
- **Gate:** both labs need the Lighting speed mode option (`profile.LightingSpeedMode` and `SpeedModeDebug.Supported`).
  If either is missing, the command prints a message naming the option and changes nothing.
- **Stepping:** `GameScene.Update` calls `LiveToggles.Step` once per game update under `GUO_LABS`. It passes
  `Time.Delta`, clamped to 0.1 s, and the shard light level. A lab is touched only while it is `Active`.
- **Scene lights:** `GameScene` (speed-mode path, `GUO_LABS` only) hands the sparks lab up to 48 scene light
  positions, and sparks pick the nearest one within 14 tiles of the player as a burst origin.
- **Off state:** `off` sets `Active = false` and clears the lab, so nothing is drawn or lit.

## Automated contract check

`LiveTogglesProbe` (`src/Labs/LiveToggles/`) drives the real command path: `CommandManager.Execute("labs", ["labs", ...])`, the same call `SystemChatControl` makes for `-labs ...`. It needs `--depth-world`, so the speed-mode gate is the profile flag alone:

```
godot-console --headless --path godot/GUO --quit-after 120 res://src/Labs/LiveToggles/LiveTogglesProbe.tscn -- --depth-world
```

It checks that `labs fog on` and `labs sparks on` are refused with the option named while speed mode is off; that with it on they activate and advance over `Step`; that `labs sparks burst` adds sparks; that `off` clears both labs and a following `Step` changes nothing; and that an unknown verb prints the usage line. `launchers/dev/smoke.bat` and `smoke.sh` run it when `GuoLabs=true`, printing `[labs-commands] PASS`.
