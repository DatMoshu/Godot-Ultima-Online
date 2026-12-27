# Make a map

1. Open GUO's editor with `launchers/editor/open_project.bat` and pick the **MapGen** tab.
2. Pick the shape of the land: **Island**, **Continent**, **Two continents**, **Inland sea**, **Peninsula**, **Fjords** or
   **Islands**. **Draw your own** opens a drawing board: the left mouse button paints land, the right one sea, the wheel sets
   the brush size. **Open a picture** starts from your own: light becomes land, dark becomes sea, and the board shows
   exactly what will be used.
3. Pick a size and a seed. **Roll** picks another seed.
4. Move the sliders under **Land**, **Nature** and **Towns and roads** if you like. The middle is normal; a double click
   puts one back.
5. Press **Generate**. The land shows first, while roads and towns are still being made.

Look around the finished map: the wheel zooms, dragging moves, **Fit** shows all of it. The list on the right flies to a
town. **See it in game art**, or a double click on the map, opens that spot in the World tab as the game draws it. That is
for looking only; **Return to my world** puts your own map back.

**Use this map** holds the rest: **Export for the client and a shard** writes the files, **Edit in World** opens the map as a
project you can change by hand. The pictures along the bottom are the maps you made before.

The same land, size, seed and settings always give the same map.

The tab needs Python with the packages in `tools/mapgen/requirements.txt`, the .NET SDK and your client data
folder. Install the packages once, into the Python the editor uses:

```text
python -m pip install -r tools/mapgen/requirements.txt
```

## Show a map in the client

Export writes the map files, a `files_override.txt` and a `stage.json`. Start the client with
`--files-override <export folder>/files_override.txt`. A shard needs the same three map files; its doors and
townspeople are in the `shard` folder of the export. Deploying to a shard is
a separate job; Export never changes your client or server folders.

## What it does not make yet

Dungeons, and furniture in the houses. More single buildings can be placed by hand with
[tools/buildings](../tools/buildings/README.md): `run.py put` stands one on a World project's map.
`tools/mapgen_districts` can still build one of GUO's older towns (`run.py town`), and `tools/world import` puts it
on a map.
