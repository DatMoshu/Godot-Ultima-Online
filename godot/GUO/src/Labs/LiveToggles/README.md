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
