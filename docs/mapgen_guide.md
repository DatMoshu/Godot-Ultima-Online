# Make a map

1. Open GUO's editor with `launchers/editor/open_project.bat` and pick the **MapGen** tab.
2. Pick a land: **Island**, **Continent**, **Two continents**, **Inland sea**, **Peninsula**, **Fjords** or **Islands**.
   **From a drawing** uses your own picture: light is land, dark is sea. Then pick a size and a seed. **Roll** picks
   another seed. You can also choose whether land may run off the map, and where it snows.
3. Move the sliders if you like. The middle is normal; **All sliders to the middle** puts them back.
4. Press **Generate**. The map appears shaded, or in **Tile colours**, with a list of spots the checker wants you to look at.
5. Press **Export** on a map you like, then **Open in UO World** to walk over it and edit it by hand.
   **Open folder** shows the map files. **Earlier maps** brings back a map you made before.

The same land, size, seed and settings always give the same map.

The tab needs Python with the packages in `tools/mapgen/requirements.txt`, the .NET SDK and your client data
folder. Install the packages once, into the Python the editor uses:

```text
python -m pip install -r tools/mapgen/requirements.txt
```

## Show a map in the client

Export writes the map files, a `files_override.txt` and a `stage.json`. Start the client with
`--files-override <export folder>/files_override.txt`. A shard needs the same three map files. Deploying to a shard is
a separate job; Export never changes your client or server folders.

## What it does not make yet

Towns, houses and dungeons. Single buildings (inns, shops, halls, a keep, row houses) come from
[tools/buildings](../tools/buildings/README.md): `run.py put` stands one on a World project's map.
`tools/mapgen_districts` can still build one of GUO's older towns (`run.py town`), and `tools/world import` puts it
on a map.
