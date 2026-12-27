# mapgen_districts: GUO's older towns

**`build` no longer works.** It put towns on maps of the old map generator, which `tools/mapgen` replaced on
2026-12-24. The new map maker will place its own towns; this folder goes when it does. `town` still makes one town.

The towns are GUO's own (`town.py`): streets, lots and
houses built by rule from `tools/multi`'s house generator and its committed styles. Every town is
deterministic from a preset and a seed, needs no client data to plan or build, and ships with the
repository.

```
python tools\mapgen_districts\run.py town  --out build\mapgen_districts\look --preset market_town --seed 1
python tools\mapgen_districts\run.py stage --out build\mapgen_districts\NAME
python tools\mapgen_districts\run.py prove --out build\mapgen_districts\NAME
python tools\mapgen_districts\test_town.py
python tools\mapgen_districts\test_compose.py
```

## GUO towns (`town.py`, `towns.json`)

A town is a 72x72 district:

- **Streets.** A main cross through the middle with a paved plaza where it meets, a street along the
  south edge, and up to two side streets the seed keeps. All are three cells wide, in MapGen's own
  cobblestone; the rest is its grass.
- **Lots.** The rows above each street (or the plaza) are a band. A band is cut into lots across x,
  with a one-cell alley between them.
- **Houses.** Each lot gets one house from `tools/multi/kit.py` (`house`): style, shape (rect, L, T,
  U), width, depth, storeys, roof, rooms, yard and balcony come from the preset's weights and the
  seed. The house faces south, its front step on the street. A house that does not fit, or does not
  validate, is retried smaller and plainer; a lot where none fits stays a green. A lot the plaza bites
  gets a short paved path from the front down to the street.
- **One multi per house**, so every part stays inside the shard's multi limits, and no two parts
  overlap.
- **The tour** starts at the crossing and walks the streets to each house, in through the front,
  up every stair and back out (`fort.walk_tour` adds the stair stops). With the install there, the
  offline walk (`tools/multi/walkcheck.py`) checks it before any shard run.

`towns.json` (`guo.mapgen.towns/1`) holds the presets: `hamlet`, `market_town`, `sandstone_village`,
`stone_borough`. `plan.json` (`guo.mapgen.town/1`) is one town fully spelled out. Both are in
`docs/data_formats.md` §26.

## One town into a world project

`python tools\world\run.py import --town DIR --at X,Y` lays a town built with `town` on a world
project's map as ordinary edits (its blocks, its houses as statics, a pin), so the editor shows it with
no shard. See `tools/world/README.md`.

## Imported districts (optional)

`--district DIR` lays built `tools/layout_import` districts instead of GUO towns. Those are built
from the user's own copies of other games' data at runtime; their folders and everything made from
them stay in ignored `build/` folders and are never committed or published (read
`tools/layout_import/README.md` first).

The data contract is in `docs/data_formats.md` §26: `pois.json`, the town presets and plans, and the
`built/` folder.
