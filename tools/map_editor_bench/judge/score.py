#!/usr/bin/env python3
"""The one judge of the map editor comparison: result files (guo-map-editor-bench/2) in, one Markdown table out.

    python tools/map_editor_bench/judge/score.py RESULT_OR_FOLDER... [--out table.md] [--course FILE]
        [--ours guo:shipped] [--theirs centred:release] [--baseline guo:old]
    python tools/map_editor_bench/judge/score.py --self-test

A run is refused, with the reason, when it cannot be trusted; refused runs are listed under the table and give no number.
A row is "ahead" or "behind" only with at least two rounds on each side, medians more than 5 % (of the smaller) and 0.2
apart, and rounds that don't overlap. Every other row is "even", or says what is missing. Lower is better everywhere.
On a route that stands still, intervals and gaps get no verdict: a view at rest owes no new picture, so a long time
between two is no stall, whichever program it is. Its cost per second and its input latency are scored there.
The baseline arm is shown and never scored.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import sys
from collections import Counter, defaultdict
from pathlib import Path

SCHEMA = "guo-map-editor-bench/2"
COURSE = Path(__file__).resolve().parent.parent / "course-deck-2.json"
OTHER_LOAD_LIMIT = 40.0
GAP_MS = 33.0
BETWEEN_PICTURES = ("interval p99, ms", "gaps over 33 ms, total ms")
OPS = ("do", "undo", "redo")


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
    if most is None or most > OTHER_LOAD_LIMIT:
        why.append(f"other load {'not recorded' if most is None else f'up to {most} %'}")
    if run.get("course_sha256") not in hashes:
        why.append("another course")
    view = run.get("view") or {}
    if (view.get("width"), view.get("height")) != (course["view"]["width"], course["view"]["height"]) or (view.get("visible_share") or 0) < 1:
        why.append(f"view {view.get('width')}x{view.get('height')}, share on screen {view.get('visible_share')}")
    if run.get("arm") != "old":
        if run.get("animated") is not True:
            why.append("animated statics not shown to move")
        if run.get("pace") == "open" and run.get("draws_every_frame") is not True:
            why.append("did not draw every frame at pace open")
    why += missing(run, course)
    return why


def missing(run: dict, course: dict) -> list[str]:
    why = []
    wanted = course["latency_samples_per_route"]
    routes = {(r.get("name"), r.get("pass")): r for r in run.get("routes", [])}
    for route in course["routes"]:
        for number in (1, 2):
            r = routes.get((route["name"], number))
            if r is None or not r.get("cpu") or None in r["cpu"] or not r.get("interval") or not r.get("wall_s"):
                why.append(f"route {route['name']} pass {number} missing or unmeasured")
            elif len(r.get("latency", [])) < wanted:
                why.append(f"route {route['name']} pass {number}: {len(r.get('latency', []))} latency samples of {wanted}")
    jumps = Counter((tuple(j.get("to", ())), j.get("pass")) for j in run.get("jumps", []) if j.get("visible") is not None)
    for number in range(1, course["jumps"]["passes"] + 1):
        lost = sum(1 for cell in course["jumps"]["cells"] if jumps[tuple(cell), number] != 1)
        if lost:
            why.append(f"jumps pass {number}: {lost} missing")
    edits = {(e.get("name"), e.get("op")) for e in run.get("edits", []) if e.get("visible") is not None}
    lost = [f"{e['name']} {op}" for e in course["edits"] for op in OPS if (e["name"], op) not in edits]
    if lost:
        why.append("edits missing: " + ", ".join(lost))
    return why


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
    files = defaultdict(Counter)
    for _, run in accepted:
        for file, digest in (run.get("map") or {}).items():
            files[file][digest] += 1
    usual = {file: seen.most_common(1)[0][0] for file, seen in files.items()}
    places = Counter((who(r), r.get("pace"), r.get("zoom"), r.get("round")) for _, r in accepted)
    kept = []
    for name, run in accepted:
        if len(revisions[who(run)]) > 1:
            refused.append((name, f"two revisions in arm {who(run)}: {', '.join(sorted(str(v)[:12] for v in revisions[who(run)]))}"))
        elif not run.get("map") or any(usual[file] != digest for file, digest in run["map"].items()):
            refused.append((name, "other map files than the other runs"))
        elif places[who(run), run.get("pace"), run.get("zoom"), run.get("round")] > 1:
            refused.append((name, f"two runs claim round {run.get('round')} of the same pace and zoom"))
        else:
            kept.append((name, run))
    return kept, refused


def measures(run: dict, course: dict) -> dict:
    """(place, measure) -> this run's one number."""
    out = {}
    routes = {(r["name"], r["pass"]): r for r in run["routes"]}
    for route in course["routes"]:
        for number in (1, 2):
            r = routes[route["name"], number]
            place = f"{route['name']} pass {number}"
            if run["pace"] == "open":
                out[place, "cpu median, ms"] = pct(r["cpu"], 50)
                out[place, "cpu p99, ms"] = pct(r["cpu"], 99)
            else:
                out[place, "cpu per second, ms"] = sum(r["cpu"]) / r["wall_s"]
                out[place, "interval p99, ms"] = pct(r["interval"], 99)
                out[place, "gaps over 33 ms, total ms"] = float(sum(g for g in r["interval"] if g > GAP_MS))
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


def sample_run(course: dict, hashes: set[str], program: str, round_: int, scale: float = 1.0, pace: str = "open", **changes) -> dict:
    """A run as the drivers write it, every number `scale` times a base: for the self-test and the unit tests."""
    run = {
        "schema": SCHEMA, "program": program, "arm": "shipped" if program == "guo" else "release", "revision": f"{program}-rev",
        "round": round_, "pace": pace, "zoom": 1.0, "complete": True, "problems": [], "animated": True, "draws_every_frame": pace == "open",
        "correctness": {"ok": True, "wrong_tiles": 0}, "other_load": {"deck": {"cpu_during_max": 12.0}},
        "course_sha256": sorted(hashes)[0], "map": {"map0": "abc"},
        "view": {"width": course["view"]["width"], "height": course["view"]["height"], "visible_share": 1.0},
        "routes": [{"name": r["name"], "pass": n, "wall_s": 10.0, "cpu": [2.0 * scale] * 100, "interval": [16.0 * scale] * 99 + [40.0],
                    "latency": [12.0 * scale] * course["latency_samples_per_route"]} for n in (1, 2) for r in course["routes"]],
        "jumps": [{"to": cell, "pass": n, "visible": 30.0 * scale} for n in range(1, course["jumps"]["passes"] + 1)
                  for cell in course["jumps"]["cells"]],
        "edits": [{"name": e["name"], "op": op, "visible": 20.0 * scale} for e in course["edits"] for op in OPS],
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
