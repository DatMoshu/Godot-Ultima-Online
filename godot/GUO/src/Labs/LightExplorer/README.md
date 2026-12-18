# Light Explorer (`lightexplorer`)

L4 Labs (`src/Labs/LightExplorer/`), compiled only with `GUO_LABS` (`-p:GuoLabs=true`, Debug). Never in an export.
A developer lane for the Lighting speed mode (ADR-0048): look at what the light pass sees, list and tune this
frame's lights, author extra lights, and propose lights for a house. It needs the Lighting speed mode option on.

- **Off state.** Until `lightexplorer ...` is typed, its Options row is opened or `GUO_LIGHT_EXPLORER=1` is set,
  every hook returns at once: no file is read, no light changes, and the debug view id pushed to the shader is 0.
  `lightexplorer close` returns to that state. With the mode off (Classic lighting) nothing here runs at all.
- **Seams in shared code** (all `#if GUO_LABS`): the offer seam (`RecordRealtimeLight`), the offer list before the
  frame is built and the finished frame (`GameScene.SpeedMode.cs`), two view ids in spare push-constant slots
  (`LightPass.cs`) and two comment markers in `light_fragment.glsl.txt` that a Labs build replaces. A build
  without Labs compiles the same shader as before.
- **Dependencies:** none (no process, service, model or download), so there is no doctor launcher.

## Debug views

`lightexplorer view <name|number>`; the window shows each view's legend with its units.

| # | Name | Shows |
|---|---|---|
| 0 | `off` | the ordinary frame |
| 1 | `depth` | world Z, grey 0..1 = player Z -20 .. +80 UO Z, orange lines between storeys |
| 2 | `shape` | surface class colours, window-opening flag yellow, sheltered pixels dimmed |
| 3 | `ao` | contact occlusion on floors and roofs, white 1.0 .. black 0.66 |
| 4 | `direct` | sun key x sun shadow plus every lamp, linear |
| 5 | `ambient` | sky colour x contact occlusion x roof share, linear |
| 6 | `occlusion` | lamp energy delivered (green) and removed by reach or shadow (red); sun shadow blue |
| 7 | `bleed` | lamp light that crosses the building envelope (magenta), same side (grey), window pixels yellow |

A view replaces the multiply of the light buffer with the buffer itself, switches the soften blur off and, except in
`direct`, leaves the window patches out. The `bleed` view compares the cover flag of the lamp's tile with the
pixel's, so an inner wall face whose plane falls on an unsheltered tile also reads magenta: use the table's Bleed
column (below) for a measurement.

## The table

One row per light of the frame: stable id, source, position (tile x, y; UO z), colour, intensity (the light energy
multiplier, 2.2 is a classic lamp), range in tiles, on/off, and two measurements against the proxy shape.

| Id | Source |
|---|---|
| `st:x,y,z:graphic` | a static or multi part (window statics are marked "window glow") |
| `it:serial`, `mo:serial` | an item, or a light a mobile carries: the row follows it |
| `fx:x,y,z` | a spell, showcase or Labs effect light |
| `cu:n`, `he:room:tile` | an authored light: custom, or accepted from the house heuristic |
| `sp:opening:lamp` | opening spill, derived each frame (below) |

A world light can be switched off or tuned; that is an explicit override stored by id, and `revert` drops it, so
item-linked behaviour is untouched until someone edits it. Authored lights can also be moved and deleted. Bounds:
range 1..8 tiles, intensity 0..8, 64 authored lights a facet. Every change is one undo step (`undo`, `redo`).
Nothing is written until `save`; `reload` returns to the file (`labs_light_explorer.json` in the profile folder,
or `GUO_LIGHT_EXPLORER_FILE`; schema `guo/light-explorer@0`).

**Bleed** is the share of a lamp's reach-lit tiles that a wall line of the proxy shape blocks; **Clip** is the
share of tiles the shape can see that the reach map leaves dark. Both compare tile centres at floor height.

## Proxy shape

One floor of the visible area as wall lines on the tile lattice, openings (windows, doors), whole-tile solids,
shelter and rooms, built from the same chunks the speed-mode grid reads plus live door items
(`GameScene.LightExplorer.cs`, `LightProxy.cs`). It answers one question, "is this segment free of walls":
clear, through an opening, blocked, or unknown (outside its bounds; never clear). It is not collision and has no
gameplay authority. `lightexplorer proxy on` draws it; `lightexplorer dump` writes it as `guo/light-proxy@0`.
Limits: one floor around the player's Z, a fixed sill and head for a window's opening, door state known only for
the classic `0x0675..0x06F4` families (anything else is "unknown" and blocks), no roofs, stairs or terrain.
A second shape source can be plugged in (`LightExplorer.SecondShape`); the table then shows both measurements.

## House lights and opening spill

- `lightexplorer house preview` proposes lights for the building the player stands in (rooms joined by doors);
  `house preview all` for every room in view. Count from room area, placed on fixture hints and usable surfaces,
  off doors and panes, in sight of windows, apart from each other and from lights already there. Ids come from
  the room and tile, so a second preview or accept adds nothing. `house accept` is one undo step; `save` keeps it.
- `lightexplorer spill on`: every lamp standing in a room sends a small warm light out through each window or
  open door it can see (a segment query at the opening's height). No opening, a closed door or an unlit room
  gives none. Derived each frame, never saved.

## Window walls cast (`lightexplorer windows on`)

Without it a window wall piece casts nothing: the reach map, the wall-shadow grid and the physical world all
drop it, so each window is a gap the full height and width of the wall, a roof piece the slope recipe cannot
place leaves the room open to the sun, and a door leaf never casts. With the switch on, the physical world
(ADR-0049) takes a window piece as its wall with a rectangular opening (from the art's see-through pixels, else
a centred default: half the span wide, Z 6 to 17), an unplaced roof piece as a flat lid at its base with a short
skirt, and a door leaf as a wall where it is drawn. Sun shadows and the nearest structural lamps then follow the
opening. Experiment only: the opening and the lid are approximations, lamps beyond the structural set still use
the reach map, and `close` switches it off. The seams are in `LightOpenings.cs`, `NativePhysicalWorldProducer.cs`,
`NativePhysicalWorldCache.cs` and `PhysicalArtRecipe.cs`; in a build without Labs the switch is a constant false.

## Commands

`lightexplorer [open|close] | view <name> | select <id>|none | isolate on|off | markers on|off | proxy on|off |
spill on|off | windows on|off | add [x y z] | delete <id> | set <id> <enabled|intensity|range> <value> | revert <id> | undo | redo |
save | reload | house preview [all]|accept|clear | list | dump | cost`. Options row: `Labs: Light Explorer`.

## Automated contract check

```
godot-console --headless --path godot/GUO --quit-after 120 res://src/Labs/LightExplorer/LightExplorerProbe.tscn
```

Synthetic data, no shard: the store (bounds, undo, save and reload, a foreign file refused), the proxy shape
(walls, a window's height band, closed, open and unknown doors, rooms, unknown outside the bounds), the heuristic
(stable ids, no duplication, fixture and door rules), the command path and the two shader markers. Require exit 0
and `[light-explorer-probe] PASS`. `launchers/dev/smoke.bat` and `smoke.sh` run it when `GuoLabs=true`.
Scenario: `tools/scenarios/client/light_explorer.md`.
