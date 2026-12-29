# Measuring a commit on the Steam Deck

One command on the PC, from a checkout that holds this folder:

```
python tools/map_editor_bench/deck.py --rev COMMIT --remote-dir FOLDER --out EVIDENCE --judge judge_map.py
```

It puts `COMMIT` on the Deck, builds it, runs one measurement (arm `shipped`, pace `shipped`, zoom 1.0, the
second Deck course, `course-deck-2.json`), fetches the run into `EVIDENCE/<commit>-<arm>-<pace>-z<zoom>-r<round>-<time>/` and, with
`--judge`, checks the edited map tile by tile on the PC. Exit code 0 means a complete result and no wrong tile.

The comparison's other runs:

```
... --pace open --round 2
... --zoom 0.5 --pace shipped
... --zoom 0.4 --pace open --order B
... --rev OLD_COMMIT --arm old
```

The whole final series, CentrED#'s runs included, one command, resumable with the same command:

```
python tools/map_editor_bench/series.py --out EVIDENCE --rev COMMIT --old-rev OLD_COMMIT --remote-dir FOLDER \
    --judge judge_map.py --centred-script deck_centred.py --centred-rev REV --before-run "<take the lock>" --after-run "<give it back>"
python tools/map_editor_bench/judge/score.py EVIDENCE --out EVIDENCE/table.md
```

The series stops after its first pair when either result cannot be scored, and says why; the same command runs that
pair again. The cells each jump and edit must show are worked out on the Deck from its own map files before the editor
starts; the tile judge's step on the PC already requires those files to be the PC's, byte for byte.

## Once, before the first run

- The PC's `launchers\_shared\config.local.bat` names the Deck: `UO_DECK_HOST`, `UO_DECK_SSH_KEY`,
  `UO_DECK_KNOWN_HOSTS`, `UO_DECK_USER`, and `UO_DECK_CLIENT_DATA` for the UO install on it (read only).
  See `docs/steamdeck.md`.
- On the Deck, `FOLDER` holds `env.sh`, which exports `GODOT` (the official Godot 4.7.2 .NET Linux editor,
  e.g. unpacked inside `FOLDER`) and puts a .NET SDK on `PATH` (`DOTNET_ROOT`). Give `FOLDER` as
  `--remote-dir`, or set `UO_DECK_BENCH_DIR`; it is relative to the Deck user's home unless it starts with `/`.
  Nothing is installed on the Deck outside `FOLDER`.
- The Deck is in Desktop Mode, on mains power, and nobody is using it.

## What the command does

1. **Build.** `git archive COMMIT` goes to `FOLDER/builds/<commit>-<arm>-<key>/`, with this checkout's benchmark
   (`godot/GUO/addons/guo_editor/MapBench/` and `tools/map_editor_bench/`) laid over it, so that every commit
   is measured by the same instrument; a commit that changes those files itself gets a warning, and
   `--no-overlay` measures it with its own. The C# is built and the project imported. A build that is already
   there is used again, so a second run starts at once. `--build-only` stops here.
2. **Lock** (optional). `--before-run CMD` runs on the PC before anything loads the Deck, the build of step 1
   included, again every 15 s while it fails (`--wait`, 600 s), and `--after-run CMD` as soon as the run is over, also
   after a failure. Use them to take a lease on the device: a build beside someone's measurement spoils it.
3. **Run.** The Deck runs `tools/map_editor_bench/run.py` as a user service (it survives a dropped connection):
   the editor through Xwayland on `:0`, the settings from the PC (client data, client version) and everything it
   writes under `FOLDER`. The run first waits up to 3 minutes for mains power, under 15 % other processor load and
   under 60 degrees, and says in `other_load.deck` what it started without (`--no-gate` skips the wait). If other
   programs reach 40 % of the processor during the run, the result is marked `disturbed` and not complete.
4. **Fetch and judge.** The result, its pictures, the editor log, the world project and `deck.log` come to the PC;
   the run's folder on the Deck is deleted (`--keep-remote` keeps it). `--judge` exports the world project here and
   compares it with the client data, after checking that both machines hold the same map files.

The builds stay in `FOLDER/builds/` for the next run. Delete that folder when the measuring is done.

## Reading a result

`other_load.deck` holds other programs' processor load (from `/proc/stat`, this run's own processes taken out)
before and during, the graphics card's busy percent, mains power, battery, governor and the hottest processor
temperature before and after. On the Deck the processor's sensors are the graphics chip's and ACPI's.
`cpu` is the main thread's processor time (`clock_gettime(CLOCK_THREAD_CPUTIME_ID)`): per frame over the same span
as `work`, and for jumps and edits from the request to the end of the frame that completes them.
The 1216 x 624 map area must be all on the screen: `view.visible_share` says so, and below 1 is a problem.
