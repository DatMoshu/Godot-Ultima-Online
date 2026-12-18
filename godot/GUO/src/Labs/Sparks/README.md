# Sparks Lab

Experimental world-space sparks particle system (`GUO_LABS`).

- **Layer:** L4 Labs (`src/Labs/Sparks/`), compiled only when `GUO_LABS` is defined, never in exported builds.
- **Default state:** Off (`SparksLab.Active == false`). When inactive, zero simulation, zero lights, and zero draw calls run.
- **Physics:** Gravity + segment-vs-triangle collision against `PhysicalWorldSnapshot` (`WallBounces` against `BlocksLocalLight` vertical faces, `FloorBounces` against horizontal floor/roof triangles and ground fallback).
- **Rendering:** Up to 8 youngest sparks emit tiny fading `RealtimeLightField.Source` point lights, and all active sparks draw additive emissive cores + trails in `RenderTargets` after the speed-light pass.
- **External dependencies:** None.

## Live play (`labs sparks`)

Build with `dotnet build godot/GUO/GUO.csproj -c Debug -p:GuoLabs=true`, log in, turn on the
**Lighting speed mode** option (sparks draw and light inside it), then type:

- `labs sparks on`: a burst near a nearby scene light every 1.2 s (or at the player when no light is near).
- `labs sparks burst`: one burst at the player now (turns sparks on if they are off).
- `labs sparks off`: stops stepping and clears every spark.

Options also has a `Labs: Sparks (bursts near lights)` row that toggles the same state. Without
Lighting speed mode, each command prints a message naming the option and changes nothing.
Inactive sparks cost nothing: `GameScene` steps the lab only while `Active`.
