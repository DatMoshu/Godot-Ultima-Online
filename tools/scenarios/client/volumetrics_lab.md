# client.labs.volumetrics — L4 world-space volumetrics & fire

Requires a Debug `GuoLabs=true` build (`dotnet build godot/GUO/GUO.csproj -p:GuoLabs=true`). Inert (`VolumetricsLab.Active == false`) by default and excluded from Release/export builds (`#if GUO_LABS`).

## Automated contract check

Run the headless Labs probe after building with `GuoLabs=true`:

```
godot-console --headless --path godot/GUO --quit-after 60 res://src/Labs/Volumetrics/VolumetricsProbe.tscn
```

Require exit `0` and `[volumetrics-lab] PASS`. `launchers/dev/smoke.bat` and `launchers/dev/smoke.sh` run this probe when `GuoLabs=true` (and skip it when `GuoLabs=false`).

The `labs fog` command path (through `CommandManager.Execute`, with the speed-mode gate) is checked by `src/Labs/LiveToggles/LiveTogglesProbe.tscn` (`[labs-commands] PASS`), run by the same smoke block; see `src/Labs/LiveToggles/README.md`.

## Visual showcase

With `LightingSpeedMode=True` at night, `ShotDump` step `volumetrics:600` enables `VolumetricsLab.InitBritainPlaza()` at `1435, 1697` and renders curling chimney/campfire smoke, lamp-lit drifting ground fog with volumetric light shafts, dust motes inside light beams, and rising embers above a flickering campfire light.

## Live play

With a `GuoLabs=true` build and Lighting speed mode on, log in and type `labs fog on` (at Britain bank plaza at dusk for fog). Fog appear without ShotDump; `labs fog off` clears them. Commands and messages: `src/Labs/LiveToggles/README.md`.
