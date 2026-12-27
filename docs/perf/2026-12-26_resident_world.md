# Resident world: recolour in place, and room at login

Layer: L0 renderer seam with marked port deviations. The picture is meant to be
unchanged.

The Depth World keeps the land and statics of each chunk on the graphics card
(ADR-0044). A warm standing frame packs and sends nothing. Two cases did more than
they had to.

## Walking packed the same quads in every frame

When the view moves, the walk of a chunk sets every fade back to opaque and then
writes it again. Both count as a change of the layer, so the resident copy packed
the whole layer and sent it, with new groups and a new merged list. A fade steps
every 20 ms and new tiles at the edge of the view are always fading in, so this
happened in nearly every frame of a walk, mostly for colours that had not changed.

`MeshLayer.GeometryStamp` already separates colours from everything else. A layer
whose geometry is unchanged now keeps its groups (`DepthWorldResident.Recolour`).
Each quad's colour is compared with the one it was packed with, and only quads that
differ are changed and sent.

`GUO_DW_RECOLOUR=0` packs the layer again, as before. `GUO_DW_RECOLOUR_VERIFY=1`
compares every quad of a recoloured layer with a freshly packed one, in the client.

## Growing sent everything again

The quad array and its buffer started at 16384 quads (3 MB) and doubled as the
player travelled. Each step copied every quad and sent all of them again, in the
frame of an arrival. The map warm-up now reserves four views at login, at most
131072 quads or 27 MB. That is what stays resident at 60 frames a second, because a
layer is kept for 600 frames after it was last drawn. The buffers follow the
arrays, so both grow in the same frame, and a grown index buffer no longer sends
the quads again. `GUO_MAP_WARMUP=0` or `GUO_MAP_RECYCLE=0` leaves this out too.

## Validation

`BatcherProbe.ResidentRecolour.cs` compares the resident copy with that of a world
which packs the same layer for the first time: fades that move, stand still and
end, new hues, moved geometry, a pooled layer with as many quads as before, and 600
random changes, for land and for statics. A fade sends its own quads only, one that
stands still sends nothing, and 300 walked frames allocate nothing.

`GUO_DW_RECOLOUR_VERIFY=1` packs every recoloured layer as well, in the client, and
compares. 3.2 million quads on a tour of 20 teleports and 5.4 million on the walk below
were equal.

## Measurement

Release export, 1280x720, Vulkan, a private shard: standing at the bank, then running
for ten seconds on the road and across a field, two runs each. Other programs used 57
to 95% of the processor, so the times are rough; the counts do not depend on it.

| Running on the road | Median frame ms | Garbage KB per frame | Sent KB per frame | Quads packed per frame |
|---|---:|---:|---:|---:|
| Every change of the branch off | 0.755, 0.682 | 8.4, 7.6 | 98, 97 | 448, 444 |
| Only `GUO_DW_RECOLOUR=0` | 0.674, 0.656 | 6.5, 6.3 | 98, 100 | 449, 460 |
| Everything on | 0.627, 0.620 | 4.4, 4.0 | 1.5, 1.3 | 0.7, 0.6 |

Across the field, where fewer tiles come into view, 10 KB per frame became 0.3 KB.
