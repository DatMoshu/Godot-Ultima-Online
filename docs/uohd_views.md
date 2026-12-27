# UOHD 3D views (experimental)

A 3D camera over the ordinary game world: Classic, Isometric and Perspective. The code comes from the UOHD project (pull
request 214). Players read the wiki's [3D view](wiki/3D-View.md) page; this guide is for testers and shard owners. The
original view stays the default. Decisions are in [ADR-0062](architecture/ADR-0062-uohd-world.md), fields and formats in
[data_formats section 67](data_formats.md#67-experimental-uohd-world-views).

## Turn it on

1. Open **Options → 3D view**, choose a **View** and click **Apply**. Windows offers the page to everyone.
2. For the extras below, or on another platform, set `GUO_UOHD_WORLD=1` in `launchers/_shared/config.local.bat` (or
   `.sh`), or in the environment, before the client starts. `0` takes the views out.

Walls, roofs, floors and stairs are shaped from your own UO art while you play. Choose **Original** to go back. That
frees everything the 3D view loaded.

## The camera

- Hold Alt and scroll to turn. Add Shift to tilt Perspective. Ctrl and scroll zooms, as always.
- **Camera** on the options page, or on the top bar with the extras, opens a pad with a compass. Alt+Home resets the view.
- Click the lit view on the pad to flip to the original view, and again to come back.
- **Turn the view with my character** follows your turns. Hold the right mouse button to move ahead and drag to turn.
- In Perspective, or with the heading lock, Left and Right turn and Up walks forward. Clear **Arrow keys steer the
  player** to move by screen direction instead.
- The views are as bright as the original view: night, dungeons, night sight and your own light level all count.
- **Sun, moons and sky follow the world clock** (an extra, off by default) needs **Light and shadow in 3D**. It draws the sky, sun and moons from world time
  instead, and ignores the shard's light level while it is on.

## Not drawn in the 3D views yet

The circle of transparency, the aura under people's feet, the highlight under the mouse on the ground, and GUO's water
styles, lighting modes, HD art packs and added weather effects. Scenery UO blends, such as glass and energy fields, is
solid; a house that is being placed shows every second pixel. Choose **Original** when you need one of these. Rain, snow
and the drag-select box are drawn over the finished picture.
A ship needs downloaded models or a world pack to look right from any angle but UO's own.

## Files

The client says in its log, and with the extras under **Options → 3D view → Files**, which of these it found. All are optional.
`launchers/pipeline/06_uohd_assets` explains each one, names what is wrong with a broken one and says where it would
come from. It is part of the GUO source, not of a packaged client.

| File | Without it |
|---|---|
| World models | buildings, stairs, tables and counters are shaped from the original art; other props are pictures |
| Downloaded models | the same as without world models. Install a pack under **Options → 3D view → Downloaded models** |
| Characters | people and animals use the original sprites |
| Footprints | sub-tile walking checks whole tiles |
| Room data | roofs lift by ClassicUO's height rule |

GUO ships none of them. Apart from the downloaded models, which hold no UO art, they are made from UO client data or belong to someone else. The
pack the launcher builds is your own data too. Do not share it.

## On a UOHD shard

These need a shard that speaks the UOHD protocol. Every other shard gets ClassicUO's walking, packets and keys.

- **Fine steps** (off by default): 16 directions, 6/22 of a tile per step, or 2/22 with Alt.
- **Space jumps** (off by default): release Space to jump, or hold it and click a tile to aim. Chat and Space macros
  come first.
- Ships: **Take the till**, then **Raise anchor**. Up is forward thrust, Down brakes and then reverses, Left and
  Right turn the rudder. **Release the till** to walk on deck.
- With character models installed, step onto a chair or against a bed to sit. Double-click the bed to lie down.
  Without the models your character lies in the bed too, but does not sit.
- `GUO_UOHD_MODEL_COLLISION=1` makes an installed world pack part of the walk check. Use it only when the shard uses
  the same pack; otherwise it will correct your position.

## Something looks wrong

| You see | Do this |
|---|---|
| No 3D view page in Options | Start the client with `GUO_UOHD_WORLD=1`. |
| The original view comes back with a message | An error stopped the 3D view. The log has it, on a line with `The 3D view failed`. |
| Walls look like a row of cards | Turn on **Walls and roofs in 3D**. A new street needs a moment. |
| "Using original art" in the log | Run `06_uohd_assets`. It names the broken file. |
| Room-aware peeling does nothing | It needs room data baked from exactly your map files. |
| Art looks speckled, or too soft | **Smooth art** on the 3D view page blends UO's pixels. Off keeps them as they are. |
