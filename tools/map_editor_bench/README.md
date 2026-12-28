# tools/map_editor_bench

Measures the editor's World tab on a fixed course, the same course used to compare
it with CentrED#. It only measures; it changes nothing in how the view draws.

```
python tools/map_editor_bench/run.py --arm shipped --pace shipped --zoom 1.0 --out FOLDER
python tools/map_editor_bench/run.py --arm optimised --pace open --zoom 0.4 --round 2 --out FOLDER
python tools/map_editor_bench/run.py --arm shipped --stages --routes still-britain,pan-britain,pan-fast \
    --phases routes --passes 1 --out FOLDER
python tools/map_editor_bench/analyze.py FOLDER/*_result_*.json --out FOLDER/summary.md
```

Or `launchers\dev\map_editor_bench.bat` with the same arguments. The client data and
the engine come from the project's config (`launchers\_shared\config.local.bat`).
Give `--out` a folder outside the checkout. Run one at a time on a machine that is
otherwise idle: every run records what other programs loaded it with.

## What one run does

It builds the C# for the arm (`shipped`: the project's own Debug build, which the
editor loads; `optimised`: the same with `-p:Optimize=true`, which differs only if
the project is built to step through code, `GuoStepThrough`), then
opens the pinned Godot editor on the project with `--guo-editor-map-bench`. The
window is put on the primary screen, maximized and on top, without taking the
keyboard; the map is 1920x1080 pixels at 100 % scale, in full daylight, all
heights, no grid and no minimap. The driver
(`godot/GUO/addons/guo_editor/MapBench/`, editor-only code) then:

- walks the course's routes by time (`course.json`), cold in the first pass and
  warm in the second, and records every frame;
- on each route, sends at least 100 synthetic key presses and one-cell middle
  drags through Godot's input queue at random moments, from a second thread, and
  times each until the present of the first frame that shows it;
- checks that timing on a still view by reading the pixels back;
- jumps to ten far places, twice;
- makes the course's five edits through the World tab's editor, each with undo
  and redo, in a throwaway world project in the run folder;
- saves a picture of three places.

`--pace shipped` keeps vsync, the frame limit and the editor's sleep between
frames as they are. The window does not have the keyboard, so the sleep is set to
the value the editor uses with focus (the unfocused editor sleeps 100 ms a frame,
which no user working in it sees). `--pace open` turns off the sleep, the frame
limit and vsync for the run and puts them back.

## The result

One `guo-map-editor-bench/1` JSON file per run, plus three pictures. Times are
milliseconds. Besides the shared fields it has, per route: `cpu` (main-thread time
per frame), `process`/`render` (before and after the engine starts drawing),
`latency_kind`, `latency_missed`, `main_cpu_ms`, `process_cpu_ms`, and with
`--stages` a `stages` object (the game's `PerfStages`, the view's own `_Process`,
and allocation per frame). `other_load` includes the busiest other programs, and
`latency_check` the pixel check. Exit code 0 means the file is complete.

`--judge SCRIPT` also exports the edited world project as map files and has a
correctness script compare it, tile by tile, with the expected map
(`SCRIPT ORIGINAL_DIR RESULT_DIR --out report.json`; exit 0 when no tile is
wrong). The export (about 200 MB) is deleted afterwards unless `--keep-export`.

## Tests

`python tools/map_editor_bench/test_run.py` (no editor or client data needed).
