#!/usr/bin/env python3
"""Put one commit of GUO on a Steam Deck (or another Linux PC with ssh), run one measurement there and fetch it.

    python tools/map_editor_bench/deck.py --rev REV --remote-dir DIR --out FOLDER
    python tools/map_editor_bench/deck.py --rev REV --remote-dir DIR --out FOLDER --pace open --zoom 0.5 --round 2

See DECK.md beside this file. The Deck's address, user and key come from the project's own UO_DECK_* settings
(launchers/_shared/config.local.bat); nothing about them is written into a result.

The measured commit is built on the Deck with this checkout's benchmark (the ``INSTRUMENT`` folders) laid over it,
so every commit is measured with the same instrument. ``--no-overlay`` uses the commit's own.
"""

from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import os
import shlex
import subprocess
import sys
import tarfile
import io
import time
from datetime import datetime
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE))

from guo import load_config  # noqa: E402

INSTRUMENT = ("godot/GUO/addons/guo_editor/MapBench", "tools/map_editor_bench")
# Without these a commit cannot be measured: the editor starts the benchmark from the plugin.
HOOK_FILE, HOOK_TEXT = "godot/GUO/addons/guo_editor/GuoEditorPlugin.cs", "EditorMapBench"
PLUGIN_DLL = "external/cuoapi/cuoapi.dll"  # below the upstream folder; a build needs it
BUILD_TIMEOUT_S = 900
RUN_TIMEOUT_S = 600  # a run stays under 6 minutes; the start gate may add 3


def load_module(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def git(root: Path, *args: str, check: bool = True) -> str:
    r = subprocess.run(["git", "-C", str(root), *args], capture_output=True, text=True)
    if check and r.returncode != 0:
        raise SystemExit(f"[deck] git {' '.join(args)} failed: {r.stderr.strip()}")
    return r.stdout.strip()


def instrument_files(root: Path) -> dict[str, bytes]:
    """path -> bytes of this checkout's benchmark, tracked and new files alike (never __pycache__)."""
    names = git(root, "ls-files", "--cached", "--others", "--exclude-standard", "--", *INSTRUMENT).splitlines()
    return {n: (root / n).read_bytes() for n in sorted(set(names)) if (root / n).is_file() and "__pycache__" not in n}


def build_key(rev: str, arm: str, overlay: dict[str, bytes]) -> str:
    h = hashlib.sha1(f"{rev} {arm}".encode())
    for name, data in overlay.items():
        h.update(name.encode() + b"\0" + data)
    return h.hexdigest()[:10]


def changed_instrument(root: Path, rev: str, tool_head: str) -> list[str]:
    """Benchmark files the measured commit changes itself, which this checkout's copies would replace."""
    base = git(root, "merge-base", rev, tool_head, check=False)
    if not base:
        return []
    return git(root, "diff", "--name-only", base, rev, "--", *INSTRUMENT).splitlines()


def shell_path(path: str) -> str:
    """A folder on the Deck as a POSIX shell takes it, a leading ~ included."""
    if path == "~" or path.startswith("~/"):
        return '"$HOME"' + shlex.quote(path[1:]) if len(path) > 1 else '"$HOME"'
    return shlex.quote(path)


def run_script(bench: str, build: str, tag: str, settings: dict, run_args: list[str], session_env: str) -> str:
    """The script the Deck runs: the session's display, the project's settings as environment, then run.py."""
    lines = ["#!/usr/bin/env bash", "set -u", f". {shlex.quote(bench)}/env.sh",
             session_env.strip().rstrip(";"),
             "unset WAYLAND_DISPLAY  # X11 through Xwayland for both programs, as the comparison's rules say"]
    lines += [f"export {key}={value}" for key, value in settings.items()]
    lines += [f"cd {shlex.quote(build)}",
              "python3 tools/map_editor_bench/run.py " + " ".join(shlex.quote(a) for a in run_args),
              'echo "BENCH-EXIT $?"']
    return "\n".join(lines) + "\n"


class Remote:
    def __init__(self, deck, sd):
        self.deck, self.sd = deck, sd

    def sh(self, script: str, timeout: int = 60, check: bool = True, retries: int = 3) -> str:
        for attempt in range(retries):
            try:
                return self.deck.ssh(script, timeout=timeout, check=check, quiet=True)
            except subprocess.TimeoutExpired:
                if attempt + 1 >= retries:
                    raise
                time.sleep(5)
        return ""

    def put_tar(self, dest: str, files: dict[str, bytes], mode: int = 0o644) -> None:
        def add(tf: tarfile.TarFile) -> None:
            for name, data in files.items():
                self.sd.add_bytes(tf, name, data, mode)
        self.deck.stream_tar(dest, add, timeout=300, what=f"{len(files)} files")

    def put_commit(self, root: Path, rev: str, dest: str) -> None:
        archive = subprocess.Popen(["git", "-C", str(root), "archive", "--format=tar", rev], stdout=subprocess.PIPE)
        put = subprocess.run(["ssh", *self.deck.opts(), self.deck.target, f"mkdir -p {shlex.quote(dest)} && tar -xf - -C {shlex.quote(dest)}"],
                             stdin=archive.stdout, capture_output=True, timeout=600)
        archive.wait()
        if archive.returncode or put.returncode:
            raise SystemExit(f"[deck] could not send {rev[:8]}: {put.stderr.decode('utf-8', 'replace')[-300:]}")

    def fetch(self, remote_folder: str, local: Path, retries: int = 3) -> None:
        r = None
        for attempt in range(retries):
            try:
                r = subprocess.run(["ssh", *self.deck.opts(), self.deck.target, f"tar -C {shlex.quote(remote_folder)} -cf - ."],
                                   capture_output=True, timeout=600)
                break
            except subprocess.TimeoutExpired:
                if attempt + 1 >= retries:
                    raise
                time.sleep(5)
        assert r is not None
        if r.returncode:
            raise SystemExit(f"[deck] could not fetch the result: {r.stderr.decode('utf-8', 'replace')[-300:]}")
        local.mkdir(parents=True, exist_ok=True)
        with tarfile.open(fileobj=io.BytesIO(r.stdout)) as tf:
            tf.extractall(local, filter="data")


def ensure_build(remote: Remote, cfg, args, rev: str, overlay: dict, bench: str) -> str:
    """The commit's tree with the instrument over it, built and imported on the Deck. Reused when unchanged."""
    build = f"{bench}/builds/{rev[:8]}-{args.arm}-{build_key(rev, args.arm, overlay)}"
    if "yes" in remote.sh(f"test -f {shlex.quote(build)}/.built && echo yes || true"):
        print(f"[deck] build    : {rev[:8]} {args.arm} is already built")
        return build
    dll = cfg.sources / "ClassicUO" / PLUGIN_DLL
    if not dll.is_file():
        raise SystemExit(f"[deck] {dll} is missing; run launchers\\pipeline\\00_bootstrap.bat first")
    print(f"[deck] build    : sending {rev[:8]} and building it")
    remote.put_commit(cfg.root, rev, build)
    remote.put_tar(build, {f"sources/ClassicUO/{PLUGIN_DLL}": dll.read_bytes()})
    if overlay:
        remote.put_tar(build, overlay)
    optimise = " -p:Optimize=true" if args.arm == "optimised" else ""
    script = (f"set -u; . {shlex.quote(bench)}/env.sh; cd {shlex.quote(build)} || exit 2; "
              f"export UO_BUILD_DIR={shlex.quote(bench)}/out; "  # or the import writes a folder named with backslashes
              f"dotnet build godot/GUO/GUO.csproj -nologo -v:q{optimise} > build.log 2>&1 || {{ grep -E 'error|rror\\(s\\)' build.log | head -20; exit 3; }}; "
              "timeout 600 \"$GODOT\" --headless --audio-driver Dummy --path godot/GUO --import > import.log 2>&1 || { tail -20 import.log; exit 4; }; "
              ": > .built; echo built")
    r = remote.sh(script, timeout=BUILD_TIMEOUT_S, check=False)
    if "built" not in r:
        raise SystemExit(f"[deck] the build failed:\n{r}")
    return build


def local_command(command: str, wait_s: int) -> None:
    """Runs a command on this PC (taking a lock on the Deck, say), again while it fails, at most wait_s seconds."""
    until = time.monotonic() + wait_s
    while True:
        r = subprocess.run(command, shell=True, capture_output=True, text=True)
        if r.returncode == 0:
            return
        if time.monotonic() >= until:
            raise SystemExit(f"[deck] '{command}' still fails after {wait_s} s: {(r.stdout + r.stderr).strip()[-300:]}")
        print(f"[deck] waiting  : {(r.stdout + r.stderr).strip()[-120:]}")
        time.sleep(15)


class Lock:
    """--before-run and --after-run around everything that loads the Deck: a build there spoils another one's measurement."""

    def __init__(self, before: str, after: str, wait_s: int) -> None:
        if before:
            local_command(before, wait_s)
        self.after = after

    def release(self) -> None:
        """Once, as soon as the Deck is quiet again."""
        after, self.after = self.after, ""
        if after:
            subprocess.run(after, shell=True)


def finish_result(cfg, args, out: Path) -> int:
    """Checks the fetched run on this PC: the judge, when asked; returns 0 when the result is complete."""
    results = sorted(out.glob("guo_map-editor-bench_*_result_*.json"))
    if len(results) != 1:
        print(f"[deck] FAILED: {len(results)} result files in {out}")
        return 1
    result = json.loads(results[0].read_text(encoding="utf-8"))
    problems = result.setdefault("problems", [])
    run_dirs = [d for d in out.iterdir() if d.is_dir() and (d / "world").is_dir()]
    if args.judge and "edits" in args.phases.split(","):
        bench = load_module("map_editor_bench_run", HERE / "run.py")
        # The judge compares the Deck's edited world with the PC's client data: they must be the same bytes.
        theirs = result.get("map", {})
        ours = {p.name: bench.sha256(p) for p in bench.facet_files(cfg.client_data, 0) if p.is_file()}
        if not run_dirs:
            result["correctness"] = {"ok": False, "why": "the run's world project was not fetched"}
        elif theirs != ours:
            result["correctness"] = {"ok": False, "why": "the client data differs between this PC and the Deck"}
        else:
            result["correctness"] = bench.judge(cfg, run_dirs[0], args.judge.resolve(), keep_export=False)
        if not result["correctness"]["ok"]:
            problems.append(f"correctness: {result['correctness']}")
    result["complete"] = not problems
    results[0].write_text(json.dumps(result, separators=(",", ":")), encoding="utf-8")
    load = result.get("other_load", {}).get("deck", {})
    print(f"[deck] result   : {results[0]}")
    print(f"[deck] load     : other cpu {load.get('cpu_before')}% before, {load.get('cpu_during')}% during; "
          f"mains {load.get('mains')}, temp {load.get('cpu_temp_c')}, governor {load.get('governor')}")
    if "correctness" in result:
        print(f"[deck] judge    : {result['correctness']}")
    for p in problems:
        print(f"[deck] PROBLEM  : {p}")
    return 1 if problems else 0


def parse(argv: list[str] | None) -> argparse.Namespace:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--rev", default="HEAD", help="the commit to measure")
    ap.add_argument("--remote-dir", default=os.environ.get("UO_DECK_BENCH_DIR", ""),
                    help="the benchmark folder on the Deck (or UO_DECK_BENCH_DIR)")
    ap.add_argument("--out", type=Path, help="evidence folder on this PC; a run gets its own folder in it")
    ap.add_argument("--arm", choices=("shipped", "optimised", "old"), default="shipped")
    ap.add_argument("--pace", choices=("shipped", "open"), default="shipped")
    ap.add_argument("--zoom", type=float, default=1.0)
    ap.add_argument("--round", type=int, default=1)
    ap.add_argument("--order", default="")
    ap.add_argument("--course", type=Path, default=HERE / "course-deck-2.json")
    ap.add_argument("--judge", type=Path, help="judge_map.py, run on this PC on the fetched world")
    ap.add_argument("--passes", type=int, default=2)
    ap.add_argument("--routes", default="")
    ap.add_argument("--phases", default="routes,latency-check,jumps,edits,pictures")
    ap.add_argument("--no-gate", action="store_true", help="do not wait for mains power, little load and a cool processor")
    ap.add_argument("--no-overlay", action="store_true", help="measure with the commit's own benchmark files")
    ap.add_argument("--build-only", action="store_true", help="put the commit on the Deck and build it, then stop")
    ap.add_argument("--before-run", default="", help="command on this PC before anything loads the Deck, the build included (a lock, say); retried")
    ap.add_argument("--after-run", default="", help="command on this PC as soon as the run is over, also after a failure")
    ap.add_argument("--wait", type=int, default=600, help="seconds to keep retrying --before-run")
    ap.add_argument("--keep-remote", action="store_true", help="keep the run's folder on the Deck")
    args = ap.parse_args(argv)
    if not args.remote_dir:
        ap.error("--remote-dir (or UO_DECK_BENCH_DIR): the benchmark folder on the Deck")
    if not args.build_only and not args.out:
        ap.error("--out: an evidence folder outside the checkout")
    if args.judge and not args.judge.is_file():
        ap.error(f"--judge {args.judge}: no such file")
    return args


def main(argv: list[str] | None = None) -> int:
    args = parse(argv)
    cfg = load_config()
    if args.out and args.out.resolve().is_relative_to(cfg.root):
        raise SystemExit("[deck] --out is inside the checkout; give an evidence folder outside it")
    sd = load_module("guo_steamdeck", HERE.parent / "steamdeck" / "run.py")
    deck = sd.Deck(cfg)
    deck.require()
    remote = Remote(deck, sd)

    rev = git(cfg.root, "rev-parse", "--verify", f"{args.rev}^{{commit}}")
    tool_head = git(cfg.root, "rev-parse", "HEAD")
    hook = git(cfg.root, "show", f"{rev}:{HOOK_FILE}", check=False)
    if HOOK_TEXT not in hook:
        raise SystemExit(f"[deck] {rev[:8]} has no benchmark hook in its editor plugin: it must contain work/map-editor-bench")
    overlay = {} if args.no_overlay else instrument_files(cfg.root)
    dirty = bool(git(cfg.root, "status", "--porcelain", "--", *INSTRUMENT))
    instrument = "" if args.no_overlay else f"{tool_head}{'-dirty' if dirty else ''}"
    if overlay:
        changed = changed_instrument(cfg.root, rev, tool_head)
        if changed:
            print(f"[deck] WARNING  : {rev[:8]} changes these benchmark files; this checkout's copies replace them: {', '.join(changed)}")

    lock = Lock(args.before_run, args.after_run, args.wait)
    try:
        return measure(args, cfg, sd, remote, rev, overlay, instrument, lock)
    finally:
        lock.release()


def measure(args: argparse.Namespace, cfg, sd, remote: Remote, rev: str, overlay: dict[str, bytes], instrument: str,
            lock: Lock) -> int:
    """Builds the commit on the Deck if it is not there yet, runs the course and fetches the result."""
    bench = remote.sh(f"cd {shell_path(args.remote_dir)} && pwd").strip()
    if not bench:
        raise SystemExit("[deck] the benchmark folder is not there on the Deck")
    build = ensure_build(remote, cfg, args, rev, overlay, bench)
    if args.build_only:
        print(f"[deck] built    : {rev[:8]} {args.arm}")
        return 0

    stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
    tag = f"{rev[:8]}-{args.arm}-{args.pace}-z{args.zoom:.1f}-r{args.round}-{stamp}"
    results = f"{bench}/results/{tag}"
    course = args.course.read_bytes()
    remote.put_tar(build, {"bench-course.json": course})
    run_args = ["--arm", args.arm, "--pace", args.pace, "--zoom", f"{args.zoom}", "--round", f"{args.round}",
                "--order", args.order, "--course", "bench-course.json", "--out", results, "--passes", f"{args.passes}",
                "--phases", args.phases, "--no-build", "--revision", rev]
    if instrument:
        run_args += ["--instrument", instrument]
    if args.routes:
        run_args += ["--routes", args.routes]
    if args.no_gate:
        run_args += ["--no-gate"]
    q = shlex.quote
    settings = {
        "UO_CLIENT_DATA": shell_path(cfg.deck_client_data), "UO_CLIENT_VERSION": q(cfg.client_version),
        "GODOT_CONSOLE": '"$GODOT"', "UO_WORKSPACE_DIR": q(f"{bench}/workspace"), "UO_BUILD_DIR": q(f"{bench}/out"),
        "GUO_EDITOR_SCRIPTED": "1", "MSBUILDDISABLENODEREUSE": "1", "PYTHONUNBUFFERED": "1",
    }
    script = run_script(bench, build, tag, settings, run_args, sd.SESSION_ENV)
    remote.put_tar(build, {f"run-{tag}.sh": script.encode()}, mode=0o755)
    log, unit = f"{build}/run-{tag}.log", f"guo-map-bench-{stamp}"

    exit_text = ""
    try:
        print(f"[deck] run      : {tag}")
        remote.sh(f"systemd-run --user --collect --unit={unit} --property=StandardOutput=append:{q(log)} "
                  f"--property=StandardError=append:{q(log)} bash {q(build)}/run-{tag}.sh")
        began, shown = time.monotonic(), ""
        while time.monotonic() - began < RUN_TIMEOUT_S:
            time.sleep(10)
            try:
                text = remote.sh(f"grep -E '^\\[bench\\]|^BENCH-EXIT' {q(log)} | tail -8", timeout=30, check=False, retries=1)
            except subprocess.TimeoutExpired:
                continue  # a slow connection; the run goes on
            fresh = [ln for ln in text.splitlines() if ln and ln not in shown]
            for line in fresh:
                print(f"         {line}")
            shown += text
            if "BENCH-EXIT" in text:
                exit_text = text
                break
        else:
            print(f"[deck] FAILED: no end after {RUN_TIMEOUT_S} s; stopping it")
            remote.sh(f"systemctl --user stop {unit}", check=False)
    finally:
        lock.release()
    if not exit_text:
        print(remote.sh(f"tail -15 {q(log)}", check=False))
        return 2

    remote_code = exit_text.rsplit("BENCH-EXIT", 1)[1].split()[0]
    if remote_code != "0":
        print(remote.sh(f"tail -15 {q(log)}", check=False))
    if "yes" not in remote.sh(f"test -d {q(results)} && echo yes || true"):
        return 1
    folder = args.out.resolve() / tag
    remote.fetch(results, folder)
    (folder / "deck.log").write_text(remote.sh(f"cat {q(log)}", check=False), encoding="utf-8")
    if not args.keep_remote:
        remote.sh(f"python3 -c 'import shutil,sys; shutil.rmtree(sys.argv[1])' {q(results)}; rm -f {q(log)} {q(build)}/run-{tag}.sh")
    code = finish_result(cfg, args, folder)
    return code if remote_code == "0" else 1


if __name__ == "__main__":
    sys.exit(main())
