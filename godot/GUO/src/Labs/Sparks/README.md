# Sparks Lab

Experimental world-space sparks particle system (`GUO_LABS`).

- **Layer:** L4 Labs (`src/Labs/Sparks/`), compiled only when `GUO_LABS` is defined, never in exported builds.
- **Default state:** Off (`SparksLab.Active == false`). When inactive, zero simulation, zero lights, and zero draw calls run.
- **Physics:** Gravity + segment-vs-triangle collision against `PhysicalWorldSnapshot` (`WallBounces` against `BlocksLocalLight` vertical faces, `FloorBounces` against horizontal floor/roof triangles and ground fallback).
- **Rendering:** Up to 8 youngest sparks emit tiny fading `RealtimeLightField.Source` point lights, and all active sparks draw additive emissive cores + trails in `RenderTargets` after the speed-light pass.
- **External dependencies:** None.
