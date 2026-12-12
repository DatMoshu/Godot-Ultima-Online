# ADR-0057: Boat presentation seam (BoatMovingManager port deviation)

## Status

Proposed, 2026-12-06 (tasks #3439, #3550). It records a deviation
that is already on main (12409fd3, e7033670, 8881423d) and needs a project maintainer's decision to stand.

## Context

`Game/Managers/BoatMovingManager.cs` is a ported ClassicUO file (upstream ee79d7ebc, 441 lines). It interpolates a
moving hull and its deck occupants between the server's 0xF6 boat steps when the player turns on smooth boat
movement (`Profile.UseSmoothBoatMovement`, default off). GUO's file (334 lines) now replaces most of upstream's
body, under one `PORT DEVIATION (GUO)` marker at the class header, plus one marked hunk in `PacketHandlers`
(`UpdateGameObject` calls `ClearPacketSteps`). No ADR covered it.

Upstream has these defects. All were found by reading upstream; 4 and 5 are also seen in GUO captures:

1. **One global packet clock.** Every `AddStep` for any hull and the player's own `MoveRequest` write the same
   `_timePacket`, and a step's duration is measured from it. With two hulls in view, or after a move request, a
   hull's steps shorten or stretch: the hull stutters or jumps.
2. **Members belong to the hull, not the step.** One member list per hull is cleared and refilled for the newest
   packet, but applied when the oldest queued step commits. With queued steps (up to six), the oldest step's
   tile is combined with the newest packet's deck offsets, and riders land on wrong tiles, most visibly across a
   quarter turn.
3. **`FacingDir` is never assigned.** A turn cannot be tied to its member snapshot, and drift (moving sideways
   to the facing) is computed but unused.
4. **The hull displacement is written into each member's walk `Offset`** every frame and zeroed at each commit.
   A rider walking on a moving deck loses its stride: foot slip, frozen or popping walk frames, and a one-tile
   jump at each hull step.
5. **The offset is draw-only.** Depth, picking and the camera keep the committed tile, so the moving hull sorts
   against water and riders at its old tile (riders and fittings flicker under and over the deck), clicks hit
   the old tile, and the camera lags the hull by up to a tile.
6. A `Console.WriteLine` on every step.

## Decision

Keep GUO's version of the manager as a **presentation seam**, reached only when smooth boat movement is on.

- **Per-hull clock.** Each hull's track keeps its own last-packet and start times. `MoveRequest` only sends.
- **Step-owned member snapshots.** Each queued step owns the member positions from its own packet; a commit
  applies that step's members.
- **Facing per step.** The step's `FacingDir` is stored; the pose and the member snapshot switch together at the
  pivot when the hull art changes.
- **Separate channels.** The hull displacement goes to `GameObject.BoatPresentationPixels` (via
  `SetBoatPresentation`), which shifts `RealScreenPosition`. A mobile's own walk `Offset` is left alone; a
  commit zeroes `Offset` only for entities that are not mobiles mid-step.
- **Presented position everywhere.** `EvaluatePresentationFrame` runs once per frame before gathering and
  picking. The pixel shift feeds picking, a depth bias feeds `View` depth (front tile on each axis, as the
  original moving sprite sorts), and the player's presented pixels feed the camera centre.
- **Adapter seam.** `RecordPresentationPose`, `ClearPacketSteps`, `TryGetPresentationPose` and
  `TryGetPresentationMember` let a shard that moves hulls by committed tile updates instead of 0xF6 publish one
  interpolated pose per hull through the same path.
- The per-step console line is removed.

**Unchanged from upstream:** the velocity table (speed 2 = 1000 ms, 4 = 250 ms, above 4 = speed x 10, else
500 ms), the move-request packet, the 0xF6 parse and the handlers' calls and order (one call added: when an
authoritative multi update changes the hull's graphic or tile, `UpdateGameObject` calls `ClearPacketSteps`, which
drops the pending, uncommitted 0xF6 queue and keeps adapter-committed tracks), the five-step queue cap, same-tile direction changes
committing at once, and commit side effects (`UpdateScreenPosition`, `AddToTile`, multi `Generate`).

**Default off is Classic.** With `UseSmoothBoatMovement` false (the default) the 0xF6 handler calls only
`ClearSteps` and `SetInWorldTile`, as upstream, and no track or displacement exists. Hull and passengers snap
whole tiles together, as ClassicUO does.

### Intended differences from ClassicUO with smoothing on

- A rider keeps its own walk stride on a moving deck.
- The camera follows the presented hull.
- Picking and depth use the presented position.

## Consumers

| Consumer | Build |
|---|---|
| `GameScene` (`Update`, `EvaluatePresentationFrame` before gathering and picking) | all |
| `GameObject.SetBoatPresentation`, `View` depth bias, camera centre in `GameSceneDrawingSorting`, picking via `RealScreenPosition` | all |
| Packet handlers, `World`, `Item` (feed and clear tracks); input (`MoveRequest`) | all |
| `Labs/HarborWater/HullPose` (`TryGetPresentationPose`, harbour swell) | GUO_LABS only |
| `Automation/BoatFrameTrace` and the MCP `guo_boat_trace` | DEBUG only |

Water ripples and wakes (`Render/Water/WaterRipples`) read each hull's world cell, not this manager. ADR-0037
section 5 is corrected accordingly.

## Evidence

- **Default-off parity:** every integration batch passes strict Classic parity at Britain docks and Trinsic bay
  (no moving hull); the Classic control run shows hull and passenger snapping whole tiles together with smoothing
  off.
- **Smoothing on, against stock ClassicUO on the same stock ModernUO voyage:** two fixed observers agreed on hull
  heading and rider placement at anchor, after a quarter turn and at the final stop; 99 supported idle draws at
  0.00 px.
  Per-draw parity during the turn and walk is not established (the two clients interpolate at different
  instants), and the stock binary's exact source revision was not recorded.
- **Fixed-observer gate (#3430, #3431):** the frame gate's supported idle frames sit at 0.00 px; an injected 2 px slip and an injected walk both fail
  the gate. LargeBoat on the Depth World keeps its deck intact in 163 of 163 frames (batch 8881423d).
- The capture runs behind these numbers are kept in the private evidence store.

## Consequences

- An upstream merge of `BoatMovingManager.cs` is a manual reconcile of the whole file, not a line merge. The
  wire, handler order and velocity table above are the parts to keep in step with upstream.
- Per-draw parity with ClassicUO while moving is not a goal: upstream's interpolation has the defects above.
- The upstream defects are noted here, not reported as GUO bugs; whether to offer the fixes upstream is a
  separate decision.
