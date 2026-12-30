#!/usr/bin/env python3
"""Run the final series of both map editors on the Steam Deck, one run after another, and say which are still missing.

    python tools/map_editor_bench/series.py --out EVIDENCE --rev COMMIT --old-rev COMMIT --remote-dir FOLDER \
        --judge judge_map.py --centred-script deck_centred.py --centred-rev REV --before-run CMD --after-run CMD
    ... --list      only print the runs and which are done

Zoom 1.0 and 0.5 in both paces, two rounds in the order A B B A (GUO first, then CentrED# first), then zoom 0.4 once
each, then the old GUO once per zoom and pace. --before-run and --after-run take and give back the device's lock around
each GUO run (CentrED#'s script takes its own). After the first pair both result files are judged as score.py judges them
(no problems, proof of moving statics, the same map files, the same cells in view): if either cannot be scored, the series
stops there, and the same command runs the pair again. Later, a failed run is recorded and the series goes on; the same command again
repeats only what is not done. A script that answers 3 (the Deck is in use) stops the series.
"""

from __future__ import annotations

import argparse
import json
import subprocess
import sys
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE / "judge"))

import score  # noqa: E402

STATE = "series.json"
IN_USE = 3


@dataclass(frozen=True)
class Run:
    program: str  # guo, old or centred
    pace: str
    zoom: float
    round: int
    order: str  # A: first of its pair, B: second

    @property
    def key(self) -> str:
        return f"{self.program}-{self.pace}-z{self.zoom:.1f}-r{self.round}"


def plan() -> list[Run]:
    runs: list[Run] = []

    def pair(pace: str, zoom: float, round_: int) -> None:
        first, second = ("guo", "centred") if round_ % 2 else ("centred", "guo")
        runs.extend((Run(first, pace, zoom, round_, "A"), Run(second, pace, zoom, round_, "B")))

    for zoom in (1.0, 0.5):
        for round_ in (1, 2):
            for pace in ("shipped", "open"):
                pair(pace, zoom, round_)
    for pace in ("shipped", "open"):
        pair(pace, 0.4, 1)
    runs.extend(Run("old", pace, zoom, 1, "A") for zoom in (1.0, 0.5, 0.4) for pace in ("shipped", "open"))
    return runs


def command(run: Run, args: argparse.Namespace) -> list[str]:
    common = ["--pace", run.pace, "--zoom", f"{run.zoom}", "--round", f"{run.round}", "--order", run.order,
              "--out", str(args.out / run.program)]
    if run.program == "centred":
        return [sys.executable, str(args.centred_script), *common, "--rev", args.centred_rev, *args.centred_arg]
    rev, arm = (args.old_rev, "old") if run.program == "old" else (args.rev, args.arm)
    cmd = [sys.executable, str(HERE / "deck.py"), *common, "--rev", rev, "--arm", arm, "--judge", str(args.judge),
           "--remote-dir", args.remote_dir]
    if args.before_run:
        cmd += ["--before-run", args.before_run, "--after-run", args.after_run]
    return cmd


def load_state(out: Path) -> dict:
    path = out / STATE
    return json.loads(path.read_text(encoding="utf-8")) if path.is_file() else {}


def save_state(out: Path, state: dict) -> None:
    out.mkdir(parents=True, exist_ok=True)
    part = out / (STATE + ".part")
    part.write_text(json.dumps(state, indent=1), encoding="utf-8")
    part.replace(out / STATE)


def newest_result(out: Path, run: Run) -> tuple[str, dict] | None:
    """The newest result file of a run of the series, or None."""
    found = []
    for path in (out / run.program).rglob("*_result_*.json"):
        try:
            result = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        if (result.get("program"), result.get("pace"), result.get("zoom"), result.get("round")) == (run.program, run.pace, run.zoom, run.round):
            found.append((path.stat().st_mtime, path.name, result))
    return max(found)[1:] if found else None


def pair_problems(args: argparse.Namespace, pair: list[Run]) -> list[str]:
    """Why the first pair of runs cannot be scored together; empty when both can."""
    files = [newest_result(args.out, run) for run in pair]
    why = [f"{run.key}: no result file" for run, found in zip(pair, files) if found is None]
    if why:
        return why
    course_file = args.course
    course = json.loads(course_file.read_text(encoding="utf-8"))
    _, refused = score.judge(files, course, score.course_hashes(course_file))
    return [f"{name}: {reason}" for name, reason in refused]


def series(runs: list[Run], args: argparse.Namespace, call=subprocess.call, judge_pair=pair_problems) -> int:
    state = load_state(args.out)
    pair = [r for r in runs[:2] if r.program not in args.skip]
    for index, run in enumerate(runs):
        if index == 2 and len(pair) == 2:
            why = judge_pair(args, pair)
            if why:
                for first in pair:  # so that the same command runs them again
                    state.setdefault(first.key, {"tries": 0})["exit"] = 1
                save_state(args.out, state)
                print("[series] STOPPED: the first pair cannot be scored, so no further run would help:", *why, sep="\n  ")
                return 1
        if state.get(run.key, {}).get("exit") == 0 or run.program in args.skip:
            continue
        print(f"[series] {run.key} ({run.order})", flush=True)
        try:
            code = call(command(run, args))
        except OSError as ex:
            print(f"[series] could not start: {ex}")
            code = 2
        tries = state.get(run.key, {}).get("tries", 0) + 1
        state[run.key] = {"exit": code, "tries": tries, "ended_utc": datetime.now(timezone.utc).isoformat(timespec="seconds")}
        save_state(args.out, state)
        if code == IN_USE:
            print("[series] STOPPED: the Deck is in use")
            return IN_USE
    left = [r.key for r in runs if state.get(r.key, {}).get("exit") != 0 and r.program not in args.skip]
    print(f"[series] {len(left)} run(s) not done" + (f": {', '.join(left)}" if left else ""))
    return 1 if left else 0


def parse(argv: list[str] | None) -> argparse.Namespace:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--out", type=Path, required=True, help="the series' evidence folder, outside the checkout")
    ap.add_argument("--rev", default="", help="the GUO commit under test")
    ap.add_argument("--old-rev", default="", help="the GUO commit of the baseline")
    ap.add_argument("--arm", choices=("shipped", "optimised"), default="shipped")
    ap.add_argument("--remote-dir", default="", help="the benchmark folder on the Deck")
    ap.add_argument("--judge", type=Path, help="judge_map.py")
    ap.add_argument("--course", type=Path, default=score.COURSE, help="the course the first pair is judged against")
    ap.add_argument("--centred-script", type=Path, help="deck_centred.py")
    ap.add_argument("--centred-rev", default="bench")
    ap.add_argument("--centred-arg", action="append", default=[], help="one more argument for it (repeat)")
    ap.add_argument("--before-run", default="")
    ap.add_argument("--after-run", default="")
    ap.add_argument("--skip", action="append", default=[], choices=("guo", "old", "centred"))
    ap.add_argument("--list", action="store_true", help="print the runs and their state, run nothing")
    args = ap.parse_args(argv)
    args.out = args.out.resolve()
    if not args.list:
        need = {"guo": ("rev", "remote_dir", "judge"), "old": ("old_rev", "remote_dir", "judge"), "centred": ("centred_script",)}
        lacking = sorted({"--" + n.replace("_", "-") for p, names in need.items() if p not in args.skip for n in names if not getattr(args, n)})
        if lacking:
            ap.error(f"give {', '.join(lacking)} (or --skip the program)")
        if bool(args.before_run) != bool(args.after_run):
            ap.error("--before-run and --after-run go together")
    return args


def main(argv: list[str] | None = None) -> int:
    args = parse(argv)
    runs = plan()
    if args.list:
        state = load_state(args.out)
        for run in runs:
            done = state.get(run.key)
            print(f"{run.key:28} {run.order}  {'-' if done is None else 'done' if done['exit'] == 0 else 'failed'}")
        return 0
    return series(runs, args)


if __name__ == "__main__":
    sys.exit(main())
