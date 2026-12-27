# tools/buildings: town buildings

Inns, shops, guild halls, a bank, a chapel, a keep, row houses and market halls, built from a short spec and the
stock tiles of your own UO client. Nothing is drawn or added: every piece is a tile the client already has, and
the install is only read.

You need Python with `numpy` and `Pillow`, and `UO_CLIENT_DATA` set to your Ultima Online folder
(`launchers/_shared/config.local.bat`, or the environment).

```
python tools\buildings\run.py list                                   the 58 specs
python tools\buildings\run.py build tavern --out build\buildings      all four facings
python tools\buildings\run.py sheet --out build\buildings             one picture of every spec
python tools\buildings\run.py put tavern --project DIR --at 1600,1600 [--level]
python tools\buildings\run.py parts                                   every word a spec may use
launchers\world\buildings.bat ...                                     the same
```

## What `build` writes

One folder per facing, `OUT\<spec>\<S|E|N|W>\`, and `OUT\<spec>\build.json` with what passed.

| File | What |
|---|---|
| `piece.json` | A fixed map piece: every static, the ground tiles of its apron and paths, its doors, and whether it fits a multi (and why not) |
| `doors.cfg` | The doors as a ModernUO decoration file, in the piece's own cells. A door is never a static: door art blocks and cannot open |
| `picture.png` | An isometric picture from your art. GUO in game is the proof |
| `multi\` | `components.json` and `multi.json`, when the building fits one |

The formats are in [data_formats.md](../../docs/data_formats.md), section 62.

## Put one on a map

`put` writes the piece into a World project (the editor's map edits) with its north-west corner at `--at`. The
map's own statics under it are removed. The ground must be level; `--level` sets it to the height at the front
door. Then export and check the project, and open it in the editor:

```
python tools\world\run.py export --project DIR
python tools\world\run.py verify --project DIR
```

`put` also writes `DIR\doors\<spec>_<map>_<x>_<y>.cfg` with the doors at their map cells, for the shard.

## Use one as a multi

```
python tools\multi\run.py write tavern_S --built build\buildings\tavern\S\multi --stage STAGE
```

A multi is one object of at most 4,676 pieces that reaches at most 17 cells from its centre, so `keep`, `stables`,
`terrace` and `warehouse_row` are map pieces only. A row of open market stalls (`"kind": "stalls"`) has no door and
is no multi either. A multi carries no ground tiles, so an apron or a yard path stays behind.

## Write your own

A spec is a JSON file; give its path where a name goes. Start from one in `specs\`.

```json
{"format": "guo.buildings/1", "kind": "tavern", "name": "my_tavern", "seed": 7, "size": [18, 12], "storeys": 2,
 "walls": "plaster", "trim": "timber", "roof": {"style": "gable", "material": "slate"}, "sign": {"kind": "tavern"}}
```

`size` is the box the footprint covers, facing south; turned east or west, width and depth swap. Front steps, the
sign and street things may stand up to two cells outside it. `area_theme` (`britain`, `minoc`, `moonglow`,
`trinsic`, `vesper`, `yew`) picks materials and furnishings. The same spec and seed always give the same bytes.
A spec the generator cannot build is refused in one sentence.

## The pieces

| File | What |
|---|---|
| `run.py` | The command line |
| `buildgen\programs.py`, `shapes.py` | A spec becomes a floor plan facing south |
| `buildgen\turn.py` | The plan turned to its facing |
| `buildgen\kit.py` | The structure, built and checked by [tools/multi](../multi/README.md) |
| `buildgen\roofgen.py`, `furnish.py`, `exterior.py`, `facade.py` | Roofs, rooms, chimneys, signs and yards |
| `buildgen\terrace.py`, `market.py` | Row houses and rows of stalls |
| `buildgen\probes.py` | The checks every build must pass: doors and floors reachable, stairs clear, rooms furnished, nothing clipped |
| `buildgen\output.py`, `put.py`, `pictures.py` | The files, the World project, the pictures |
| `buildgen\data\`, `roof_rules.json`, `upper_rooms.json` | Tile numbers and room plans. No art |

## Tests

`python -m pytest tools/buildings`. The tests that build need the client data and are skipped without it.
