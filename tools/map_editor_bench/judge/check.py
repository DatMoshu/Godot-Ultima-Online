"""The one check of a result file's own numbers (rules 2.1, amendment 13a), for both programs.

run.py, the CentrED# runners and score.py all call ``problems``: a result's flags are not believed, its numbers are checked.

    from judge import check
    result["problems"] += check.problems(result, course)

It needs no editor and no client data. ``cells`` (the output of cells.py for the run's zoom) adds the check that every jump
and edit judged the same cells the map files give.
"""

from __future__ import annotations

import math

SCHEMA = "guo-map-editor-bench/2"
RULES = "2.1"
OPS = ("do", "undo", "redo")
# Error lines an editor prints while it closes that say nothing about the run. Any other error line is a problem.
HARMLESS_ERRORS = ('ERROR: Parameter "material" is null.',)
# Seconds a route's measured span may differ from the course's: it starts a frame early and ends with its last frame.
WALL_SHORT, WALL_LONG = 0.9, 3.0


def route_at(route: dict, seconds: float) -> tuple[float, float]:
    """Where the camera is on a course route: speed counts along the longer axis, then it rests at the end."""
    (x0, y0), (x1, y1) = route["from"], route["to"]
    length = max(abs(x1 - x0), abs(y1 - y0))
    s = min(1.0, max(0.0, seconds) * route["cells_per_second"] / length) if length else 0.0
    return x0 + (x1 - x0) * s, y0 + (y1 - y0) * s


def route_seconds(route: dict) -> float:
    if "seconds" in route:
        return route["seconds"]
    (x0, y0), (x1, y1) = route["from"], route["to"]
    return max(abs(x1 - x0), abs(y1 - y0)) / route["cells_per_second"]


def number(value) -> bool:
    return isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value)


def positive(value) -> bool:
    return number(value) and value > 0


def numbers(values) -> bool:
    return isinstance(values, list) and all(number(v) for v in values)


def problems(result: dict, course: dict, cells: dict | None = None, phases=("routes", "latency-check", "jumps", "edits", "pictures"),
             routes: list[str] | None = None, passes: int = 2) -> list[str]:
    """Why the numbers of a result cannot be used; empty when they can. The arm "old" is reported, not scored: what its
    program cannot do (a camera between cells, moving statics) is not held against it."""
    why: list[str] = []
    try:
        _check(result, course, cells, set(phases), routes, passes, why)
    except (KeyError, TypeError, ValueError, IndexError, AttributeError) as ex:
        why.append(f"the result is not in the expected form: {type(ex).__name__} {ex}")
    return why


def _check(result, course, cells, phases, only, passes, why) -> None:
    old = result.get("arm") == "old"
    if result.get("schema") != SCHEMA:
        why.append(f"schema {result.get('schema')!r}")
    if result.get("rules") != RULES:
        why.append(f"rules {result.get('rules')!r}, not {RULES}")
    if result.get("program") not in ("guo", "centred"):
        why.append(f"program {result.get('program')!r}")
    if result.get("pace") not in ("shipped", "open"):
        why.append(f"pace {result.get('pace')!r}")
    zoom = result.get("zoom")
    if zoom not in course["zooms"]:
        why.append(f"zoom {zoom!r}")
        return
    if result.get("editor_exit") != 0:
        why.append(f"the program left with exit code {result.get('editor_exit')!r}")
    odd = [line for line in result.get("editor_errors", []) if not line.startswith(HARMLESS_ERRORS)]
    if odd or result.get("editor_error_count", 0) > len(result.get("editor_errors", [])):
        why.append(f"error lines in the program's log: {odd[0][:200] if odd else 'more than the result lists'}")
    view = result.get("view") or {}
    if (view.get("width"), view.get("height")) != (course["view"]["width"], course["view"]["height"]) or not (view.get("visible_share") or 0) >= 1:
        why.append(f"view {view.get('width')}x{view.get('height')}, share on screen {view.get('visible_share')}")
    if not result.get("map"):
        why.append("no checksum of the map files")

    if "pictures" in phases and not old:
        ms = view.get("animation_ms")
        if not (positive(view.get("animation_pixels")) and view.get("still_pixels") == 0 and number(ms) and 500 <= ms <= 700):
            why.append(f"animation proof: {view.get('animation_pixels')} moving and {view.get('still_pixels')} still pixels after {ms} ms")
    if "latency-check" in phases:
        shown = result.get("latency_check") or []
        if len(shown) != 12 or not all(c.get("same_frame") is True for c in shown):
            why.append("key latency is not proven against the pixels in 12 samples")
        held = result.get("suppression")
        if held is None and result.get("program") == "guo" and not old:
            why.append("no suppression check: a held-back movement is not proven to go uncounted")
        if held is not None and (held.get("sent") != 1 or held.get("credited") != 0):
            why.append(f"suppression check: {held.get('credited')} of {held.get('sent')} held-back keys were counted")

    if "routes" in phases:
        _routes(result, course, old, only, passes, why)
    if "jumps" in phases:
        _jumps(result, course, cells, old, why)
    if "edits" in phases:
        _edits(result, course, cells, old, why)


def _routes(result, course, old, only, passes, why) -> None:
    wanted = [r for r in course["routes"] if not only or r["name"] in only]
    expected = [(r["name"], n) for n in range(1, passes + 1) for r in wanted]
    got = [(r.get("name"), r.get("pass")) for r in result.get("routes", [])]
    if got != expected:
        why.append(f"routes {len(got)} of {len(expected)}, or not each once in the course's order")
        return
    specs = {r["name"]: r for r in wanted}
    for r in result["routes"]:
        _route(result, specs[r["name"]], r, course["latency_samples_per_route"], old, why)


def _route(result, spec, r, samples, old, why) -> None:
    tag = f"{r['name']} {r['pass']}"
    zoom, seconds = result["zoom"], route_seconds(spec)
    moving = spec["cells_per_second"] > 0
    lists = ("t", "x", "y", "drawn", "cpu", "observer", "interval", "work")
    frames = len(r.get("t") or ())
    if not frames or any(len(r.get(k) or ()) != frames for k in lists):
        why.append(f"{tag}: frame lists missing, empty or of different lengths")
        return
    if not all(numbers(r[k]) for k in lists if k != "drawn"):
        why.append(f"{tag}: a value is not a finite number")
        return
    t, x, y, drawn = r["t"], r["x"], r["y"], r["drawn"]
    if min(r["cpu"]) < 0 or min(r["observer"]) < 0 or min(r["interval"]) < 0 or sum(r["cpu"]) <= 0:
        why.append(f"{tag}: processor time or an interval below zero, or no processor time at all")
    if t[0] < 0 or any(b <= a for a, b in zip(t, t[1:])) or t[-1] > seconds * 1000:
        why.append(f"{tag}: frame times not rising within the route")
    wall = r.get("wall_s")
    if not (number(wall) and seconds * WALL_SHORT <= wall <= seconds + WALL_LONG):
        why.append(f"{tag}: wall time {wall} s for a route of {seconds:g} s")
    drawn_count = sum(1 for d in drawn if d is True)
    # A still view is drawn when its statics move; a moving one many times a second.
    needed = seconds * (10 if moving else 2)
    if drawn_count < needed:
        why.append(f"{tag}: {drawn_count} frames drawn, at least {needed:g} expected")
    if result["pace"] == "open" and drawn_count != frames and not old:
        why.append(f"{tag}: not every frame drawn at pace open")
    if not positive(r.get("proc_cpu_s")):
        why.append(f"{tag}: no processor time of the process")
    if result["program"] == "centred" and not (positive(r.get("server_cpu_s")) and r["server_cpu_s"] < r["proc_cpu_s"]):
        why.append(f"{tag}: the server's processor time is not a part of the process'")
    _camera(spec, r, zoom, tag, moving, old, why)
    _keys(spec, r, zoom, tag, samples, old, why)


def _off_route(spec, r, i, zoom) -> tuple[float, float]:
    """Screen pixels (across, down) between what frame i shows in the middle and the route's own position then."""
    rx, ry = route_at(spec, r["t"][i] / 1000)
    dx, dy = r["x"][i] - rx, r["y"][i] - ry
    return 22 * zoom * (dx - dy), 22 * zoom * (dx + dy)


def _camera(spec, r, zoom, tag, moving, old, why) -> None:
    if old:
        return
    shown = [i for i, d in enumerate(r["drawn"]) if d is True]
    if not shown:
        return
    # A drawn frame is on the route, or one key's cell (at most 44 pixels) above or below it.
    stray = 0
    for i in shown:
        across, down = _off_route(spec, r, i, zoom)
        stray += abs(across) > 1.5 or abs(down) > 45.5 * zoom
    if stray:
        why.append(f"{tag}: {stray} drawn frames are off the course's path")
    if moving:
        points = [(r["x"][i], r["y"][i]) for i in shown]
        (x0, y0), (x1, y1) = spec["from"], spec["to"]
        axis = 0 if abs(x1 - x0) >= abs(y1 - y0) else 1
        end = route_at(spec, r["t"][-1] / 1000)[axis]
        first, last = points[0][axis], points[-1][axis]
        if abs(last - first) < 0.9 * abs(end - (x0, y0)[axis]):
            why.append(f"{tag}: the drawn path covers {abs(last - first):.0f} cells of the course's {abs(end - (x0, y0)[axis]):.0f}")
        repeated = sum(1 for a, b in zip(points, points[1:]) if a == b)
        if repeated > 0.05 * max(1, len(points) - 1):
            why.append(f"{tag}: {repeated} of {len(points)} drawn frames repeat the camera position before")


def _keys(spec, r, zoom, tag, samples, old, why) -> None:
    lists = ("latency", "sample_ids", "frames", "displacement", "sent_ms")
    valid = len(r.get("latency") or ())
    if valid < samples:
        why.append(f"{tag}: {valid} latency samples, {samples} wanted")
    if not numbers(r.get("latency")) or (valid and min(r["latency"]) <= 0):
        why.append(f"{tag}: a latency that is not above zero")
        return
    planned, sent, skipped = r.get("planned"), r.get("sent"), r.get("skipped")
    due = r.get("due")
    if not (numbers(due) and planned == len(due) and isinstance(sent, int) and sent + skipped == planned and skipped >= 0):
        why.append(f"{tag}: keys planned, sent and skipped do not add up")
        return
    if valid + r.get("late", 0) + r.get("missed", 0) != sent or r.get("pending", 0) != 0:
        why.append(f"{tag}: counted, late and missed keys do not add up to the {sent} sent")
    if planned - valid > 0.02 * planned:
        why.append(f"{tag}: {planned - valid} of {planned} planned keys did not count")
    if any(not numbers(r.get(k)) or len(r[k]) != valid for k in lists):
        why.append(f"{tag}: the lists of the counted keys differ in length")
        return
    ids, frames = r["sample_ids"], r["frames"]
    if ids != sorted(set(ids)) or frames != sorted(set(frames)) or (ids and not 0 <= ids[0] <= ids[-1] < planned):
        why.append(f"{tag}: sample ids or frames are not each once, in order")
        return
    bad = 0
    for i, frame, moved, at, latency in zip(ids, frames, r["displacement"], r["sent_ms"], r["latency"]):
        sign = 1 if i % 2 == 0 else -1
        if not 0 <= frame < len(r["t"]) or r["drawn"][frame] is not True:
            bad += 1
            continue
        if old:
            continue  # its camera cannot show a key's cell by itself
        ok = moved * sign >= 1 and at >= due[i] - 0.01 and at <= r["t"][frame] + 0.01
        ok = ok and abs(r["t"][frame] + r["work"][frame] - at - latency) <= 0.01
        across, down = _off_route(spec, r, frame, zoom)
        bad += not (ok and abs(across) <= 1.5 and abs(down - moved) <= 1.5)
    if bad:
        why.append(f"{tag}: {bad} counted keys do not match the frame that is said to show them")


def _cells(row: dict, expected: dict | None, tag: str, old: bool, why: list) -> None:
    sha = row.get("cells_sha256")
    if not (positive(row.get("cells")) and isinstance(sha, str) and len(sha) == 64):
        why.append(f"{tag}: the cells in view are not stated")
    elif expected is not None and (row["cells"] != expected["count"] or sha != expected["cells_sha256"]):
        why.append(f"{tag}: judged {row['cells']} cells that are not the {expected['count']} the map files give")
    void = row.get("no_draw_land")
    if not (isinstance(void, int) and 0 <= void <= row.get("cells", 0)):
        why.append(f"{tag}: the cells with no-draw land are not counted")
    elif expected is not None and void != expected.get("no_draw_land", void):
        why.append(f"{tag}: {void} cells of no-draw land, the map files give {expected['no_draw_land']}")


def _jumps(result, course, cells, old, why) -> None:
    jumps = result.get("jumps", [])
    expected = [(cell, n) for n in range(1, course["jumps"]["passes"] + 1) for cell in course["jumps"]["cells"]]
    if [(j.get("to"), j.get("pass")) for j in jumps] != expected:
        why.append(f"jumps {len(jumps)} of {len(expected)}, or not each once in the course's order")
        return
    for i, j in enumerate(jumps):
        tag = f"jump {j['to'][0]},{j['to'][1]} {j['pass']}"
        if not (positive(j.get("visible")) and positive(j.get("first")) and j["first"] <= j["visible"] + 0.001):
            why.append(f"{tag}: visible {j.get('visible')} ms, first frame {j.get('first')} ms")
        _cells(j, cells and cells["jumps"][i % len(cells["jumps"])], tag, old, why)


def _edits(result, course, cells, old, why) -> None:
    edits = result.get("edits", [])
    expected = [(e["name"], op) for e in course["edits"] for op in OPS]
    if [(e.get("name"), e.get("op")) for e in edits] != expected:
        why.append(f"edits {len(edits)} of {len(expected)}, or not each once in the course's order")
        return
    for i, e in enumerate(edits):
        tag = f"edit {e['name']} {e['op']}"
        if not (positive(e.get("visible")) and positive(e.get("done")) and e.get("changed") is True):
            why.append(f"{tag}: never visible, no time, or nothing changed")
        if "durable" not in e or e.get("taken") != e.get("done"):
            why.append(f"{tag}: taken and durable are not stated")
        if e.get("packets", 0) != e.get("echoes", 0):
            why.append(f"{tag}: {e.get('echoes')} echoes for {e.get('packets')} packets")
        _cells(e, cells and cells["edits"][i], tag, old, why)
