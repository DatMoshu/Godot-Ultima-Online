# ADR-0062. UOHD world geometry in the Godot client

## Status

Experimental L1. Accepted by the owner, 2026-12-25, as an option that is off by default.
Before any of it merges, the licences of the code it came from have to be settled, and it
has to be split to fit the project's pull request size. Whether `GUO_UOHD_FILTER=smooth`
stays is still open.

The UOHD workspace requested the three ClassicUO views,
world tiles, props, skeletal mobiles and lighting. This exception to ADR-0001 applies only to
a process explicitly launched with `GUO_UOHD_WORLD=1` and a character using
a 3D view. Original remains the default.

## What an ordinary player gets

Nothing new. Without the launch setting the renderer, the options and the keys are ClassicUO's. A shard counts as
UOHD only after it makes the offer (data_formats section 46). Every other connection runs ClassicUO's own walk
(`Pathfinder.cs`), packet handlers and input, and the UOHD code sits behind one marked seam in each of them, in
`Pathfinder.Uohd.cs`, `PacketHandlers.Uohd.cs` and `GameScene.Uohd.cs`. On a UOHD shard, sub-tile walking and the
jump key start off. The offline cases `ordinary` and `walk-*` check this.

## Optional files

GUO ships no file made from UO client data and none whose owner has not licensed it. World models, characters,
footprints, room data and panel images are read from folders the player owns (`Render/Uohd/UohdAssets.cs`). Each one
is optional, has a stated fallback, and is named in the log and on the options page when it is missing or unusable.
`tools/uohd_assets` checks them and builds a world pack of straight walls from the player's own art.

An installed look never changes movement: the pack's collision models count only with `GUO_UOHD_MODEL_COLLISION=1`.
Files from outside are read on workers where they are large, and their sizes are checked before anything is decoded.

## Decision

Keep the current game scene, map, movement, profile, interface and world
render target. For a 3D frame, use a private Godot world and a camera
following the interpolated player. The ordinary canvas rectangle displays
the resulting texture. Leave the classic light target transparent to avoid
applying darkness twice. Release the viewport and its resources on return to
Original, wide overview or logout.

The camera needs tiles outside the classic diagonal screen bounds. Walk a
bounded set of live map chunks and use the scene's roof and height cutoffs.
Reuse indexed geometry by chunk and atlas until its inputs change, and
upright sprites until the heading or a chunk changes. The
GPU depth test and CPU picking ray use the same triangles and texture
coverage. This replaces the painter depth key only inside this pass.
The existing mobile draw code supplies movement, action and hue overrides. Mouse
movement intersects the player's horizontal plane and keyboard movement
uses the nearest of eight camera headings.

One tile is 22 fine cells. Height scale is 4 / (22 sqrt(2)) tiles per UO Z.
For parallel cameras use pitch atan(1) or atan(0.5) and scale the depth
and height axes by sec(pitch) so the parallel steps are (22,22) and
(22,11) with four vertical pixels per Z at unit zoom. Perspective starts
at 45 degrees yaw, 35 degrees pitch, 30 degrees vertical FOV and a view
height of 24.853 / 1.25 tiles at the target.

Packed pages use the low atlas at native parallel zoom when available.
Sample the original art nearest-neighbour, as everywhere in GUO: at full
size on the aligned grid and at the nearest mip level elsewhere. Ground
textures are the player's own texels, not the reconstruction below.
`GUO_UOHD_FILTER=smooth` selects the UOHD project's look instead, which
filters in display space, divides the filtered colour by its coverage and
discards samples below half coverage. It also redraws ground textures at four
times the detail, with rounded edges and added grain. It is off until the
project owner approves filtered art. Use the page's sidedness flag for
both rendering and ray tests. The CPU picker samples the base alpha mask,
so a minified edge can still differ by a pixel.

## Item placement and range

The shared rules in `UltimateProtocol/shared/worldmodels/art/ArtPlacement.cs`
classify flat art by base graphic and tile data. `HangingArt.cs` detects the
mounting edge from the slope of the opaque pixels. Invert the classic
projection onto that wall or the supporting surface before batching the
quad. Include nearby walls and tables in cache invalidation. Ordinary
upright sprites still face the camera.

On a UOHD connection, keep ground items through 32 tiles and light sources
through 38, even with a shorter mobile range. Otherwise walking back into
the room can leave the furniture missing until the next server resend.
Legacy connections keep their negotiated range.

## Roofs and gables

All three model views use the pitch corrections and gable meshes from
`UltimateProtocol/shared/worldmodels/roofs`. Classic draws roof tiles at
their authored horizontal positions. Dimetric and perspective also apply
the assembly's horizontal offset to centre eaves and tower caps.
Load the visible chunks before looking up adjacent roof pieces. A change
to the nearby structural tiles or the scene height cutoff invalidates the
affected batches. The same mesh supplies drawing, picking and shadows.
The original sprite view keeps the authored positions. Hiding roofs suppresses fills.
With the launch gate active, room-aware roof peeling is an opt-in profile
setting under UOHD and Terrain & Statics. Both controls stage the same
value. The shared policy in `UltimateProtocol/shared/occlusion` publishes
the local ceiling and object exceptions for the player's storey. Use this
snapshot for the original renderer and all three UOHD projections, including
selection, lights and gable support. Perspective limits the underground
cut to the excavation. Retain the normal height cut while disabled or
waiting for a verified map. The physical collision map is unchanged.

Load packed topology from the installed map repair when present, otherwise
from the player's room data folder. Check the geometry contract against the
actual UO data and installed footprints before using the archive. Only negotiated
UOHD connections subscribe to live room updates. Clear the policy on map
changes, disconnect and opt-out.

## Skeletal mobiles

Use the workspace ClassicUO glTF reader and CPU skinning math with SharpGLTF.Core.
Retain the rig, morph tracks, inverse binds, palette lighting and outfit rules
in managed code. Rasterize the posed triangles into an actor-local grid
anchored at the feet. Resolve each visible pixel to a constant-colour quad
with its own depth. Godot applies scene lighting, shadows and the world
depth test. Construct the quads relative to the camera target so map
coordinates do not round their shared edges apart. Picking uses the same
local origin and pixel quads. UV seams in the optional
body paint atlas split render vertices without changing rig indices.

Project standing characters with the rig's calibrated elevation and pixel
placement. Use 30 degrees for dimetric. Perspective scales the figure at
the foot anchor. Apply the inverse map stretch and retain depth along
each camera ray. Seated poses stay in physical space for chair and wheel
contact. Evaluate the rig light in camera space, resolve ordinary tints
to RGB555 and keep painted skin at full precision. The day and night
cycle and nearby lamps still modulate this result.

Compute garment overlap in a common idle pose and reuse it while the rig
animates. Explicit masks preserve authored openings. Apply fitted sleeves,
trouser cuffs, torso panels and the cloak in dependency order. Test each
garment against the mount and the body at sample resolution with its own
anatomical allowance and authored body mask. Preserve the front depth of
each surviving pixel when combining equipment.

Use ClassicUO's 8×8 samples per native pixel, or 4×4 for large creatures.
The Gaussian and box filter includes neighbouring samples for coverage.
Only samples inside the pixel supply the tint and depth. The world shader
uses coverage to darken edges before hue lookup. The fractional part of
UV2.y carries coverage divided by four. The nearest visible triangle
supplies the texture coordinates, which can differ from filtering the
textured colour of every sample in ClassicUO. Cache the latest resolved
stationary pose for up to 64 actors. Reproject it at the current zoom
and distance each frame. Seats, deck motion, strides and jumps bypass
the cache. The Original renderer and sprite fallbacks skip this path.

Body 400 and 401 use their own fits. Creature aliases can also specify
equipment and paint. Resolve the complete outfit and mount before submitting
geometry. Missing assets or an unsupported pose keep the existing sprite path
for the entire character. The model switch is independent of the tile pack.
The world view owns texture and pose buffers. Leaving it clears the model cache.

The actor faces the server's fine heading. The model's positive Z axis faces
the camera at heading 6 and default yaw. Ground travel advances locomotion
using the measured or authored stride. Other ordinary actions use the client's
animation index. Special emotes use the shard's announcement and a local clock.

Sample seated clip 25 on the body and attached rigs. Use the broadest
upward surfaces to identify the seat height before draping the outfit.
Chair support samples
anchor the pelvis, leg IK plants the feet and the equipment pass fits the
layers from the inside out. A ship track supplies one transform for hull,
pilot, relief crew, equipment and the camera target. Only role 15 faces turn
with the tiller. For standard tracked boats the renderer maps the four
cardinal multis to one rotated north hull. It keeps the server tile owners
for picking and the original tiller position for the camera and seats.
Pilots grip the handle with both hands. Their held items remain equipped
and resume drawing when they stand. The relief crew picks its helm.

## Player controls

The dedicated UOHD page owns movement preferences, world view, tile, prop and
mobile switches, lighting and heading lock. Only the existing movement settings
remain visible without the launch gate. The player camera pad edits live
view state and preserves the relative yaw while heading lock is enabled.
Classic, 2:1 isometric and Perspective use the camera controls from
`UltimateProtocol/shared/camera`. Run heading lock in the scene update after
movement input so the renderer sees the eased yaw. On foot, take speed from
the press distance and turn relative to the player's initial heading by
0.35° per horizontal pixel beyond a four-pixel dead zone. Keep the full
angle for the camera and apply 1.5° of hysteresis at walk packet sector
boundaries. At the helm, project the cursor using the yaw at press time.
When relative arrows are enabled, use player-relative turns in Perspective
and in both parallel views with heading lock active. Down reverses the
predicted displacement only when the shard advertises backpedaling.
Keep facing unchanged in the walk queue and camera. Helm input always
uses the ship's independent thrust and rudder commands. Walk macros keep
their own directions. Character art settings do not select input behavior.
Original releases the lock with the 3D view. The Godot adapter retains its
80° pitch limit, touch coordinates and viewport zoom.
Alt shortcuts yield to text entry and existing macros. The emote and helm
gumps use the game's own action and ship channels. After a shard dance
announcement, the mobile update drives any travel through the existing
collision checks, request queue and acknowledgements. The renderer only
samples the resulting pose. Ordinary walking cancels dance playback.

On UOHD shards, with **Space jumps** on, release Space to jump or hold Space and left-click a tile
to aim. Text entry and configured Space macros take priority. GUO waits for
pending walks to settle before requesting a jump. Only a server jump packet
starts the shared trajectory. During flight the camera follows ground height
and the character rises above it.

## Scope and checks

The views take their brightness from the shard's light packets, by the same
rule as the original view, so night sight and dungeons work. The dawn and dusk
option replaces that with world time. It is off by default because an ordinary
shard sends no such clock: the client would guess one from the PC's.

With the dawn and dusk option enabled, sample the shared world clock once
per frame, rounding down to whole game minutes. Both clients use
`UltimateProtocol/shared/celestial/CelestialCycle.cs` to evaluate the
local sun, facet moons and sky colours. A single directional shadow map
follows the sun by day and the strongest visible moon at night. Use the
stretched direction for shadow casting and map-space normals for shading.
The direction and colour occupy the final row of the light texture,
independent of the local light budget.

The perspective dome follows the camera outside the stretched scene.
Its horizon uses the gathered land bounds. At shallow pitches the view
loads up to 48 extra tiles ahead. Cloud and moon images are optional
files. Without them the sky keeps the gradient, stars, sun and shaded moon discs.

The world shader applies ambient light to display colours. The nearest
24 local lights use the original light.mul shapes and colour ramps.
Godot shadow maps handle occlusion. Each omni light's energy identifies
its row in a shared texture of positions, atlas bounds and intensities.
The shader undoes the camera stretch before measuring light falloff.
Limit flames to the space below
the next floor and use the source's colour to distinguish lit glass from
its post. Carried lights ignore actor shadows so a torch inside the carrier's
mesh still lights the ground. Terrain uses padded mipmapped cells, with
one material across level and sloping tiles. Models prefer full BC1 pages
with authored mipmaps. A page with cutouts also carries a compressed
black-and-white coverage texture because some backends decode BC1 as RGB.
Unsupported characters use point-sampled sprites.
In perspective the sprite and its pick plane follow camera pitch together.
Custom join repairs, animated mesh sequences,
weather, water effects and lying on beds remain outside this pass.
There is no claim of identical output, mobile export support or performance
parity. Use the [offline scenario](../../tools/scenarios/client/uohd_world.md)
for projection, movement, picking, light and recovery checks.
