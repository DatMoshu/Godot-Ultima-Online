# client.labs.sparks — L4 gravity sparks with world collision

Requires a Debug `GuoLabs=true` build (`dotnet build godot/GUO/GUO.csproj -p:GuoLabs=true`). Inert (`SparksLab.Active == false`) by default and excluded from Release/export builds (`#if GUO_LABS`).

## Automated contract check

Run the headless Labs probe after building with `GuoLabs=true`:

```
godot-console --headless --path godot/GUO --quit-after 60 res://src/Labs/Sparks/SparksProbe.tscn
```

Require exit `0` and `[sparks-lab] PASS`. `launchers/dev/smoke.bat` and `launchers/dev/smoke.sh` run this probe when `GuoLabs=true` (and skip it when `GuoLabs=false`).

The `labs sparks` command path (through `CommandManager.Execute`, with the speed-mode gate) is checked by `src/Labs/LiveToggles/LiveTogglesProbe.tscn` (`[labs-commands] PASS`), run by the same smoke block; see `src/Labs/LiveToggles/README.md`.

## Visual showcase

With `LightingSpeedMode=True` at night, `ShotDump` step `sparks:600` enables `SparksLab.Active` at Britain Bank plaza (`1435, 1697`), launches bursts toward the south bank wall, left plaza wall, and floor, and records `WallBounces`, `FloorBounces`, additive emissive sparks, and tiny fading point lights.

## Live play

With a `GuoLabs=true` build and Lighting speed mode on, log in and type `labs sparks on` (at Britain bank plaza at dusk for fog). Bursts appear without ShotDump; `labs sparks off` clears them. Commands and messages: `src/Labs/LiveToggles/README.md`.
