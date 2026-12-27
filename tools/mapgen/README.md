# tools/mapgen: the map maker

Makes a map from a land shape, a size and a seed: land, rivers and lakes, ground, roads, bridges, plants and rocks.
Then it checks the result and writes the client's map files. How to use it: [the guide](../../docs/mapgen_guide.md).
File formats: [data_formats.md](../../docs/data_formats.md), section 26. Decision: ADR-0030.

```
python -m pip install -r tools/mapgen/requirements.txt
python tools/mapgen/run.py generate --land island --size 1024 --seed 42
python tools/mapgen/run.py export --run <run folder> --project <new World project folder>
python tools/mapgen/run.py choices
```

| Folder | What |
|---|---|
| `run.py` | The command line; it builds the tile step on first use |
| `worldgen/land/` | The land: coast, mountains, rain, rivers, ground. Settings in `settings.json`, land shapes in `shapes/` |
| `worldgen/` | Roads (`planner.py`, `roads.py`), bridges, the checker, and the map files' reader and writer |
| `MapGen/`, `cli/` | The tile step (C#): shores, edges, roads, plants and rocks, from names to tiles |
| `MapGen/uo-tiles.json` | The only file that ties names to tile numbers |

## Tests

```
python -m pytest tools/mapgen/test_worldgen.py
dotnet test tools/mapgen/MapGen.Tests/GUO.MapGen.Tests.csproj
```

The Python tests that make a whole map need the client data and are skipped without it. The editor smoke checks the tab.

## Known gaps

- A few spots where snow, dirt and grass meet in strips one or two cells wide can lack an edge. The checker lists
  them; the 1024x1024 continents tried so far had about 15 to 45, the islands and archipelagos none.
- Big maps take time: 2048x2048 about a minute and a half, 4096x4096 six and a half minutes and 5 GB of memory
  (measured on one desktop PC). Two thirds of that is road planning. 7168x4096 has not been tried.
- On the 4096x4096 map tried, 2 of 190 bridges could not be crossed; the checker names them.
- No towns, houses or dungeons yet.
