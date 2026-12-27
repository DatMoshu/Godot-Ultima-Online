# uohd_assets

Checks the optional files of the UOHD 3D views (`docs/uohd_views.md`, ADR-0062). GUO ships none of them:
each is made from UO client data or belongs to someone else. The views work without any of them.

```
python tools/uohd_assets/run.py check               what is installed, is it usable, how to get the rest
python tools/uohd_assets/run.py check --json        the same for a script
python tools/uohd_assets/run.py sample --out DIR    a tiny pack of drawn bricks, with no game data
python tools/uohd_assets/test_uohd_assets.py        tests; no client data needed
```

Launcher: `launchers/pipeline/06_uohd_assets.bat` / `.sh`. Python 3.12 and its standard library only.

| Input | Folder under the shared one | Without it | Where it comes from |
|---|---|---|---|
| World models | `world_models/` | buildings are shaped from the original art, other props are pictures | your own, or somebody else's |
| Characters | `models3d/` | original sprites | no public source |
| Footprints | `shapes/shapes.jsonl` | whole-tile collision | the UOHD shard; it must be the shard's own copy |
| Room data | `enclosures/<facet>/topology.uoma` | ClassicUO's roof rule | the UOHD project; it fits one exact set of map files |

The shared folder is `UOHD_ASSETS_DIRECTORY`, or `uohd` in the workspace (`UO_WORKSPACE_DIR`). The two model folders
can also be set with `UOHD_WORLD_MODELS_DIRECTORY` and `UOHD_MODELS_DIRECTORY`, or sit in the UO install as
`world_models` and `models3d`, where ClassicUO's UOHD build looks. `run.py` and the client's
`Render/Uohd/UohdAssets.cs` search in the same order; change them together.

## No build step for walls

The client shapes walls, roofs, stairs and tables from the player's own art while it runs (`ArtShapes.cs`). An installed
pack wins over those shapes, so a pack belongs here only when its models are better. `walls.py` stands a drawn strip on a
tile's edge; only `sample` uses it, and `sample` refuses to write over a pack it did not make.
