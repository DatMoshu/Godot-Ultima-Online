# Volumetrics Lab

Experimental world-space GPU raymarched atmospheric & fire effects (`GUO_LABS`).

- **Layer:** L4 Labs (`src/Labs/Volumetrics/`), compiled only when `GUO_LABS` is defined, never in exported builds.
- **Default state:** Off (`VolumetricsLab.Active == false`). When inactive, zero simulation, zero lights, and zero draw calls run.
- **Effects (`volumetrics.gdshader` + `VolumetricsLab.cs`):**
  - Depth-aware 3D FBM ground fog using `surface_buffer` so buildings/roofs cleanly occlude it, with soft contact fading, height falloff, sun-shadow dimming via `light_buffer`, and per-sample realtime light-field scattering.
  - Raymarched self-shadowed volumetric smoke plumes (campfire + chimney) expanding and curling with wind, featuring a dark core and fire/sky-lit rim.
  - Wall-occluded volumetric light shafts descending from lamps and fire through the fog, plus 3D dust motes illuminated inside light beams and rising additive campfire embers.
- **External dependencies:** None.
