# Reusing the land and statics of evicted chunks

Layer: L0 backend optimization with marked port deviations. Rendering, picking
and packet handling are meant to be unchanged. Adapted from ModernUO Client's
`MapObjectRecycler` and `MapWarmup` (BSD 2-Clause, see
`docs/upstream/LICENSE-ModernUO-Client-BSD-2`).

## Problem

A chunk load makes 64 land objects and one object per static. They all stay
alive for as long as the chunk does, so the next collection copies them, and
that pause falls into a frame in which the player is travelling. Neither fewer
nor smaller allocations help much: what costs time is how many bytes survive.

## Change

- `Game/Map/MapObjectRecycler.cs`: when a chunk is evicted its own land and
  statics are kept, reset to what their constructor leaves, and used by a later
  chunk load. An object waits for one second and two drawn frames first.
- `Game/Scenes/GameScene.MapWarmup.cs`: the pools start empty, so the first
  arrivals would still allocate. Once per login, while the first world frame is
  built and not shown yet, the pools are filled for two views, and two small
  collections move everything the login allocated to the oldest generation.

| Switch | Effect |
|---|---|
| `GUO_MAP_RECYCLE=0` | No recycler and no warm-up. Chunks load as before |
| `GUO_MAP_WARMUP=0` | No warm-up. `=fill` fills the pools without collecting |
| `GUO_MAP_RECYCLE=hold` | Retires but never reuses, to find what still holds a retired object |
| `GUO_MAP_RECYCLE_CHECK=1` | Compares every reused object with a new one, field by field, and sweeps the tile and draw lists |

## What keeps a reused object from being the wrong tile

GUO keeps land and statics in more places than ModernUO Client does, so more
rules are needed than were ported:

1. Only what a chunk load made, still alive and still in that chunk's own tile
   list, is reused. GUO keeps upstream's behaviour that evicting one chunk can
   destroy land of a neighbour whose anchor walked away; that object is let go.
2. The waiting time counts drawn frames as well, because lists rebuilt on each
   draw are only safe while the game draws (a minimised window does not).
3. What keeps an object for longer remembers which use of it it kept
   (`MapObjectRef`): splat replacements, the inspector and the splat placer.
4. The selection and the held mouse button are cleared when an object retires.
5. `Chunk.CoverMembershipVersion` only ever goes up, also for a pooled chunk.
   `CoverCandidates` depends on that.

## Validation

- `BatcherProbe.MapRecycler.cs` makes every field of both classes different and
  requires a new object's value back. Leaving out any one field must be noticed.
  It also covers the waiting time, clock wrap, refusals, the walked-away anchor,
  the warm-up and the off switch.
- In a real client on a private shard, one lap of ten teleports with every check
  on: 86,678 reused objects compared, no difference. On a lap of 20 teleports with
  the whole branch: 105,637, no difference.
- `hold` on a lap of 28 teleports: 80,008 objects retired. Reading the live
  client's memory found nothing reachable that still pointed at one of them.
- Ten places visited in turn, four of them twice so that they are built from
  reused objects, two runs each way: the world is identical in every pixel. What
  differs between any two runs is the shard's own messages, falling rain and the
  frame of the player's idle animation.

## Measurement

Release exports, 1280x720, Vulkan, one lap of 19 teleports on a private shard,
collections read from the runtime's own events, two runs each in turn. The lap needs
about 112,000 map objects; with the recycler 15,144 of them are made new.

| Run | Collections | of them generation 2 | Copied MB | Pauses together ms | Longest pause ms | Pauses of 10 ms or more |
|---|---:|---:|---:|---:|---:|---:|
| Every change of the branch off | 6, 6 | 1, 1 | 69.0, 64.2 | 94.7, 97.4 | 20.7, 23.7 | 5, 5 |
| Only `GUO_MAP_RECYCLE=0` | 5, 5 | 1, 1 | 60.3, 58.6 | 44.6, 45.5 | 18.3, 18.3 | 2, 2 |
| Everything on | 3, 2 | 0, 0 | 4.8, 4.4 | 8.5, 6.8 | 3.6, 4.0 | 0, 0 |

Other programs used 59 to 93% of the processor. The bytes copied do not depend on
that, the pauses do a little. One earlier lap with everything on still had a
generation 2 collection, with 5.0 MB copied.

One lap in seven with everything on had a pause of 12 ms. The warm-up collects twice, so
that its pools reach the oldest generation at login. In that lap 19 MB were still one
generation short, and the next collection moved them. It can happen once a session.

The collector runs less often on a processor with a large cache: it waits for 64 MB
of new memory on this machine. Limited to 16 MB, as with a 20 MB cache, it copied 18.5
and 20.0 MB on a lap instead of 47.9. There the recycler without its warm-up did not
clearly shorten a lap (31.0 and 35.2 MB): the pools are empty at first, so the first
arrivals still allocate. The warm-up takes 29 to 51 ms, once, inside the first world
frame, which is long anyway.
