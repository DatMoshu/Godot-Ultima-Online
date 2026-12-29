# tools/map_editor_bench

Measures the editor's World tab on a fixed course, the same course used to compare
it with CentrED#. It only measures; it changes nothing in how the view draws.

```
python tools/map_editor_bench/run.py --arm shipped --pace shipped --zoom 1.0 --out FOLDER
python tools/map_editor_bench/run.py --arm shipped --pace open --zoom 0.4 --round 2 --out FOLDER
python tools/map_editor_bench/judge/score.py FOLDER/*_result_*.json --out FOLDER/table.md
python tools/map_editor_bench/series.py --list --out FOLDER
```

Or `launchers\dev\map_editor_bench.bat` with `run.py`'s arguments. On Windows add `--cover-screen`
(see below). The client data and the engine come from the project's config
(`launchers\_shared\config.local.bat`). Give `--out` a folder outside the checkout. Run one at a
time on a machine that is otherwise idle: every run records what other programs loaded it with.

The comparison is measured on the Steam Deck only, on `course-deck-2.json` (a 1216 x 624 map
area). To put a commit on a Deck, run it there and fetch the result in one command, see
[DECK.md](DECK.md).

## Only its own project

A run edits the map and saves it, so it works in nothing but a project it made: `run.py` creates a
new folder with one marker file holding a random token and passes both to the editor. Before it
changes a window or a cell, the driver checks that the configured project is that folder (links
followed), that the token matches and that the folder holds nothing else; it checks again once the
project is open and before every edit. It refuses otherwise, also when started by hand without them.
On Windows it also needs `--cover-screen`: the window covers the primary screen, on top of
everything, without taking the keyboard. Window, pace and view settings are put back once, also when
the plugin is reloaded or the editor closed half-way.

## What one run does

It builds the C# for the arm (`shipped`: the project's own Debug build, which the editor loads;
`optimised`: the same with `-p:Optimize=true`; `old`: an earlier commit built as shipped, reported
and not scored), then opens the pinned Godot editor on the project with `--guo-editor-map-bench`.
In one process, in this order, the driver (`godot/GUO/addons/guo_editor/MapBench/`, editor-only):

- moves the camera along the course's routes as a continuous function of time, twice, and records
  every presented frame; before each route it waits until the whole view is loaded;
- on each route sends Down and Up in turn at seeded random moments, one at a time, through Godot's
  input queue, and times each until the first presented frame whose map was drawn with that step;
- checks that timing on a still view by reading the pixels back, and times some middle drags apart;
- jumps to ten far places, twice;
- makes the course's five edits, each with undo and redo;
- proves that animated statics move (two pictures 0.6 s apart at the course's `animation_proof` place)
  and saves three pictures.

`--pace shipped` keeps vsync, the frame limit, the editor's sleep and skipped drawing as users get
them. `--pace open` turns off the sleep, the limit and vsync and asks the view to draw every frame.

The driver is also laid over older commits to measure them. What such a commit cannot do (move the
camera between cells, animate, draw every frame) is looked up by name and listed in the result.

## The result

One `guo-map-editor-bench/2` JSON file per run, plus three pictures. Times are milliseconds.

- Routes, per presented frame: `t`, `x`, `y`, `drawn`, `interval`, `cpu` (the main thread's time from
  one frame's end to the next, less the instrument's own, which is `observer`), `cpu_inside`, `land`,
  `statics`; per route `wall_s`, `latency`, `latency_drag`, `late`, `missed`, `proc_cpu_s`, `gc`,
  `ws_mb`.
- `jumps`: `first` (any frame), `visible` (every cell of the view loaded and drawn without fading),
  `complete` (counts no longer change), `cpu`.
- `edits`: `visible` (the changed cells in view hold the right ids, heights, hues and number of
  statics), `done`, `saved`, `cpu`.
- `problems`: why the run does not count; `complete` is true only when it is empty.

`cpu` is on Windows the thread's cycles over the processor's base clock, on Linux
`CLOCK_THREAD_CPUTIME_ID`. On Linux a run waits for mains power, little other load and a cool
processor, and `other_load.deck` says what it saw. Exit code 0 means the file is complete.

`--judge SCRIPT` also exports the edited world project as map files and has a correctness script
compare it, tile by tile, with the expected map (`SCRIPT ORIGINAL_DIR RESULT_DIR --out report.json`;
exit 0 when no tile is wrong). The export (about 200 MB) is deleted afterwards unless `--keep-export`.

## Judging

`judge/score.py` is the one judge of the comparison. It refuses, and lists with the reason, a run of
another schema, not complete or with problems, with wrong or unjudged tiles, with other load above
40 %, with a route, pass, jump, edit or enough latency samples missing, on another course, or from
two revisions in one arm. A row is ahead or behind only with two rounds on each side, medians more
than 5 % and 0.2 apart and rounds that don't overlap. `--self-test` needs no runs.

`series.py` runs the final series of both programs one run after another (A B B A), records each
exit code in `series.json`, goes on after a failure and repeats only what is not done.

`analyze.py` makes tables of GUO's own first-day result files (schema 1).

## Tests

`python tools/map_editor_bench/test_run.py`, `test_deck.py` and `test_score.py` (no editor, client
data or Deck needed).
