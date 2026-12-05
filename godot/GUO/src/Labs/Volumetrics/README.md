# Volumetrics Lab

Experimental world-space atmospheric & fire effects (`GUO_LABS`).

- **Layer:** L4 Labs (`src/Labs/Volumetrics/`), compiled only when `GUO_LABS` is defined, never in exported builds.
- **Default state:** Off (`VolumetricsLab.Active == false`). When inactive, zero simulation, zero lights, and zero draw calls run.
- **Effects:**
  - World-space curling volumetric smoke plumes from a chimney and campfire.
  - Drifting ground fog banks tinted by nearby lamps/torches, with additive volumetric light shafts through the fog.
  - Floating dust motes that brighten when passing through lamp light beams.
  - Rising flickering embers above a campfire (with a warm flickering campfire point light).
- **External dependencies:** None.
