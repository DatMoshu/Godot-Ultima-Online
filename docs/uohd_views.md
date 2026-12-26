# UOHD 3D views (experimental)

A 3D camera over the ordinary game world: Classic, 2:1 isometric and Perspective. The code comes from the UOHD
project (pull request 214). It is off unless the client is launched for it, and the original view stays the default.
Decisions are in [ADR-0062](architecture/ADR-0062-uohd-world.md), fields and formats in
[data_formats section 62](data_formats.md#62-experimental-uohd-world-views).

## Turn it on

1. Set `GUO_UOHD_WORLD=1` in `launchers/_shared/config.local.bat` (or `.sh`), or in the environment, and start the
   client.
2. Open **Options → UOHD**, choose a **View** and click **Apply**.
3. Optional: run `launchers/pipeline/06_uohd_assets build` once. It makes straight 3D walls from your own UO art.

Choose **Original** to go back. That frees everything the 3D view loaded.

## The camera

- Hold Alt and scroll to turn. Add Shift to tilt Perspective. Ctrl and scroll zooms, as always.
- **Camera** on the top bar opens a pad with a compass. Alt+Home resets the view.
- **Lock view to heading** follows your turns. Hold the right mouse button to move ahead and drag to turn.
- In Perspective, or with the heading lock, Left and Right turn and Up walks forward. Clear **Arrow keys steer the
  player** to move by screen direction instead.
- The views are as bright as the original view: night, dungeons, night sight and your own light level all count.
- **Dawn and dusk cycle** (off by default) needs **3D lighting**. It draws the sky, sun and moons from world time
  instead, and ignores the shard's light level while it is on.

## Not drawn in the 3D views yet

Rain and snow, the drag-select box, the circle of transparency, the highlight under the mouse on scenery, a ghost's
grey world, and GUO's water styles and lighting modes. Choose **Original** when you need one.

## Files

The client says in its log and under **Options → UOHD → Files** which of these it found. All are optional.
`launchers/pipeline/06_uohd_assets` explains each one, names what is wrong with a broken one and says where it would
come from. It is part of the GUO source, not of a packaged client; what it builds works in both.

| File | Without it |
|---|---|
| World models | walls, windows, doors and props use the original art |
| Characters | people and animals use the original sprites |
| Footprints | sub-tile walking checks whole tiles |
| Room data | roofs lift by ClassicUO's height rule |

GUO ships none of them and links to none of them: they are made from UO client data or belong to someone else. The
pack the launcher builds is your own data too. Do not share it.

## On a UOHD shard

These need a shard that speaks the UOHD protocol. Every other shard gets ClassicUO's walking, packets and keys.

- **Use sub-tile walking when allowed** (off by default): 16 directions, 6/22 of a tile per step, or 2/22 with Alt.
- **Space jumps** (off by default): release Space to jump, or hold it and click a tile to aim. Chat and Space macros
  come first.
- Ships: **Take the till**, then **Raise anchor**. Up is forward thrust, Down brakes and then reverses, Left and
  Right turn the rudder. **Release the till** to walk on deck.
- With character models installed, step onto a chair or against a bed to sit. Double-click the bed to lie down.
- `GUO_UOHD_MODEL_COLLISION=1` makes an installed world pack part of the walk check. Use it only when the shard uses
  the same pack; otherwise it will correct your position.

## Something looks wrong

| You see | Do this |
|---|---|
| No UOHD page in Options | Start the client with `GUO_UOHD_WORLD=1`. |
| Walls look like a row of cards | Run `06_uohd_assets build`, then switch to Original and back. |
| "Using original art" in the log | Run `06_uohd_assets`. It names the broken file. |
| Room-aware peeling does nothing | It needs room data baked from exactly your map files. |
| Art looks speckled or blurred | GUO samples UO art without blending. `GUO_UOHD_FILTER=smooth` blends it. |
