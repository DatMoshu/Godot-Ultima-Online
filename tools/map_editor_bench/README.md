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

- puts each camera target (x, y) in the middle of the view as a drag does (`WorldHost.PanBy`): the middle shows the map
  point at height 0, the south corner of the cell's flat ground, as CentrED# does, so the ground's height never moves
  the picture;
- moves the camera along the course's routes as a continuous function of time, twice, and records every presented
  frame; before each route it waits until the whole view is loaded;
- on each route sends Down and Up in turn at seeded random moments, one at a time, through Godot's input queue. Down
  holds the camera a cell below the route's position, Up a cell above. A key counts, and its time ends, with the first
  presented frame drawn that far off the route the right way;
- checks that timing on a still view by reading the pixels back, holds one key's movement back to show that such a key
  is not counted, and times some middle drags apart;
- jumps to ten far places, twice;
- makes the course's five edits, each with undo and redo, waiting before each until the view is ready and 1.5 s more;
- proves that animated statics move: two pictures 0.6 s apart at the course's `animation_proof` place, in which the
  `animation_rects` rectangle over a waterfall differs and the one over bare ground does not; then saves three pictures.

`--pace shipped` keeps vsync, the frame limit, the editor's sleep and skipped drawing as users get
them. `--pace open` turns off the sleep, the limit and vsync and asks the view to draw every frame.

The driver is also laid over older commits to measure them. What such a commit cannot do (move the
camera between cells, pan it, animate, draw every frame) is looked up by name and listed in the result.
Without the pan it cannot be judged by where the picture is, so its keys count when handled and drawn.

## Which cells are in view

`judge/cells.py` works it out from the map files alone: every cell whose ground point, at its own stored height, lies
inside the view, edges included. A jump or an edit is visible with the first presented frame that submitted, at full
strength, the land and every static the program shows of each of those cells. A cell that is not loaded is missing.
Each jump and edit states the number of its cells and their checksum (`cells`, `cells_sha256`), and how many of them hold
void land, which neither program draws (`no_draw_land`, ids 0 to 2); the undone state of an edit is its own view, and an
edit's result stays for the next.

## The result

One `guo-map-editor-bench/2` JSON file per run (`rules` 2.1), plus the pictures. Times are milliseconds.

- Routes, per presented frame: `t`, `x`, `y` (read back from the camera the frame was drawn with), `drawn`,
  `interval`, `cpu` (the main thread's time from one frame's end to the next, less the instrument's own, which is
  `observer`), `cpu_inside`, `land`, `statics`.
- Per route: `wall_s` and `proc_cpu_s`, both from the end of the frame before the first recorded one to the end of the
  last; the keys `planned`, `sent`, `skipped`, `late`, `missed`, `pending` and, for each counted one, `sample_ids`,
  `frames`, `latency`, `displacement` (screen pixels), `sent_ms`; `latency_drag`, `gc`, `ws_mb`.
- `jumps`: `first` (any frame), `visible`, `complete` (counts no longer change), `cpu`, `cells`, `cells_sha256`.
- `edits`: `visible` (also: the changed cells in view hold the right ids, heights, hues and number of statics),
  `done`, `taken` (the edit handed to the operating system), `durable` (not proven: null), `cpu`, `cells`,
  `cells_sha256`.
- `problems`: why the run does not count; `complete` is true only when it is empty.

`cpu` is on Windows the thread's cycles over the processor's base clock, on Linux
`CLOCK_THREAD_CPUTIME_ID`. On Linux a run waits for mains power, little other load and a cool
processor, and `other_load.deck` says what it saw. Exit code 0 means the file is complete.

`--judge SCRIPT` also exports the edited world project as map files and has a correctness script
compare it, tile by tile, with the expected map (`SCRIPT ORIGINAL_DIR RESULT_DIR --out report.json`;
exit 0 when no tile is wrong). The export (about 200 MB) is deleted afterwards unless `--keep-export`.

## Judging

`judge/check.py` checks the numbers of a result itself: lists of equal length, finite and in range, the drawn path on
the course's path, frames really drawn, each key once and matching the frame said to show it, every route, jump and
edit exactly once, the program's exit code and error lines. `run.py`, CentrED#'s runners and the scorer all use it.

`judge/score.py` is the one judge of the comparison. It refuses, and lists with the reason, a run that fails that check,
is not complete or has problems, has wrong or unjudged tiles, other load above 40 % or another course; two revisions in
one arm, two instruments for one program, different tile judges, other map files, or different cells in view at one
zoom. A row is ahead or behind only with two rounds on each side, medians more than 5 % and 0.2 apart and rounds that
don't overlap. `--self-test` needs no runs.

`series.py` runs the final series of both programs one run after another (A B B A) and records each exit code in
`series.json`. It judges the first pair as the scorer would and stops there if either run cannot be scored; after that
it goes on after a failure and repeats only what is not done.

`analyze.py` makes tables of GUO's own first-day result files (schema 1).

## Tests

`python tools/map_editor_bench/test_run.py`, `test_deck.py`, `test_score.py` and `test_cells.py` (no editor,
client data or Deck needed).
