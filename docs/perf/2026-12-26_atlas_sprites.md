# Sending new sprites instead of whole atlas pages

Layer: L0 renderer seam with marked port deviations. The picture is meant to be
unchanged; every pixel of a page is the same as before.

## Problem

Upstream sends each packed rectangle to its texture. Godot's `ImageTexture` can
only replace a whole page, so GUO gathered a frame's sprites and sent every
changed page once. A page is 2048x2048, 16 MiB, whether one tile was new or a
thousand. An arrival changes up to four pages in one frame.

Pages of 1024 were tried before (`2026-10-24_atlas_1024_pages.md`): fewer bytes,
but more pages and texture switches, and no better worst frame.

## Change

`Render/TextureAtlas.Regions.cs`. A page of 1024 or more is a texture of the
rendering device, which can copy a rectangle from another texture:

1. A new sprite is written into the page in memory as before, and its pixels go
   on a sheet, 512 wide and as tall as needed.
2. At the flush the sheet is sent once for all atlases.
3. The graphics card copies each sprite from the sheet into its page, in the
   order they came.

The page in memory stays complete. If the graphics card refuses a copy, the whole
page is sent as before. `GUO_ATLAS_REGIONS=0` keeps Godot's pages, and so does any
renderer without a rendering device: OpenGL, web and headless.

`PageUploads` still counts every page that changed, whole or in part. The UI cache
relies on that to notice a gump that is painted in place, such as the minimap.

## Validation

`BatcherProbe.AtlasRegions.cs` reads the page back from the graphics card after
every kind of flush and compares it with the page in memory, byte for byte: one
tile, an arrival of 300 sprites, more sprites than fit on a sheet, sprites larger
than a piece of the sheet, a page that fills up, a region painted twice before one
flush, a refused copy, and an atlas disposed with sprites still waiting. It also
checks that clean flushes allocate nothing and that no page leaks.

In the client, ten places were visited in turn, four of them twice, with this and
every other change of its branch on and off, two runs each way. The two runs with
the changes on are identical in every pixel of all ten pictures. Between on and
off only the player's idle pose and the shard's messages differ, and they differ
between two runs without the changes as well.

## Measurement

Release exports, 1280x720, Vulkan, one lap of 19 teleports on a private shard,
everything else on the branch switched on in both.

| Run | Pages changed | MB sent | Other programs' share of the processor |
|---|---:|---:|---:|
| Whole pages | 35 | 560 | 89% |
| Whole pages | 33 | 528 | 83% |
| Sprites | 33 | 20 | 95% |
| Sprites | 33 | 20 | 70% |

One call on an RTX 4090, measured alone: a whole page 3.0 ms, one 128x128 rectangle
0.05 ms, 100 copies from one 1024x512 sheet 0.24 ms. Frame times of the runs are not
given: the machine was too busy to compare them.
