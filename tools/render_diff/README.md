# tools/render_diff

Compares a ClassicUO render dump with a GUO one taken in the same place. Both
clients compile `src/Bootstrap/RenderDump.cs` (ClassicUO through
`tools/render_dump/inject.targets`); say `renderdump NAME` in game, or pass
`--cuo-only --dump NAME` to `launchers\dev\side_by_side.bat`. It reports objects on a
tile in one client only, the same object with different fields, and what was
drawn in one and not the other, and writes `build/render_dump/NAME/diff.md`.

## Run

```
launchers\dev\render_diff.bat NAME
launchers\dev\render_diff.bat --list
```

The command reports the overlap of the two tile windows, including a warning
when the players are not on the same tile. A scenario `render_diff` step is
stricter: it rejects a different facet, a different player x/y/z, or an empty
overlap before map, field and drawn counts of zero can pass. The command
itself stays the overlap report, for looking at a partial pair by hand.
New dumps record the local player serial and name, camera bounds and zoom.
`side_by_side --accept NAME` checks both players against verified placement
and records the dump and build hashes. Legacy dumps still work with the
diagnostic command.

## Tests

No unit tests. The dump format is section-documented in `docs/data_formats.md`.
