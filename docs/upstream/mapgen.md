# Map maker: where it comes from

| Part | Origin | Terms |
|---|---|---|
| `tools/mapgen/MapGen`, `cli`, `MapGen.Tests` | The owner's MapGen project, first written beside a fork of CentrED# | The owner's own |
| `MapGen/Compat/RectU16.cs`, the foam pieces in `uo-tiles.json` | CentrED# (kaczy93) | MIT, `tools/mapgen/LICENSE.CentrEDSharp` |
| `MapGen/uo-tiles.json` | GUO's own table: which tiles draw which ground, edge, plant and bridge | GUO's own; tile numbers only, no art |
| `tools/mapgen/worldgen` | The owner's world generator | The owner's own |
| `tools/buildings` | The owner's building generator, with its fence layer and its tables of which roof, fence and two-tile pieces join | The owner's own; tile numbers only, no art. The roof and fence tables are counts over stock client data |
| The way `worldgen/land` builds land on a mesh of regions, with rain and rivers | Follows Red Blob Games' mapgen4 (Apache 2.0), written anew in Python; no code copied | Credit kept in `worldgen/land/__init__.py` |

Nothing measured or copied from a client's map, and no other map tool's tables, is in this folder. Earlier versions
had importers for such tables, presets tuned to an existing map, and a noise-based generator. They were removed when
this generator replaced it.
