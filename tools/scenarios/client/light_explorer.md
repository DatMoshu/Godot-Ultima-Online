# client.labs.light_explorer — L4 light debug views, light table, house lights

Requires a Debug `GuoLabs=true` build (`dotnet build godot/GUO/GUO.csproj -p:GuoLabs=true`). Inert until its
command or Options row is used; excluded from Release and export builds (`#if GUO_LABS`). Details:
`godot/GUO/src/Labs/LightExplorer/README.md`.

## Automated contract check

```
godot-console --headless --path godot/GUO --quit-after 120 res://src/Labs/LightExplorer/LightExplorerProbe.tscn
```

Require exit `0` and `[light-explorer-probe] PASS`. `launchers/dev/smoke.bat` and `launchers/dev/smoke.sh` run
this probe when `GuoLabs=true`. The speed-mode probe (`--lighting-speed-probe`, real GPU) must still report
`off-diff=0` and `colour-diff=0` on a Labs build: the two shader markers are comments until a view is selected.

## Visual check (needs a shard)

With `LightingSpeedMode=True`, stand in a ground-floor house with windows at night and step through `ShotDump`
or type in chat:

1. `-lightexplorer view shape`: window pieces are yellow, sheltered floor is dimmed.
2. `-lightexplorer view direct`, then `ambient`, `occlusion`, `bleed`, `depth`, `ao`, `off`: each shows its buffer;
   `off` returns the ordinary frame.
3. `-lightexplorer open`, `proxy on`: wall lines, yellow window frames and red or green doors sit on the art;
   the table lists every light with its bleed and clip.
4. `-lightexplorer house preview`, `house accept`, `house preview`: the second preview proposes nothing.
5. `-lightexplorer spill on`: warm light appears on the ground outside the windows a lamp can see, and none outside
   a solid wall, a closed door or an unlit room.
6. `-lightexplorer view direct`, then `windows on`: by day the house's wall shadow has no full-height gaps at its
   windows and the roofed room is out of the sun; at night no round pool of lamp light lies outside a window.
   `windows off` returns the earlier frame.
7. `-lightexplorer save`, `reload`, `undo`: the file round-trips; `close` returns to the ordinary frame.
