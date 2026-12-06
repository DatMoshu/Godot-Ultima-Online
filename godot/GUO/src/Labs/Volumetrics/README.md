# Volumetrics Lab

Experimental world-space GPU raymarched atmospheric & fire effects (`GUO_LABS`).

- **Layer:** L4 Labs (`src/Labs/Volumetrics/`), compiled only when `GUO_LABS` is defined, never in exported builds.
- **Default state:** Off (`VolumetricsLab.Active == false`). When inactive, zero simulation, zero lights, and zero draw calls run.
- **Effects (`volumetrics.gdshader` + `VolumetricsLab.cs`):**
  - Depth-aware 3D FBM ground fog using `surface_buffer` so buildings/roofs cleanly occlude it, with soft contact fading, height falloff, sun-shadow dimming via `light_buffer`, and per-sample realtime light-field scattering.
  - Raymarched self-shadowed volumetric smoke plumes (campfire + chimney) expanding and curling with wind, featuring a dark core and fire/sky-lit rim.
  - Wall-occluded volumetric light shafts descending from lamps and fire through the fog, plus 3D dust motes illuminated inside light beams and rising additive campfire embers.
- **External dependencies:** None.

## Live play (`labs fog`)

Build with `-p:GuoLabs=true` as in the Sparks README, turn on **Lighting speed mode**, then type:

- `labs fog on`: starts the ground fog and campfire at Britain bank plaza (`1435, 1697`). `Daylight`
  follows the shard light level (0 = full light, 1 = darkest) each frame, not the recorder's ramp.
- `labs fog off`: stops stepping and clears the fog and embers.

The emitters are fixed at Britain bank plaza. When the player is more than 40 tiles away, the lab prints
a note once; the fog is not visible from there. Options has a `Labs: Fog (Volumetrics, Britain plaza)` row.
