# uohd_assets

Checks and builds the optional files of the UOHD 3D views (`docs/uohd_views.md`, ADR-0062). GUO ships none of them:
each is made from UO client data or belongs to someone else. The views work without any of them.

```
python tools/uohd_assets/run.py check               what is installed, is it usable, how to get the rest
python tools/uohd_assets/run.py check --json        the same for a script
python tools/uohd_assets/run.py build [--out DIR]   world models from your own install
python tools/uohd_assets/run.py sample --out DIR    a tiny pack of drawn bricks, with no game data
python tools/uohd_assets/test_uohd_assets.py        tests; no client data needed
```

Launcher: `launchers/pipeline/06_uohd_assets.bat` / `.sh`. Python 3.12 and its standard library only.

| Input | Folder under the shared one | Without it | Where it comes from |
|---|---|---|---|
| World models | `world_models/` | walls and props use the original art | `build`, from your own install |
| Characters | `models3d/` | original sprites | no public source |
| Footprints | `shapes/shapes.jsonl` | whole-tile collision | the UOHD shard; it must be the shard's own copy |
| Room data | `enclosures/<facet>/topology.uoma` | ClassicUO's roof rule | the UOHD project; it fits one exact set of map files |

The shared folder is `UOHD_ASSETS_DIRECTORY`, or `uohd` in the workspace (`UO_WORKSPACE_DIR`). The two model folders
can also be set with `UOHD_WORLD_MODELS_DIRECTORY` and `UOHD_MODELS_DIRECTORY`, or sit in the UO install as
`world_models` and `models3d`, where ClassicUO's UOHD build looks. `run.py` and the client's
`Render/Uohd/UohdAssets.cs` search in the same order; change them together.

## What `build` makes

UO paints a wall as a slanted strip along one edge of its tile. `walls.py` finds which edge from the foot of the art,
stands a plane there, and uses the art itself as the plane's texture. Paint above the height in tiledata is the wall's
top, so it becomes a level strip that tucks under a floor or roof. From UO's own angle the result is the original
picture. From any other angle neighbouring pieces meet in one straight wall, where the original art alone gives a
row of separate cards.

It covers walls, windows and doors. Posts, ornaments, furniture, plants and roofs keep the original art. The same
install gives the same bytes. `build` refuses to write inside the UO install or over a pack it did not make.

**The pack is your own UO data.** Do not commit, upload or share it.
