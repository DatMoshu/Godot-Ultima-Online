#!/usr/bin/env python3
"""The one judge of the map editor comparison: result files (guo-map-editor-bench/2) in, one Markdown table out.

    python tools/map_editor_bench/judge/score.py RESULT_OR_FOLDER... [--out table.md] [--course FILE]
        [--ours guo:shipped] [--theirs centred:release] [--baseline guo:old]
    python tools/map_editor_bench/judge/score.py --self-test

A run is refused, with the reason, when it cannot be trusted; refused runs are listed under the table and give no number.
Its flags are not believed alone: check.py, which the runners use too, checks the numbers themselves.
A row is "ahead" or "behind" only with at least two rounds on each side, medians more than 5 % (of the smaller) and 0.2
apart, and rounds that don't overlap. Every other row is "even", or says what is missing. Lower is better everywhere.
On a route that stands still, intervals and gaps get no verdict: a view at rest owes no new picture, so a long time
between two is no stall, whichever program it is. Its cost per second and its input latency are scored there.
The baseline arm is shown and never scored.
"""

from __future__ import annotations

import argparse
import bisect
import re
import hashlib
import json
import math
import sys
from collections import Counter, defaultdict
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import check  # noqa: E402

SCHEMA = check.SCHEMA
COURSE = Path(__file__).resolve().parent.parent / "course-deck-2.json"
OTHER_LOAD_LIMIT = 40.0
GAP_MS = 33.0
BETWEEN_PICTURES = ("interval p99, ms", "gaps over 33 ms, total ms")
OPS = check.OPS


def pct(values, q: float) -> float | None:
    """The one percentile rule: linear between the two neighbours. None for no values."""
    v = sorted(x for x in (values or []) if x is not None)
    if not v:
        return None
    at = (len(v) - 1) * q / 100
    low, high = math.floor(at), math.ceil(at)
    return v[low] + (v[high] - v[low]) * (at - low)


def course_hashes(path: Path) -> set[str]:
    """The course's checksum with either line ending: a checkout may have turned one into the other."""
    lf = path.read_bytes().replace(b"\r\n", b"\n")
    return {hashlib.sha256(lf).hexdigest(), hashlib.sha256(lf.replace(b"\n", b"\r\n")).hexdigest()}


def who(run: dict) -> str:
    return f"{run.get('program')}:{run.get('arm')}"


def refusals(run: dict, course: dict, hashes: set[str]) -> list[str]:
    """Why this run, by itself, cannot be scored."""
    if run.get("schema") != SCHEMA:
        return [f"another schema: {run.get('schema')}"]
    why = []
    if run.get("complete") is not True:
        why.append("not complete")
    if run.get("problems") != []:
        why.append("problems: " + "; ".join(str(p) for p in run.get("problems") or ["not stated"])[:300])
    correct = run.get("correctness") or {}
    if correct.get("ok") is not True or correct.get("wrong_tiles") != 0:
        why.append(f"wrong or unproven tiles ({correct.get('wrong_tiles', 'not judged')})")
    load = run.get("other_load") or {}
    most = (load.get("deck") or load).get("cpu_during_max")
    if not check.number(most) or not 0 <= most <= OTHER_LOAD_LIMIT:
        why.append(f"other load {'not recorded' if most is None else f'up to {most} %'}")
    if run.get("course_sha256") not in hashes:
        why.append("another course")
    if not re.fullmatch("[0-9a-f]{40}", str(run.get("instrument"))):
        why.append("missing or invalid instrument revision")
    if not re.fullmatch("[0-9a-f]{64}", str(correct.get("judge_sha256"))):
        why.append("missing or invalid judge checksum")
    if run.get("arm") != "old":
        if run.get("animated") is not True:
            why.append("animated statics not shown to move")
        if run.get("pace") == "open" and run.get("draws_every_frame") is not True:
            why.append("did not draw every frame at pace open")
    return why + check.problems(run, course)


def judge(runs: list[tuple[str, dict]], course: dict, hashes: set[str]) -> tuple[list[tuple[str, dict]], list[tuple[str, str]]]:
    """(accepted, refused with reasons): each run by itself first, then what only shows between runs."""
    accepted, refused = [], []
    for name, run in runs:
        why = refusals(run, course, hashes)
        refused.append((name, "; ".join(why))) if why else accepted.append((name, run))

    revisions = defaultdict(set)
    for _, run in accepted:
        revisions[who(run)].add(run.get("revision"))
    # File by file: the two programs may list different files of one facet, but a file both list must be the same.
    facet = set(check.facet_names(course["facet"]))
    file_sets = {frozenset(run["map"]) & facet for _, run in accepted}
    files = defaultdict(Counter)
    for _, run in accepted:
        for file, digest in (run.get("map") or {}).items():
            files[file][digest] += 1
    usual = {file: seen.most_common(1)[0][0] for file, seen in files.items()}
    places = Counter((who(r), r.get("pace"), r.get("zoom"), r.get("round")) for _, r in accepted)
    judges = {(r.get("correctness") or {}).get("judge_sha256") for _, r in accepted}
    instruments = defaultdict(set)
    seen_cells = defaultdict(set)  # zoom -> the cell lists of jumps and edits, which every run at it must share
    for _, run in accepted:
        instruments[run.get("program")].add(run.get("instrument"))
        seen_cells[run.get("zoom")].add(tuple((x.get("cells"), x.get("cells_sha256"), x.get("no_draw_land"))
                                              for x in run.get("jumps", []) + run.get("edits", [])))
    kept = []
    for name, run in accepted:
        if len(judges) > 1 or None in judges:
            refused.append((name, "judged by different or unnamed versions of the tile judge"))
        elif len(instruments[run.get("program")]) > 1 or None in instruments[run.get("program")]:
            refused.append((name, f"{run.get('program')} runs measured with different or unnamed instruments"))
        elif len(seen_cells[run.get("zoom")]) > 1:
            refused.append((name, f"the runs at zoom {run.get('zoom')} judged different cells"))
        elif len(revisions[who(run)]) > 1:
            refused.append((name, f"two revisions in arm {who(run)}: {', '.join(sorted(str(v)[:12] for v in revisions[who(run)]))}"))
        elif len(file_sets) != 1 or any(usual[file] != digest for file, digest in run["map"].items()):
            refused.append((name, "other map files than the other runs"))
        elif places[who(run), run.get("pace"), run.get("zoom"), run.get("round")] > 1:
            refused.append((name, f"two runs claim round {run.get('round')} of the same pace and zoom"))
        else:
            kept.append((name, run))
    return kept, refused


def route_intervals(r: dict) -> list[float]:
    """Rule 8c. The first interval counts from the route's origin when the present before it is older: a view at rest
    before a route owes no picture."""
    return [min(r["interval"][0], r["t"][0] + r["work"][0]), *r["interval"][1:]] if r["interval"] else []


def measures(run: dict, course: dict) -> dict:
    """(place, measure) -> this run's one number."""
    out = {}
    routes = {(r["name"], r["pass"]): r for r in run["routes"]}
    for route in course["routes"]:
        for number in (1, 2):
            r = routes[route["name"], number]
            place = f"{route['name']} pass {number}"
            intervals = route_intervals(r)
            if run["pace"] == "open":
                out[place, "cpu median, ms"] = pct(r["cpu"], 50)
                out[place, "cpu p99, ms"] = pct(r["cpu"], 99)
            else:
                out[place, "cpu per second, ms"] = sum(r["cpu"]) / r["wall_s"]
                out[place, "interval p99, ms"] = pct(intervals, 99)
                out[place, "gaps over 33 ms, total ms"] = float(sum(g for g in intervals if g > GAP_MS))
            out[place, "input latency median, ms"] = pct(r["latency"], 50)
    for number in range(1, course["jumps"]["passes"] + 1):
        out[f"jumps pass {number}", "visible median, ms"] = pct([j["visible"] for j in run["jumps"] if j["pass"] == number], 50)
    for edit in course["edits"]:
        for op in OPS:
            times = [e["visible"] for e in run["edits"] if e["name"] == edit["name"] and e["op"] == op]
            out[f"edit {edit['name']}", f"{op} visible, ms"] = pct(times, 50)
    return out


def at_rest(course: dict, place: str, what: str) -> bool:
    """The time between two pictures of a view that stands still: shown, not scored."""
    return what in BETWEEN_PICTURES and any(
        place.startswith(f"{r['name']} pass ") and not r["cells_per_second"] for r in course["routes"])


def verdict(ours: list[float], theirs: list[float]) -> str:
    if not ours or not theirs:
        return "missing: " + " and ".join(n for n, v in (("ours", ours), ("theirs", theirs)) if not v)
    if len(ours) < 2 or len(theirs) < 2:
        return "even (one round)"
    a, b = pct(ours, 50), pct(theirs, 50)
    apart = abs(a - b) > 0.2 and abs(a - b) > 0.05 * min(a, b)
    if apart and max(ours) < min(theirs):
        return "ahead"
    if apart and min(ours) > max(theirs):
        return "behind"
    return "even"


def pick_arm(accepted: list, program: str, given: str) -> str:
    if given:
        return given
    arms = sorted({who(r) for _, r in accepted if r.get("program") == program and r.get("arm") != "old"})
    if len(arms) > 1:
        raise SystemExit(f"[score] several {program} arms ({', '.join(arms)}): say which with --ours or --theirs")
    return arms[0] if arms else f"{program}:-"


def table(runs: list[tuple[str, dict]], course: dict, hashes: set[str], ours: str = "", theirs: str = "",
          baseline: str = "guo:old") -> str:
    accepted, refused = judge(runs, course, hashes)
    ours, theirs = pick_arm(accepted, "guo", ours), pick_arm(accepted, "centred", theirs)
    values = defaultdict(lambda: defaultdict(list))  # row -> arm -> [(round, value)]
    for _, run in accepted:
        for (place, what), value in measures(run, course).items():
            values[run["pace"], float(run["zoom"]), place, what][who(run)].append((run.get("round"), value))

    score = Counter()
    lines = [f"| pace | zoom | where | measure | {ours}, each round | median | {theirs}, each round | median | {baseline} | result |",
             "|---|---:|---|---|---|---:|---|---:|---:|---|"]

    def rounds(row, arm) -> list[float]:
        return [v for _, v in sorted(row.get(arm, []), key=lambda p: p[0] or 0) if v is not None]

    def show(v: list[float]) -> str:
        return " / ".join(f"{x:.2f}" for x in v) if v else "-"

    def middle(v: list[float]) -> str:
        return f"{pct(v, 50):.2f}" if v else "-"

    for key in sorted(values):
        pace, zoom, place, what = key
        a, b, old = (rounds(values[key], arm) for arm in (ours, theirs, baseline))
        result = "not scored (at rest)" if at_rest(course, place, what) else verdict(a, b)
        score[result.split(":")[0].split(" (")[0]] += 1
        lines.append(f"| {pace} | {zoom:g} | {place} | {what} | {show(a)} | {middle(a)} | {show(b)} | {middle(b)} | {middle(old)} | {result} |")

    out = [f"# Map editor comparison: {ours} against {theirs}", "",
           f"{score['ahead']} rows ahead, {score['behind']} behind, {score['even']} even, {score['missing']} with a value missing, "
           f"{score['not scored']} not scored (the view is at rest). "
           f"{len(accepted)} runs scored, {len(refused)} refused.", ""]
    out += lines if values else ["No run could be scored."]
    out += ["", "## Scored runs", ""] + [f"- {name}: {who(r)} {str(r.get('revision'))[:12]}, {r['pace']}, zoom {r['zoom']}, round {r.get('round')}"
                                        for name, r in accepted]
    out += ["", "## Refused runs", ""] + ([f"- {name}: {why}" for name, why in refused] or ["- none"])
    return "\n".join(out) + "\n"


def sample_route(spec, number, samples, scale, program, stream, zoom, uneven=False):
    """A synthetic 40 Hz route. Each key affects just its first eligible drawn frame."""
    seconds, keys = check.route_seconds(spec), samples + 20
    frames = int(seconds * 40)
    ids = list(range(keys))
    work = min(20, 4 * scale)
    t = [25 * i + (10 if uneven and i % 2 else 0) for i in range(frames)]
    due = check.schedule(stream, spec, keys)
    responses = [bisect.bisect_left(t, moment) for moment in due]
    r = {"name": spec["name"], "pass": number, "wall_s": seconds, "start_ms": t[-1] + work - seconds * 1000,
         "t": t, "drawn": [True] * frames, "land": [900] * frames, "statics": [500] * frames,
         "cpu": [2.0 * scale] * frames, "cpu_inside": [1.5 * scale] * frames, "observer": [0.1] * frames,
         "interval": [seconds * 1000 - t[-1]] + [b - a for a, b in zip(t, t[1:])],
         "work": [work] * frames, "proc_cpu_s": 3.0 * scale, "server_cpu_s": 0.5 if program == "centred" else None,
         "planned": keys, "sent": keys, "skipped": 0, "late": 0, "missed": 0, "pending": 0, "sample_ids": ids,
         "frames": responses, "latency": [work] * keys, "due": due, "sent_ms": [t[f] for f in responses]}
    step = check.native_step(program, zoom)
    r["displacement"] = [step if i % 2 == 0 else -step for i in ids]
    offset = dict(zip(responses, r["displacement"]))
    for axis, k in enumerate(("x", "y")):
        r[k] = [check.route_at(spec, at / 1000)[axis] + offset.get(i, 0) / (44 * zoom) for i, at in enumerate(t)]
    return r


def sample_run(course: dict, hashes: set[str], program: str, round_: int, scale: float = 1.0, pace: str = "open", **changes) -> dict:
    """A run as the drivers write it, every number `scale` times a base: for the self-test and the unit tests."""
    cells = {"cells": 700, "cells_sha256": "c" * 64, "no_draw_land": 0}
    samples = course["latency_samples_per_route"]
    stream = check.random_slots()
    zoom = changes.get("zoom", 1.0)
    vsync = ("Disabled" if pace == "open" else "Enabled") if program == "guo" else pace == "shipped"
    files = check.facet_names(course["facet"])
    uneven = changes.pop("uneven", False)
    run = {
        "schema": SCHEMA, "rules": check.RULES, "program": program, "arm": "shipped" if program == "guo" else "release",
        "revision": "a" * 40, "instrument": "b" * 40, "round": round_, "pace": pace, "zoom": zoom, "order": "A",
        "seed": check.SEED, "processes": 1, "vsync": vsync, "frame_limit": 60 if vsync is True else 0,
        "complete": True, "problems": [], "animated": True, "draws_every_frame": pace == "open", "editor_exit": 0,
        "editor_errors": [], "editor_error_count": 0,
        "correctness": {"ok": True, "wrong_tiles": 0, "judge_sha256": "a" * 64}, "other_load": {"deck": {"cpu_during_max": 12.0}},
        "course_sha256": sorted(hashes)[0], "map": {k: "a" * 64 for k in (files[0], *files[2:])},
        "view": {"width": course["view"]["width"], "height": course["view"]["height"], "visible_share": 1.0,
                 "animation_pixels": 900, "still_pixels": 0, "animation_ms": 600.0},
        "latency_check": [{"same_frame": True}] * 12, "suppression": {"sent": 1, "handled": True, "credited": 0},
        "routes": [sample_route(r, n, samples, scale, program, stream, zoom, uneven) for n in (1, 2) for r in course["routes"]],
        "jumps": [{"to": list(cell), "pass": n, "first": 5.0, "visible": 30.0 * scale, **cells}
                  for n in range(1, course["jumps"]["passes"] + 1) for cell in course["jumps"]["cells"]],
        "edits": [{"name": e["name"], "op": op, "visible": 20.0 * scale, "done": 3.0, "taken": 3.0, "durable": None, "changed": True,
                   **({"packets": 1, "echoes": 1} if program == "centred" else {}), **cells} for e in course["edits"] for op in OPS],
    }
    run.update(changes)
    return run


def self_test(course_path: Path) -> int:
    course, hashes = json.loads(course_path.read_text(encoding="utf-8")), course_hashes(course_path)
    failed = []

    def check(name: str, ok: bool) -> None:
        if not ok:
            failed.append(name)

    good = [(f"{p}{n}", sample_run(course, hashes, p, n, scale)) for p, scale in (("guo", 1.0), ("centred", 2.0)) for n in (1, 2)]
    text = table(good, course, hashes)
    check("four good runs are scored and GUO is ahead", "4 runs scored, 0 refused" in text and "0 behind" in text and "| ahead |" in text)

    # The reviewer's counterexample: incomplete runs with wrong tiles and next to nothing in them must score nothing.
    bad = []
    for program, ms in (("guo", 1), ("centred", 2)):
        bad.append((program, {"schema": SCHEMA, "program": program, "arm": "test", "pace": "open", "zoom": 1.0, "complete": False,
                              "correctness": {"ok": False, "wrong_tiles": 5},
                              "routes": [{"name": "partial", "pass": 1, "cpu": [ms], "latency": [ms]}], "jumps": [],
                              "edits": [{"name": "noop", "op": "do", "visible": ms}]}))
        bad.append((f"{program}-v1", {**bad[-1][1], "schema": "guo-map-editor-bench/1"}))
    text = table(bad, course, hashes)
    check("invalid runs score nothing", "0 rows ahead, 0 behind, 0 even" in text and "0 runs scored, 4 refused" in text
          and "No run could be scored." in text)
    for part in ("not complete", "wrong or unproven tiles (5)", "another schema"):
        check(f"refusal names: {part}", part in text)
    print("self-test FAILED" if failed else "self-test OK", *failed, sep="\n" if failed else "")
    return int(bool(failed))


def result_files(given: list[Path]) -> list[Path]:
    """The files named, and every result file below the folders named."""
    out: list[Path] = []
    for p in given:
        out += sorted(p.rglob("*_result_*.json")) if p.is_dir() else [p]
    return out


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("files", nargs="*", type=Path)
    ap.add_argument("--out", type=Path)
    ap.add_argument("--course", type=Path, default=COURSE, help="the course every run must have walked")
    ap.add_argument("--ours", default="")
    ap.add_argument("--theirs", default="")
    ap.add_argument("--baseline", default="guo:old")
    ap.add_argument("--self-test", action="store_true")
    a = ap.parse_args(argv)
    if a.self_test:
        return self_test(a.course)
    if not a.files:
        ap.error("no result files")
    course = json.loads(a.course.read_text(encoding="utf-8"))
    runs = []
    for p in result_files(a.files):
        try:
            runs.append((p.name, json.loads(p.read_text(encoding="utf-8"))))
        except (OSError, ValueError) as ex:
            runs.append((p.name, {"schema": f"unreadable: {type(ex).__name__}"}))
    text = table(runs, course, course_hashes(a.course), a.ours, a.theirs, a.baseline)
    if a.out:
        a.out.write_text(text, encoding="utf-8")
    print(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
