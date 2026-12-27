# UOHD world views

From the GUO checkout with the configured .NET Godot engine and UO install,
run the following in a display session.

```sh
dotnet build godot/GUO/GUO.csproj -p:Optimize=true
export GUO_UOHD_WORLD=1
export GUO_UOHD_SHOT="$PWD/tools/scenarios/client/uohd_world.json"
GUO_UOHD_CASE=exercise GUO_ENGINE_ARGS="--fixed-fps 60" launchers/game/play.sh \
  --silent --window-size 1600x1200 --shot-after 45 --screenshot-name exercise
```

The Debug-only fixture bypasses login and creates a disposable character
profile. GUO ships none of the UOHD packs, so a case that checks one ends with
exit code 77 and a line naming the missing file. `launchers/pipeline/06_uohd_assets`
lists them. These cases need no pack: `ordinary`, `walk-*`, `switch-views`, `shard-light`, `late-shapes`, `model-pack`, `pace-*`, `drag-select`, `play-*`, `street`, `classic`,
`dimetric`, `pier`, `iso-steps`, `fallback`, `moonglow-house`, `window-panes`, `chair`, `roof-hidden`,
`celestial-clock`, `controls-test`, `heading-test`, `arrow-test`, `turn`, `sail`
and `helm-east`.

`ordinary` sends UOHD packets on a connection that never made the offer and
checks that ClassicUO's handlers, walk and keys answer. The `walk-*` cases ask
ClassicUO's walk and the shared solver about every step within 24 tiles of seven
places and print any difference. `switch-views` opens and leaves the 3D views
13 times, flips Smooth art in each, and fails if nodes, objects or memory keep growing. The
last view gets an error on purpose, so one `The 3D view failed` line belongs there: the client
has to go back to Original by itself. Expect `[UOHD] View switch check passed.` `shard-light` sends light packets and checks
that the 3D views get as bright as ClassicUO would draw the same moment. `late-shapes` asks for a building piece while
others are still being read and checks that none of them stays a picture. Expect `[UOHD] Shape check passed.` `model-pack` makes a small [model pack](../../../docs/data_formats.md#downloaded-models) in a temporary folder and checks which shape each object gets, that a damaged
file is refused and that turning it off, swapping it and removing it leave nothing behind. It never touches an installed
pack. Expect `[UOHD] Model pack check passed.` `pace-bank`, `pace-castle` and `pace-trinsic` walk a fixed route at ten tiles a second and print
the frames over 16 and 33 ms and the longest one. Compare two builds on the same machine, with nothing else running. `pier` shows Britain's docks: bollards and ropes stand on the planks, not in them. `iso-steps` moves the player through a tile in part steps and checks that the ground does not flicker. Expect `[UOHD] Step check passed.` `drag-select` drags a box with the mouse
in Perspective and checks that it opens a health bar for exactly the people inside. Run it for 60 frames or more.
`play-classic` and `play-perspective` are a street after a fight. Names have to appear over people, a corpse and a stack
and stay there when the camera turns. The mouse has to find the corpse and go through a flying arrow. A house that is
being placed has to stay under the mouse, and its hidden pieces have to be gone. `play-original` asks the same of the
original view, so a fault in the check itself shows. Run them for 240 frames: they end with a name, a corpse, a stack, an
arrow and lightning in the picture. Expect `[UOHD] Play check passed`.

`client.uohd.views` is the live check. It logs in on an ordinary dev shard, picks
each 3D view from Options, walks in it, returns to Original, opens the backpack
and logs out. The account needs a character and staff rights, because the walk starts
from a fixed street in Britain. Put its password in `GUO_SCENARIO_PASSWORD`.

```sh
launchers/dev/scenario_run.sh client.uohd.views --var account=NAME
```

On Windows run it with `GUO_UOHD_WORLD` unset, as a player starts GUO. Elsewhere set it to `1` first.

With the workspace model pack installed, `exercise` prints six checked-frame
messages through frame 27, a checked animated pose at frame 36 and a clean exit.
The exercise verifies classic and dimetric tile steps, vertical scale, picking
the dressed player's mesh, switching to sprite picking with the lights off,
the torch height, range and atlas footprint, walking before and after
rotation and re-entry after Original. It then injects
a dance announcement and checks that the hand joint moves and a walking NPC
advances through its cycle. A detached mobile checks reel and pavane distances,
the wait for a step, its halfway pose, preserved facing and cancellation.
The camera checks also project one unit of mobile height in each view,
verify the foot anchor and check the submitted pixels for both partial
edge coverage and solid interiors. Colour, UV and coverage must remain
constant across each pixel quad.

Run `celestial-clock` for at least 22 frames. It sends held morning,
afternoon and midnight packets through the live handler and checks a bad
version, shadow direction, sky visibility, disabling the cycle and restoring
moonlight. Look for `Clock, directional shadows and sky toggle passed.`

To compare against ClassicUO, point `GUO_UOHD_SHOT` at the workspace's
`UltimateOrchestration/scripts/shots/celestial_cycle.json` and use
`--window-size 1200x900`. Compare `morning-shadows`, `noon-shadows` and
`evening-shadows` at the same street corner. For the sky use `dawn-east`,
`dusk-west` and `trammel-gibbous`. The adapter reads the season and
`debug_camera` pitch, yaw, perspective and zoom. A fixed `celestial_hour`
also specifies orbital time, including days past the first 24 hours.
Omitting it keeps ordinary screenshots independent of the live clock.

To check the Moonglow house, run the camera orbit with the same environment.

```sh
GUO_UOHD_CASE=moonglow-house GUO_UOHD_ORBIT_OUT="$(mktemp -d)/house" \
  GUO_ENGINE_ARGS="--fixed-fps 60" launchers/game/play.sh --silent --window-size 2400x1800
```

The fixture moves the acknowledged range centre 28 tiles south and back
without resending the furniture. Expect a passing check for ten items,
including deletion just outside the 32-tile item and 38-tile light ranges.
At 135 degrees (frame 002), all three paintings should follow the north
wall, the plate should lie on the table, and the magenta rug should be
invisible through the blue robe. The oven and fireplace should remain
against the wall after the return.

To check room peeling, use the Britain map and shapes matching the enclosure bake.

```sh
for scene in room-ground room-upper room-outside room-classic room-dimetric room-cellar
do
  GUO_UOHD_CASE="$scene" GUO_ENGINE_ARGS="--fixed-fps 60" launchers/game/play.sh \
    --silent --window-size 2400x1800 --shot-after 48 --screenshot-name "$scene" || exit 1
done
```

Each case should print `[UOHD] Room check passed`. Captures wait up to 180
additional frames for verification and publication. The checks compare the
room, tile count, local ceiling and selected objects with ClassicUO's
`roof_peel_britain.json`. For a full comparison, copy a matching reference
shot's `roof_probes` from its output `shots.json` into `check_room.roof_probes`.
The dimetric case tests a saved global hide-roofs preference. The cellar
must show the street around the opening while hiding the ground overhead.

For the roof valley and open-water seams at 2907, 968, run the night
fixture with a world viewport at least 866 pixels tall. It checks the
rendered pixels for the orange wall and brown seabed visible through gaps.
Expect `[UOHD] Tile seam check passed.`

```sh
GUO_UOHD_CASE=tile-seams GUO_ENGINE_ARGS="--fixed-fps 60" launchers/game/play.sh \
  --silent --window-size 2400x1800 --shot-after 42 --screenshot-name tile-seams
```

For roof checks, keep the environment above and run each named case.

```sh
for scene in gable-trinsic gable-dimetric roof-thatch gable-classic gable-vesper roof-hidden
do
  GUO_UOHD_CASE="$scene" GUO_ENGINE_ARGS="--fixed-fps 60" launchers/game/play.sh \
    --silent --window-size 2400x1800 --shot-after 18 --screenshot-name "$scene" || exit 1
done
```

Each run must print a passing `[UOHD] Roof check`. Trinsic uses the authored
gable in the default Classic view and fits it to the shifted roof in Isometric
and Perspective. The rotated Classic case `gable-vesper` also checks for
plaster showing through the shingles at (3017, 774). Expect a passing
`[UOHD] Gable surface check` after frame 16. The thatch in Britain must have
pitch corrections and wall support. The hidden-roof control must report zero
adjustments. These checks need a world model pack with roofs.

Use a 1200×900 game viewport for the close comparisons (a 2400×1800 window
at 2× display scale). In `layers-front` the blue
robe should cover the brown shirt across the sleeves and chest. In
`layers-back` the cloak should cover the robe down the centre of the back.
Check for seven equipment pieces in both logs. At close zoom, check for
square pixels at the collar, head and cloak and darkened edge pixels
where the arms meet the robe. In `window-panes` inspect
the divided windows above and to the right of the player. Look for the
interior through the gaps and continuous narrow frames. Allow the reference
client to finish loading atlas pages before comparing these details.

Compare `moonglow-eaves` with ClassicUO's Classic projection. The first
course should reach down to the same point above the door. In
`moonglow-eaves-perspective` the wood should show through the cutouts
directly below the shingles without a solid black strip. In
`animal-proportions` check both bear facings against the horse and player.
The bears use sprite art with the current model pack. In `forge-light`
expect one local light and no carried torch. Check the pool on the slope.

Compare `street` (one skeletal player, two equipment pieces) to `sprites`
with only 3D mobiles disabled. Point `UOHD_MODELS_DIRECTORY` at an empty
folder and check that `street` matches `sprites`. Unset it before continuing.
Use `crowd` for front and back views of humans, horses and an unsupported
animal. Use `mounted` for a dressed rider and a horse sharing the depth buffer.
Use `dragon` for a large creature with a different rig and textured wings.
Use `chair` for a seated, dressed player with planted feet. Use `turn` for a
32-degree heading and full steering lock. Check for two dressed models at
the stern and an unbroken rail where the rudder turns.

Run with `GUO_UOHD_CASE=street`, `classic`, `dimetric`, `fallback` or
`options` for individual captures. Compare street to fallback for model
coverage. Point `UOHD_WORLD_MODELS_DIRECTORY` at an empty directory to check
the "not installed" line and continued rendering, and at a pack with a truncated
`models.bin` to check the warning. Unset it to recover. Run street without
`--shot-after` to orbit, tilt, zoom, and change views with Apply. Check that
each setting appears once under Options → 3D view, and Cancel leaves the previous view.
Unset `GUO_UOHD_WORLD` to confirm that a character starts in the original view and the extras are hidden, and set it to `0`
to confirm that the page is gone.

For the gumps, use the same exports as above and run

```sh
GUO_UOHD_CASE=controls-test GUO_ENGINE_ARGS="--fixed-fps 60" launchers/game/play.sh \
  --silent --window-size 2400x1800 --shot-after 45 --screenshot-name controls
```

Expect `[UOHD] Controls passed.` and a clean exit. The case clicks the camera
mode buttons, dial, snap, heading lock, Run and the four top-bar shortcuts.
It checks Space through Godot input, including repeat, focus loss, typing in
chat and aiming with a left click. A simulated server reply drives the jump
through its apex and landing. It checks anchor, seat and compass state and
parses the movement offer and ship packets, clicks Take the till, simulates
pilot confirmation, and checks the manual, mouse aim, release and fine walk
requests before transport. The interactive `controls` case omits the clicks.
Both use a fixture helm.
Use a live shard to verify other players see the emotes and to check the
responses to turning, taking the till, dropping anchor and renaming a ship.

For heading lock, keep the same exports and run

```sh
GUO_UOHD_CASE=heading-test GUO_ENGINE_ARGS="--fixed-fps 60" launchers/game/play.sh \
  --silent --window-size 2400x1800 --shot-after 138 --screenshot-name heading
```

Expect `[UOHD] Heading lock passed in all three views.` The test holds one
right-click through Classic, Isometric and Perspective. An off-center
press must leave the heading unchanged. The test drags 80 pixels right,
then 80 pixels left of the press (across the player), then back to the
original X. It checks easing and verifies that vertical movement leaves
the camera within 0.1° of the expected +26.6°, −26.6° and 0° offsets
for the last six frames of each view.

Run the same command with `GUO_UOHD_CASE=arrow-test` and `--shot-after 96`
to check Classic with heading lock at (1484, 1624, 20). The test presses
Right and then Left. Each tap must turn one fine direction and the camera
must ease from 90° to 112.5° and back. Down then sends a backward step,
moving six units south while facing north with yaw still at 90°. Expect
`[UOHD] Classic heading lock arrow turns and backpedal passed.`

### Camera rotation regression checks

Use the exports above and a 1200 × 900 **world viewport**. The launcher size
below assumes 2× display scaling. At 1× use `1200x900`. Verify the size in
the first `[UOHD] Perspective` log line.

```sh
out=$(mktemp -d)
for scene in orbit-tree street window-panes orbit-classic orbit-2to1; do
  GUO_UOHD_CASE="$scene" GUO_UOHD_ORBIT_OUT="$out/$scene" \
    GUO_ENGINE_ARGS="--fixed-fps 60" launchers/game/play.sh \
    --silent --window-size 2400x1800 || break
done
```

The Debug client saves each yaw in `orbit` as a numbered PNG and exits.
For adjacent angles less than 0.01° apart it fails if more than
`orbit_max_changed_pct` percent of pixels change by over eight levels in
any RGB channel. Larger turns reposition the camera between comparisons.
The optional `orbit_region` is [left, top, width, height] in world pixels.
`orbit-tree` isolates the trunk and foliage at (1475, 1618) seen from the
Britain street at 68°. The parallel cases cross the aligned diamond grid.
Use `helm-crew` without an orbit to check a stopped boat. Capture after frame
30. The same tillerman must be present before the first ship update, move
aside for the pilot, return on release and stay at the helm when updates
stop. Expect `[UOHD] Crew check passed.`

Use `helm-east` for the east-facing boat at full rudder. In the final orbit
frame check that the pilot grips the tiller, the torch is hidden, both pairs of
boots clear the deck and the raised platform is at the bow.

Without `GUO_UOHD_ORBIT_OUT` these scenes retain normal camera controls.

### Offline performance samples

Use the same data and shot exports, then run

```sh
GUO_UOHD_CASE=sail GUO_UOHD_PERF=180 GUO_ENGINE_ARGS="--disable-vsync" \
  launchers/game/play.sh --silent --window-size 2400x1800
```

The sailing case follows the helm through repeated turns and whole-tile
rebases. Compare with `street` and `crowd` at the same world viewport size.
Run one client at a time without fixed frame timing. The Debug probe requests
uncapped presentation, warms up for 60 process frames, samples 30–10000 frames
and exits. The log records wall-clock frame intervals, elapsed time inside
WorldView.Draw, draw count and main-thread managed allocation per process
frame. The display may still pace presentation. Draw time includes submission
but does not measure GPU execution.

`GUO_UOHD_SHOT` also accepts a ClassicUO offline list, for example
`scripts/shots/perspective.json` in UltimateOrchestration. Select a single
case by name with `GUO_UOHD_CASE`. The adapter reads player placement,
equipment, nearby items, mobiles, light, zoom, roof visibility, ship snapshots
room peeling (`room_peeling`) and the four 3D switches. It does not run
ClassicUO's assertions or NPC walks. A list with a top-level `window` uses one game pixel per
physical pixel and defaults omitted light levels to 26, as ShotRunner does.
Match `--window-size` to that field. Use the same `UO_CLIENT_DATA` directory
as the reference client, a fixed frame rate and no render-scale override.
Capture the crowd before travelling to the ship to keep all NPCs visible. Unset
`GUO_UOHD_SHOT` and `GUO_UOHD_CASE` before a normal login.

## Chairs and beds

Use the command above with a `rest-` case from `uohd_world.json` and the
installed character and furniture packs. Look for `[UOHD] Rest check passed`
in each run. The cases cover a chair, an inn static, passing a bed, the edge,
the foot, both axes, a four-poster, the pivot in dimetric view and a sleeper
in perspective. The lie cases exercise the input and packet handlers offline,
including a second double-click, an unsupported version and a server clear.
`rest-x-remote` applies the notification to a second character.

For `rest-cycle`, set `--shot-after 240` to let the animation play at normal
speed. Expect the reversal message after the player lies down and a standing
check after getting up. The other cases set `rest_progress` to sample a
repeatable pose between 0 and 1.
