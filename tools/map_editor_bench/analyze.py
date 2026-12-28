#!/usr/bin/env python3
"""Tables from the benchmark's result files: each run, the spread between equal runs, and the stage split.

    python tools/map_editor_bench/analyze.py RESULT.json... [--out summary.md]

The comparison against CentrED# is the lead's compare.py; this looks at GUO's own runs.
Times are milliseconds. A frame's work runs from the start of the frame to the end of
its present; an interval is the time between two presents.
"""

from __future__ import annotations

import argparse
import glob
import json
import math
import sys
from collections import defaultdict
from pathlib import Path

SCHEMA = "guo-map-editor-bench/1"
STAGE_ROUTES = ("pan-britain", "pan-fast", "still-britain")


def pct(values: list, q: float) -> float | None:
    """The q-th percentile (linear between neighbours), or None for no values."""
    v = sorted(x for x in (values or []) if x is not None)
    if not v:
        return None
    at = (len(v) - 1) * q / 100
    lo, hi = math.floor(at), math.ceil(at)
    return v[lo] + (v[hi] - v[lo]) * (at - lo)


def stalls(intervals: list, limit: float) -> tuple[int, float]:
    over = [x for x in intervals if x > limit]
    return len(over), sum(over)


def fmt(value: float | None, digits: int = 1) -> str:
    return "-" if value is None else f"{value:.{digits}f}"


def route_row(r: dict) -> dict:
    n33, t33 = stalls(r["interval"], 33)
    n100, t100 = stalls(r["interval"], 100)
    return {
        "frames": len(r["t"]),
        "work_med": pct(r["work"], 50), "work_p95": pct(r["work"], 95),
        "work_p99": pct(r["work"], 99), "work_max": pct(r["work"], 100),
        "cpu_med": pct(r.get("cpu"), 50), "gpu_med": pct(r.get("gpu"), 50),
        "int_med": pct(r["interval"], 50), "int_p99": pct(r["interval"], 99),
        "stall33": f"{n33} / {t33:.0f}", "stall100": f"{n100} / {t100:.0f}",
        "lat_med": pct(r["latency"], 50), "lat_p95": pct(r["latency"], 95), "lat_n": len(r["latency"]),
        "land": pct(r["land"], 50), "statics": pct(r["statics"], 50),
        "gc": "/".join(str(g) for g in r["gc"]),
        "ws": f"{r['ws_mb'][0]:.0f} -> {r['ws_mb'][1]:.0f}",
    }


def label(run: dict) -> str:
    stages = " stages" if any("stages" in r for r in run.get("routes", [])) else ""
    return f"{run['arm']} / {run['pace']} / zoom {run['zoom']:g}{stages}"


def runs_table(runs: list[tuple[str, dict]]) -> list[str]:
    lines = ["## Runs", "",
             "| file | arm / pace / zoom | round | order | other CPU % before / during | GPU % before | problems |",
             "|---|---|---:|---|---|---:|---|"]
    for name, run in runs:
        load = run.get("other_load", {})
        lines.append(f"| {name} | {label(run)} | {run.get('round', '')} | {run.get('order', '')} "
                     f"| {load.get('cpu_before', '-')} / {load.get('cpu_during', '-')} | {load.get('gpu_before', '-')} "
                     f"| {'; '.join(run.get('problems', [])) or 'none'} |")
    return lines


def route_tables(runs: list[tuple[str, dict]]) -> list[str]:
    lines = ["", "## Routes", ""]
    for name, run in runs:
        if not run.get("routes"):
            continue
        lines += [f"### {label(run)}, round {run.get('round')} ({name})", "",
                  "| route | frames | work med / p95 / p99 / max | main CPU med | GPU med | interval med / p99 "
                  "| stalls >33 ms (n / ms) | >100 ms | latency med / p95 (n) | land / statics med | GC | working set MB |",
                  "|---|---:|---|---:|---:|---|---|---|---|---|---|---|"]
        for r in run["routes"]:
            v = route_row(r)
            lines.append(
                f"| {r['name']} {'warm' if r['warm'] else 'cold'} | {v['frames']} "
                f"| {fmt(v['work_med'])} / {fmt(v['work_p95'])} / {fmt(v['work_p99'])} / {fmt(v['work_max'])} "
                f"| {fmt(v['cpu_med'])} | {fmt(v['gpu_med'], 2)} | {fmt(v['int_med'])} / {fmt(v['int_p99'])} "
                f"| {v['stall33']} | {v['stall100']} | {fmt(v['lat_med'])} / {fmt(v['lat_p95'])} ({v['lat_n']}) "
                f"| {fmt(v['land'], 0)} / {fmt(v['statics'], 0)} | {v['gc']} | {v['ws']} |")
        lines.append("")
    return lines


def jump_edit_tables(runs: list[tuple[str, dict]]) -> list[str]:
    lines = ["", "## Jumps and edits", "",
             "cpu is the main thread's time from the request to the end of the frame that completes it.", "",
             "| run | jumps pass 1 first / complete / cpu (median) | pass 2 first / complete / cpu "
             "| edit: do / undo / redo ms (cpu ms) |",
             "|---|---|---|---|"]
    for name, run in runs:
        if not run.get("jumps") and not run.get("edits"):
            continue
        passes = []
        for number in (1, 2):
            js = [j for j in run.get("jumps", []) if j["pass"] == number]
            passes.append(" / ".join(fmt(pct([j.get(key) for j in js], 50)) for key in ("first_frame", "complete", "cpu")))
        edits = defaultdict(dict)
        noops = {e["name"] for e in run.get("edits", []) if e.get("noop")}
        for e in run.get("edits", []):
            edits[e["name"]][e["op"]] = (e["ms"], e.get("cpu"))
        def three(v: dict, at: int) -> str:
            return " / ".join(fmt(v.get(op, (None, None))[at]) for op in ("do", "undo", "redo"))

        text = "; ".join(f"{k}{' (no-op)' if k in noops else ''}: {three(v, 0)} ({three(v, 1)})" for k, v in edits.items())
        lines.append(f"| {label(run)} r{run.get('round')} | {passes[0]} | {passes[1]} | {text or '-'} |")
    return lines


def measures(run: dict) -> dict:
    out = {}
    for r in run.get("routes", []):
        place = f"{r['name']} {'warm' if r['warm'] else 'cold'}"
        out[place, "work median"] = pct(r["work"], 50)
        out[place, "cpu median"] = pct(r.get("cpu"), 50)
        out[place, "work p99"] = pct(r["work"], 99)
        out[place, "interval median"] = pct(r["interval"], 50)
        out[place, "latency median"] = pct(r["latency"], 50)
    for e in run.get("edits", []):
        out[f"edit {e['name']}", e["op"]] = e["ms"]
        out[f"edit {e['name']}", f"{e['op']} cpu"] = e.get("cpu")
    for number in sorted({j["pass"] for j in run.get("jumps", [])}):
        jumps = [j for j in run["jumps"] if j["pass"] == number]
        out[f"jumps pass {number}", "complete median"] = pct([j["complete"] for j in jumps], 50)
        out[f"jumps pass {number}", "cpu median"] = pct([j.get("cpu") for j in jumps], 50)
    return {k: v for k, v in out.items() if v is not None}


def spread_table(runs: list[tuple[str, dict]]) -> list[str]:
    groups = defaultdict(list)
    for _, run in runs:
        groups[label(run)].append(measures(run))
    lines = ["", "## Spread between equal runs", ""]
    for key, members in groups.items():
        if len(members) < 2:
            continue
        rel = defaultdict(list)
        rows = []
        for where in sorted(set().union(*members)):
            values = [m[where] for m in members if where in m]
            if len(values) < 2:
                continue
            mid = sum(values) / len(values)
            spread = max(values) - min(values)
            if mid > 0:
                rel[where[1]].append(100 * spread / mid)
            rows.append(f"| {where[0]} | {where[1]} | {' / '.join(fmt(v) for v in values)} | {fmt(spread)} "
                        f"| {fmt(100 * spread / mid if mid else None, 0)} % |")
        lines += [f"### {key} ({len(members)} runs)", "",
                  "Median relative spread: " + ", ".join(f"{m} {pct(v, 50):.0f} %" for m, v in sorted(rel.items())), "",
                  "| where | measure | each run | spread | of mean |", "|---|---|---|---:|---:|", *rows, ""]
    return lines


def stage_tables(runs: list[tuple[str, dict]]) -> list[str]:
    lines = ["", "## Stage split (median and slowest frame)", "",
             "view_process is the World view's own _Process; the named stages are inside it; alloc is KB on the main thread.", ""]
    for name, run in runs:
        for r in run.get("routes", []):
            if "stages" not in r or r["name"] not in STAGE_ROUTES or not r["work"]:
                continue
            order = sorted(range(len(r["work"])), key=r["work"].__getitem__)
            lines += [f"### {r['name']} {'warm' if r['warm'] else 'cold'}, {label(run)} ({name})", "",
                      "| frame | work | main CPU | process | render | view_process | stages over 0.5 ms | alloc KB |",
                      "|---|---:|---:|---:|---:|---:|---|---:|"]
            for tag, i in (("median", order[len(order) // 2]), ("slowest", order[-1])):
                st = r["stages"]
                parts = ", ".join(f"{k} {v[i]:.1f}" for k, v in st.items()
                                  if k not in ("view_process", "alloc_kb") and v[i] >= 0.5)
                lines.append(f"| {tag} | {fmt(r['work'][i])} | {fmt(r.get('cpu', [None] * len(r['work']))[i])} "
                             f"| {fmt(r['process'][i])} | {fmt(r['render'][i])} | {fmt(st['view_process'][i])} "
                             f"| {parts or '-'} | {fmt(st['alloc_kb'][i], 0)} |")
            lines.append("")
    return lines


def report(runs: list[tuple[str, dict]]) -> str:
    for name, run in runs:
        if run.get("schema") != SCHEMA:
            raise ValueError(f"{name}: not a {SCHEMA} file: {run.get('schema')}")
    plain = [(n, r) for n, r in runs if not any("stages" in x for x in r.get("routes", []))]
    lines = ["# GUO World tab: benchmark runs", "", *runs_table(runs), *route_tables(plain), *jump_edit_tables(plain),
             *spread_table(plain), *stage_tables(runs)]
    return "\n".join(lines) + "\n"


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("files", nargs="+", help="result files or glob patterns")
    ap.add_argument("--out", type=Path)
    args = ap.parse_args(argv)
    paths = [Path(p) for pattern in args.files for p in (sorted(glob.glob(pattern)) or [pattern])]
    text = report([(p.name, json.loads(p.read_text(encoding="utf-8"))) for p in paths])
    if args.out:
        args.out.write_text(text, encoding="utf-8")
    else:
        print(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
