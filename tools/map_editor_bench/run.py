#!/usr/bin/env python3
"""Measure the World tab on the shared map-editor course: one arm, one pace, one zoom per run.

    python tools/map_editor_bench/run.py --arm shipped --pace shipped --zoom 1.0 --out FOLDER --cover-screen
    python tools/map_editor_bench/run.py --arm optimised --pace open --zoom 0.4 --round 2 --out FOLDER --cover-screen
    python tools/map_editor_bench/run.py --arm shipped --stages --routes pan-britain --out FOLDER --cover-screen

It builds the C# for the arm (``shipped`` is the project's own Debug build, ``optimised``
the same with ``-p:Optimize=true``; the two differ only if the project is built to
step through code), records what other programs load the machine
with (on Linux it first waits for mains power, little other load and a cool
processor; see linux_load), starts the pinned Godot editor with the benchmark flag (the driver is
godot/GUO/addons/guo_editor/MapBench), and writes one result file,
``guo-map-editor-bench/2``. Edits go to a world project this run makes: a new folder
holding one marker file with a random token, which the driver checks before it
changes a window or a cell (it refuses any other project). Its export is checked
against the install (``--judge``), then deleted.
The window covers the primary screen and stays on top for several minutes, without
taking the keyboard, so Windows needs ``--cover-screen``: say that nobody is working
there.

Exit codes: 0 the result file is complete (and the judge, if given, found no
wrong tile); 1 incomplete or a check failed; 2 the editor could not run.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import secrets
import shutil
import subprocess
import sys
import threading
import time
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE))

import linux_load  # noqa: E402
from guo import load_config  # noqa: E402
from guo.build import build_client  # noqa: E402
from guo.process import build_child_env, no_activate  # noqa: E402
from guo.uomap import facet_files  # noqa: E402

SCHEMA = "guo-map-editor-bench/2"
# The names the driver knows them by (MapBench/BenchSafety.cs).
MARKER = "guo-map-bench.token"
FRAME_LISTS = ("x", "y", "drawn", "cpu", "cpu_inside", "observer", "interval", "land", "statics")
LINUX = sys.platform.startswith("linux")
TIMEOUT_S = 1200
PHASES = ("routes", "latency-check", "jumps", "edits", "pictures")


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def git(root: Path, *args: str) -> str:
    r = subprocess.run(["git", "-C", str(root), *args], capture_output=True, text=True)
    return r.stdout.strip() if r.returncode == 0 else ""


def revision(root: Path) -> str:
    head = git(root, "rev-parse", "HEAD")
    dirty = git(root, "status", "--porcelain", "--untracked-files=normal", "--", "godot", "tools")
    return f"{head}{'-dirty' if dirty else ''}" if head else "unknown"


def gpu_now() -> dict | None:
    """The first NVIDIA card's load and memory in use, or None where nvidia-smi is not there."""
    try:
        r = subprocess.run(["nvidia-smi", "-i", "0", "--query-gpu=utilization.gpu,memory.used",
                            "--format=csv,noheader,nounits"], capture_output=True, text=True, timeout=5)
        util, used = (float(v) for v in r.stdout.strip().split(","))
        return {"util_percent": util, "memory_used_mb": used}
    except (OSError, ValueError, subprocess.SubprocessError):
        return None


def other_engines(own: set[int]) -> list[str]:
    """Other game or editor programs running now (their names only)."""
    try:
        import psutil
    except ImportError:
        return []
    names = []
    for p in psutil.process_iter(["name"]):
        name = (p.info["name"] or "").lower()
        if p.pid not in own and name.startswith(("godot", "guo", "uoeras", "centred", "client.exe", "orionuo")):
            names.append(name)
    return sorted(names)


def cpu_seconds() -> dict[int, tuple[str, float]]:
    """pid -> (name, processor seconds so far) for every process we may look at."""
    try:
        import psutil
    except ImportError:
        return {}
    out = {}
    for p in psutil.process_iter(["name", "cpu_times"]):
        times = p.info["cpu_times"]
        if times:
            out[p.pid] = (p.info["name"] or "?", times.user + times.system)
    return out


def top_others(before: dict, after: dict, own: set[int], seconds: float, count: int = 5) -> list[str]:
    """The programs that used the most processor time over the run, other than this run's: "name share%"."""
    try:
        import psutil
        cores = psutil.cpu_count() or 1
    except ImportError:
        return []
    used: dict[str, float] = {}
    for pid, (name, total) in after.items():
        if pid in own or pid == 0:
            continue
        start = before.get(pid, (name, 0.0))[1]
        used[name] = used.get(name, 0.0) + max(0.0, total - start)
    ranked = sorted(used.items(), key=lambda kv: kv[1], reverse=True)[:count]
    return [f"{n} {100 * s / max(seconds, 1) / cores:.1f}%" for n, s in ranked if s > 0.5]


class LoadSampler(threading.Thread):
    """Once a second: the machine's processor use that is not this run's, and the graphics card's."""

    def __init__(self, pid: int):
        super().__init__(daemon=True)
        self.pid = pid
        self.stop = threading.Event()
        self.other_cpu: list[float] = []
        self.gpu: list[float] = []
        self.engines: set[str] = set()
        self.own: set[int] = {pid}

    def run(self) -> None:
        try:
            import psutil
        except ImportError:
            return
        cores = psutil.cpu_count() or 1
        seen: dict[int, object] = {}
        psutil.cpu_percent(interval=None)
        while not self.stop.wait(1.0):
            try:
                root = psutil.Process(self.pid)
                tree = [root, *root.children(recursive=True)]
            except psutil.Error:
                continue
            ours = 0.0
            for proc in tree:
                p = seen.setdefault(proc.pid, proc)
                try:
                    ours += p.cpu_percent(interval=None)
                except psutil.Error:
                    pass
            self.other_cpu.append(max(0.0, psutil.cpu_percent(interval=None) - ours / cores))
            g = gpu_now()
            if g:
                self.gpu.append(g["util_percent"])
            self.own.update(p.pid for p in tree)
            self.engines.update(other_engines(self.own))

    def summary(self) -> dict:
        mean = lambda v: round(sum(v) / len(v), 1) if v else None  # noqa: E731
        return {
            "cpu_during": mean(self.other_cpu),
            "cpu_during_max": round(max(self.other_cpu), 1) if self.other_cpu else None,
            "gpu_during_total": mean(self.gpu),
            "other_engines_seen": sorted(self.engines),
        }


def deck_load(gate: dict, during: dict, after: dict) -> dict:
    """``other_load.deck``: what a run on a handheld Linux machine was taken under."""
    return {
        "cpu_before": gate["cpu_before"], "cpu_during": during.get("cpu_during"),
        "cpu_during_max": during.get("cpu_during_max"),
        "gpu_busy_percent": {"before": gate["gpu_busy_percent"], "during": during.get("gpu_during_total")},
        "mains": gate["mains"], "battery_percent": gate["battery_percent"], "battery_status": gate["battery_status"],
        "governor": gate["governor"], "temp_sensors": gate["temp_sensors"],
        "cpu_temp_c": {"before": gate["cpu_temp_c"], "after": after["cpu_temp_c"]},
        "cpu_mhz": {"before": gate.get("cpu_mhz"), "during": during.get("cpu_mhz_during"),
                    "during_min": during.get("cpu_mhz_during_min"), "after": after.get("cpu_mhz")},
        "waited_s": gate["waited_s"], "started_without": gate["started_without"],
    }


def disturbance(deck: dict) -> list[str]:
    """A run beside a build or another measurement does not count."""
    most = deck.get("cpu_during_max")
    if most is None or most <= linux_load.DISTURBED_CPU:
        return []
    return [f"disturbed: other programs used up to {most}% of the processor during the run"]


def load_before() -> dict:
    out: dict = {"cpu_before": None, "gpu_before": None, "other_engines_before": other_engines(set())}
    try:
        import psutil
        out["cpu_before"] = psutil.cpu_percent(interval=3)
    except ImportError:
        pass
    g = gpu_now()
    if g:
        out["gpu_before"] = g["util_percent"]
        out["gpu_memory_used_mb_before"] = g["memory_used_mb"]
    return out


def expected_counts(course: dict, args: argparse.Namespace) -> dict:
    """What a complete result holds, from the course and the phases asked for."""
    phases = set(args.phases.split(","))
    names = [r["name"] for r in course["routes"] if not args.routes or r["name"] in args.routes.split(",")]
    return {
        "routes": len(names) * args.passes if "routes" in phases else 0,
        "latency": course["latency_samples_per_route"],
        "jumps": len(course["jumps"]["cells"]) * course["jumps"]["passes"] if "jumps" in phases else 0,
        "edits": [e["name"] for e in course["edits"]] if "edits" in phases else [],
        "pictures": 3 if "pictures" in phases else 0,
    }


def fresh_project(run_dir: Path) -> tuple[Path, str]:
    """A new, empty world project folder for one run, marked with a random token. Never an existing one."""
    project = run_dir / "world"
    project.mkdir(exist_ok=False)
    token = secrets.token_hex(16)
    (project / MARKER).write_text(token, encoding="utf-8")
    return project, token


def completeness(result: dict, want: dict, pictures: list[Path]) -> list[str]:
    """Why a result is not complete, the driver's own reasons first; empty when it is."""
    problems = list(result.get("problems", []))
    if result.get("schema") != SCHEMA:
        problems.append(f"schema {result.get('schema')!r}")
    if not result.get("complete") and not problems:
        problems.append("the driver did not finish")
    routes = result.get("routes", [])
    if len(routes) != want["routes"]:
        problems.append(f"{len(routes)} routes, expected {want['routes']}")
    for r in routes:
        tag = f"{r['name']} {r['pass']}"
        frames = len(r["t"])
        if frames == 0 or any(len(r.get(k, ())) != frames for k in FRAME_LISTS):
            problems.append(f"{tag}: frame lists empty or uneven")
        if len(r["latency"]) < want["latency"]:
            problems.append(f"{tag}: {len(r['latency'])} latency samples, at least {want['latency']} wanted")
    jumps = result.get("jumps", [])
    if len(jumps) != want["jumps"]:
        problems.append(f"{len(jumps)} jumps, expected {want['jumps']}")
    unseen = sum(1 for j in jumps if j.get("visible") is None)
    if unseen:
        problems.append(f"{unseen} jumps without a visible time")
    edits = result.get("edits", [])
    for name in want["edits"]:
        ops = {e["op"]: e for e in edits if e["name"] == name}
        missing = [op for op in ("do", "undo", "redo") if not ops.get(op, {}).get("changed") or ops[op].get("visible") is None]
        if missing:
            problems.append(f"edit {name}: {', '.join(missing)} missing, changed nothing or never visible")
    if len(pictures) < want["pictures"]:
        problems.append(f"{len(pictures)} pictures, expected {want['pictures']}")
    return problems


def judge(cfg, run_dir: Path, judge_script: Path, keep_export: bool) -> dict:
    """Export the edited world project as map files and have the judge compare every tile."""
    export = run_dir / "export"
    tool = HERE.parent / "world" / "run.py"
    r = subprocess.run([sys.executable, str(tool), "export", "--project", str(run_dir / "world"), "--out", str(export)],
                       capture_output=True, text=True, env={**os.environ, "UO_CLIENT_DATA": str(cfg.client_data)})
    (run_dir / "export.log").write_text(r.stdout + r.stderr, encoding="utf-8")
    if r.returncode != 0:
        return {"ok": False, "why": f"world export failed (exit {r.returncode}); see export.log"}
    report = run_dir / "judge.json"
    r = subprocess.run([sys.executable, str(judge_script), str(cfg.client_data), str(export), "--out", str(report)],
                       capture_output=True, text=True, env={**os.environ, "GUO_TOOLS": str(HERE.parent)})
    (run_dir / "judge.log").write_text(r.stdout + r.stderr, encoding="utf-8")
    if not keep_export:
        shutil.rmtree(export, ignore_errors=True)
    wrong = json.loads(report.read_text(encoding="utf-8")).get("wrong") if report.is_file() else None
    return {"ok": r.returncode == 0 and wrong == 0, "wrong_tiles": wrong, "judge_sha256": sha256(judge_script)}


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--arm", choices=("shipped", "optimised", "old"), required=True,
                    help="old: an earlier commit, built as shipped; reported, not scored")
    ap.add_argument("--pace", choices=("shipped", "open"), default="shipped")
    ap.add_argument("--zoom", type=float, default=1.0, help="screen pixels per art pixel: 1.0, 0.5 or 0.4")
    ap.add_argument("--out", type=Path, required=True, help="evidence folder, outside the checkout")
    ap.add_argument("--course", type=Path, default=HERE / "course-deck-2.json")
    ap.add_argument("--passes", type=int, default=2, help="route passes: the first is cold, later ones warm")
    ap.add_argument("--routes", default="", help="only these routes (comma list)")
    ap.add_argument("--phases", default=",".join(PHASES), help=f"of {','.join(PHASES)}")
    ap.add_argument("--stages", action="store_true", help="also record where each frame's time goes (timers add cost)")
    ap.add_argument("--round", type=int, default=1)
    ap.add_argument("--order", default="", help="this run's place in the comparison order, for example ABBA-2")
    ap.add_argument("--seed", type=int, default=20261228)
    ap.add_argument("--no-build", action="store_true", help="the assembly already matches the arm")
    ap.add_argument("--revision", default="", help="the commit measured, when the tree is not a git checkout")
    ap.add_argument("--instrument", default="", help="the commit of the benchmark itself, when it differs")
    ap.add_argument("--no-gate", action="store_true", help="Linux: do not wait for mains power, little load and a cool processor")
    ap.add_argument("--cover-screen", action="store_true",
                    help="Windows: the window may cover the primary screen, on top of everything, for the whole run")
    ap.add_argument("--judge", type=Path, help="the correctness script (judge_map.py): ORIGINAL RESULT [--out]")
    ap.add_argument("--keep-export", action="store_true", help="keep the exported map files (about 200 MB)")
    args = ap.parse_args(argv)

    cfg = load_config()
    project = cfg.godot_project
    course_bytes = args.course.read_bytes()
    course = json.loads(course_bytes.decode("utf-8"))
    if args.zoom not in course["zooms"]:
        ap.error(f"--zoom is one of {course['zooms']}")
    unknown = set(args.phases.split(",")) - set(PHASES)
    if unknown:
        ap.error(f"unknown phase {', '.join(sorted(unknown))}")
    if not LINUX and not args.cover_screen:
        ap.error("the window will cover the primary screen, on top of everything, until the run ends. Give --cover-screen "
                 "if nobody is working there, or measure on another machine (DECK.md)")

    stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
    name = f"{args.arm}-{args.pace}-z{args.zoom:.1f}-r{args.round}" + ("-stages" if args.stages else "")
    out = args.out.resolve()
    if out.is_relative_to(cfg.root):
        ap.error(f"--out {out} is inside the checkout; give an evidence folder outside it")
    run_dir = out / f"{name}_{stamp}"
    run_dir.mkdir(parents=True, exist_ok=False)
    # The course as this run reads it, so an edit to the file mid-run cannot mix two courses in one result.
    course_copy = run_dir / "course.json"
    course_copy.write_bytes(course_bytes)

    facet = int(course["facet"])
    files = [p for p in facet_files(cfg.client_data, facet) if p.is_file()]
    if len(files) != 3:
        print(f"[bench] FAILED: facet {facet} files missing in the client data")
        return 2
    hashes = {p.name: sha256(p) for p in files}

    if not args.no_build:
        try:
            build_client(cfg, optimize=True if args.arm == "optimised" else None)
        except subprocess.CalledProcessError:
            print("[bench] FAILED: the C# does not build")
            return 2

    world, token = fresh_project(run_dir)
    cmd = [str(cfg.godot_console_exe), "--editor", "--path", str(project), "--audio-driver", "Dummy", "--",
           "--guo-editor-map-bench", str(run_dir), "--guo-bench-course", str(course_copy),
           "--guo-bench-arm", args.arm, "--guo-bench-pace", args.pace, "--guo-bench-zoom", f"{args.zoom}",
           "--guo-bench-passes", str(args.passes), "--guo-bench-seed", str(args.seed),
           "--guo-bench-phases", args.phases + (",stages" if args.stages else ""),
           "--guo-bench-project", str(world), "--guo-bench-token", token]
    if args.cover_screen:
        cmd += ["--guo-bench-cover-screen", "1"]
    if args.routes:
        cmd += ["--guo-bench-routes", args.routes]

    env = build_child_env()
    env["MSBUILDDISABLENODEREUSE"] = "1"
    env["UO_WORLD_PROJECT"] = str(world)
    project_godot = project / "project.godot"
    before_text = project_godot.read_bytes()
    if LINUX:
        gate = linux_load.wait_quiet(0 if args.no_gate else linux_load.WAIT_S)
        before = {"cpu_before": gate["cpu_before"], "gpu_before": gate["gpu_busy_percent"]}
        print(f"[bench] start    : other load {gate['cpu_before']}%, processor {gate['cpu_temp_c']} C, mains {gate['mains']}, "
              f"waited {gate['waited_s']} s" + (f"; without: {', '.join(gate['started_without'])}" if gate["started_without"] else ""))
    else:
        gate, before = None, load_before()
    usage_before, clock_before = cpu_seconds(), time.monotonic()
    print(f"[bench] {name}: starting the editor")
    started = datetime.now(timezone.utc)
    sampler = None
    code: int | None = None
    try:
        with (run_dir / "editor.log").open("w", encoding="utf-8", errors="replace") as log:
            proc = subprocess.Popen(cmd, stdout=log, stderr=subprocess.STDOUT, env=env, **no_activate())
            sampler = linux_load.Sampler(os.getpid()) if LINUX else LoadSampler(proc.pid)
            sampler.start()
            try:
                code = proc.wait(timeout=TIMEOUT_S)
            except subprocess.TimeoutExpired:
                proc.kill()
                print(f"[bench] FAILED: the editor still ran after {TIMEOUT_S} s; stopped it")
                return 2
    except OSError as ex:
        print(f"[bench] FAILED: could not start {cmd[0]}: {ex}")
        return 2
    finally:
        if sampler:
            sampler.stop.set()
            sampler.join(timeout=10)
        if project_godot.read_bytes() != before_text:
            project_godot.write_bytes(before_text)

    top = top_others(usage_before, cpu_seconds(), (sampler.own if sampler else set()) | {os.getpid()},
                     time.monotonic() - clock_before)
    result_path = run_dir / "result.json"
    if not result_path.is_file():
        print(f"[bench] FAILED: no result (editor exit {code}); see {run_dir / 'editor.log'}")
        return 1
    result = json.loads(result_path.read_text(encoding="utf-8"))
    pictures = sorted((run_dir / "pictures").glob("*.png"))
    problems = completeness(result, expected_counts(course, args), pictures)
    optimised = result.get("view", {}).get("assembly_optimized")
    # A commit from before the switch still builds Debug without the optimiser.
    if optimised is not (args.arm == "optimised" or "GuoStepThrough" in (project / "GUO.csproj").read_text(encoding="utf-8")):
        problems.append(f"arm {args.arm} ran an assembly with JIT optimisation {optimised}")

    log_text = (run_dir / "editor.log").read_text(encoding="utf-8", errors="replace")
    errors = [ln for ln in log_text.splitlines() if ln.startswith(("ERROR:", "SCRIPT ERROR:", "USER ERROR:"))]

    load = {**before, **(sampler.summary() if sampler else {}), "top_other_processes": top}
    if gate:
        load["deck"] = deck_load(gate, sampler.summary() if sampler else {}, linux_load.state())
        problems += disturbance(load["deck"])
        if gate["started_without"]:
            result.setdefault("notes", []).append(f"started after {gate['waited_s']} s without: {', '.join(gate['started_without'])}")
    if args.instrument:
        result["instrument"] = args.instrument
    if LINUX and not str(result.get("machine", {}).get("driver") or "").strip():
        result.setdefault("machine", {})["driver"] = linux_load.driver_version()
    result.update({
        "revision": args.revision or revision(cfg.root),
        "round": args.round,
        "order": args.order,
        "started_utc": started.isoformat(timespec="seconds"),
        "other_load": load,
        "map": hashes,
        "course_sha256": sha256(course_copy),
        "editor_exit": code,
        "editor_errors": errors[:20],
        "editor_error_count": len(errors),
    })
    if args.judge and "edits" in args.phases.split(","):
        result["correctness"] = judge(cfg, run_dir, args.judge.resolve(), args.keep_export)
        if not result["correctness"]["ok"]:
            problems.append(f"correctness: {result['correctness']}")

    result["problems"] = problems
    result["complete"] = not problems
    final = out / f"guo_map-editor-bench_{name}_result_{stamp}.json"
    final.write_text(json.dumps(result, separators=(",", ":")), encoding="utf-8")
    result_path.unlink()
    for p in pictures:
        shutil.copyfile(p, out / f"guo_map-editor-bench_{name}_{p.stem.replace('_', '-')}_{stamp}.png")
    shutil.rmtree(run_dir / "pictures", ignore_errors=True)

    print(f"[bench] result   : {final}")
    print(f"[bench] other load: cpu {load.get('cpu_before')}% before, {load.get('cpu_during')}% during; gpu {load.get('gpu_before')}% before")
    if args.judge and "correctness" in result:
        print(f"[bench] judge    : {result['correctness']}")
    if errors:
        print(f"[bench] editor log: {len(errors)} error line(s), first: {errors[0]}")
    for p in problems:
        print(f"[bench] PROBLEM  : {p}")
    print(f"[bench] {'complete' if not problems else 'NOT complete'}")
    return 0 if not problems else 1


if __name__ == "__main__":
    sys.exit(main())
