"""Native world-entry gate: one command, one exit code, for "this client gets a player into the world".

It starts a real client (the source launcher, or a packaged GUO.exe) against the dev shard with a scratch profile
and --ui-probe, and passes only when all of these hold:

    1. the client exits 0;
    2. its log says "[GUO] ui probe: ok" (the world, the rendered viewport and the backpack were checked in game);
    3. the client's own log says which caption the OS window carries at each stage:
           [GUO] window title: <caption> stage=login
           [GUO] window title: <caption> stage=world
       and both captions equal the expected one (default "Godot Ultima Online").

The captions come from the client, read back from the OS window at login and at world entry (GameController.LogWindowTitle),
not from sampling the screen. A sampler that polls window captions every 0.15 s runs beside the client as extra
information only: a quick world entry can finish between two samples, so it never gates the verdict.

    python tools/native_probe/run.py --account <lane> --target source
    python tools/native_probe/run.py --account <lane> --target release --exe <path to GUO.exe>
    python tools/native_probe/run.py --self-check   (the verdict rules on canned logs, no client, no shard)

The account must be one of the shard GM lane accounts in the configuration (UO_SHARD_GM_ACCOUNTS); its password is
read from the configuration and handed to the client in its environment, never printed. Take an Org lease on the
account before running it (`org lease take guo-shard-account-<name> --holder <seat> --minutes 30`), release it after.
Outputs go to <build>/native_probe/<UTC stamp>-<target>/ unless --out is given.
"""

from __future__ import annotations

import argparse
import os
import re
import subprocess
import sys
import time
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
from guo import client  # noqa: E402

DEFAULT_CAPTION = "Godot Ultima Online"
STAGES = ("login", "world")
UI_PROBE_OK = re.compile(rb"^\[GUO\] ui probe: ok\s*$", re.M)
TITLE_LINE = re.compile(rb"^\[GUO\] window title: (?P<caption>.*) stage=(?P<stage>login|world) build=(?P<build>debug|release)\s*$", re.M)
# The engine adds this marker to the caption of a debug build; a release build shows the caption as set.
DEBUG_MARKER = " (DEBUG)"


@dataclass
class Verdict:
    passed: bool
    exit_code: int | None
    titles: dict[str, str] = field(default_factory=dict)
    checks: list[tuple[str, bool, str]] = field(default_factory=list)

    def lines(self) -> list[str]:
        out = [f"{'PASS' if ok else 'FAIL'}  {name}: {detail}" for name, ok, detail in self.checks]
        out.append(f"native probe {'PASSED' if self.passed else 'FAILED'}")
        return out


def verdict(log: bytes, exit_code: int | None, expected: str = DEFAULT_CAPTION, timed_out: bool = False) -> Verdict:
    """The pass rules, on the client's log bytes. Pure: no client, no shard, no Windows."""
    titles: dict[str, str] = {}
    builds: dict[str, str] = {}
    for m in TITLE_LINE.finditer(log):
        stage = m["stage"].decode()
        titles.setdefault(stage, m["caption"].decode("utf-8", "replace").strip())
        builds.setdefault(stage, m["build"].decode())

    checks: list[tuple[str, bool, str]] = []
    checks.append(("client exit", exit_code == 0 and not timed_out,
                   "timed out" if timed_out else f"exit {exit_code}"))
    checks.append(("ui probe ok", UI_PROBE_OK.search(log) is not None, "'[GUO] ui probe: ok' in the log"))
    for stage in STAGES:
        got = titles.get(stage)
        want = expected + (DEBUG_MARKER if builds.get(stage) == "debug" else "")
        detail = f"expected '{want}', logged {got!r}" if got is not None else f"no 'window title ... stage={stage}' line in the log"
        checks.append((f"caption at {stage}", got == want, detail))

    passed = all(ok for _, ok, _ in checks)
    return Verdict(passed=passed, exit_code=exit_code, titles=titles, checks=checks)


def self_check() -> int:
    """The verdict rules on canned logs. Exit 0 when every rule behaves as written."""
    good = (b"[GUO] window title: Godot Ultima Online stage=login build=release\r\n"
            b"[GUO] window title: Godot Ultima Online stage=world build=release\r\n"
            b"[GUO] ui probe: ok\r\n")
    debug = (b"[GUO] window title: Godot Ultima Online (DEBUG) stage=login build=debug\r\n"
             b"[GUO] window title: Godot Ultima Online (DEBUG) stage=world build=debug\r\n"
             b"[GUO] ui probe: ok\r\n")
    cases = [
        ("both stages and ui probe ok pass", verdict(good, 0).passed, True),
        ("a wrong world caption fails", verdict(good.replace(
            b"Godot Ultima Online stage=world", b"Something else stage=world"), 0).passed, False),
        ("a debug build passes with the engine's marker", verdict(debug, 0).passed, True),
        ("a debug build without the marker fails", verdict(debug.replace(b" (DEBUG)", b""), 0).passed, False),
        ("a missing world stage fails", verdict(good.replace(
            b"[GUO] window title: Godot Ultima Online stage=world build=release\r\n", b""), 0).passed, False),
        ("no ui probe ok fails", verdict(good.replace(b"[GUO] ui probe: ok", b"[GUO] ui probe: FAIL"), 0).passed, False),
        ("a nonzero exit fails", verdict(good, 1).passed, False),
        ("a timeout fails", verdict(good, None, timed_out=True).passed, False),
        ("a different expected caption fails", verdict(good, 0, expected="Other").passed, False),
    ]
    bad = [name for name, got, want in cases if got != want]
    for name, got, want in cases:
        print(f"{'ok  ' if got == want else 'WRONG'} {name}")
    return 1 if bad else 0


def sample_captions(pids: set[int]) -> set[str]:
    """Window captions of the given processes right now. Windows only; extra information, never the gate."""
    if os.name != "nt":
        return set()
    import ctypes
    from ctypes import wintypes

    user32 = ctypes.WinDLL("user32")
    callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user32.EnumWindows.argtypes = (callback, wintypes.LPARAM)
    user32.GetWindowThreadProcessId.argtypes = (wintypes.HWND, ctypes.POINTER(wintypes.DWORD))
    user32.GetWindowTextW.argtypes = (wintypes.HWND, wintypes.LPWSTR, ctypes.c_int)
    seen: set[str] = set()

    @callback
    def visit(hwnd, _):
        pid = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value in pids:
            buffer = ctypes.create_unicode_buffer(512)
            if user32.GetWindowTextW(hwnd, buffer, len(buffer)):
                seen.add(buffer.value)
        return True

    user32.EnumWindows(visit, 0)
    return seen


def client_command(target: str, exe: Path | None, client_args: list[str]) -> tuple[list[str], Path]:
    # An agent run, but with the title a player sees: that title is what is checked here.
    client_args = client.agent_args("native_probe: check a player's title and first world", [*client_args, "--normal-title"])
    if target == "source":
        return client.wrap(["cmd.exe", "/d", "/c", str(ROOT / "launchers" / "game" / "play.bat"), *client_args]), ROOT
    if exe is None or not exe.is_file():
        raise SystemExit(f"--target release needs --exe pointing at a packaged GUO.exe (got {exe}).")
    return client.wrap([str(exe), *client.engine_args(client.HIDDEN), "--", *client_args]), exe.parent


def client_env(cfg, scratch: Path, name: str, password: str) -> dict[str, str]:
    return dict(
        os.environ,
        GUO_ENGINE_ARGS=" ".join(client.engine_args(client.HIDDEN)),  # play.bat: silent audio driver
        UO_GODOT_HOME=str(cfg.godot_home),
        UO_CLIENT_DATA=str(cfg.client_data),
        UO_CLIENT_VERSION=cfg.client_version,
        UO_SHARD_HOST=cfg.shard_host,
        UO_SHARD_PORT=str(cfg.shard_port),
        UO_SHARD_GM_ACCOUNTS=",".join(cfg.shard_gm_accounts),
        UO_SHARD_GM_PASSWORD=password,
        UO_BUILD_DIR=str(scratch / f"{name}-build"),
        UO_CACHE_DIR=str(scratch / f"{name}-cache"),
        UO_WORKSPACE_DIR=str(scratch / f"{name}-workspace"),
        APPDATA=str(scratch / f"{name}-roaming"),
        LOCALAPPDATA=str(scratch / f"{name}-local"),
    )


def run_client(argv: list[str], cwd: Path, env: dict[str, str], log_path: Path, timeout: float) -> tuple[int | None, bool, set[str]]:
    import psutil

    seen: set[str] = set()
    timed_out = False
    with log_path.open("wb") as log:
        runner = subprocess.Popen(argv, cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT)
        process = psutil.Process(runner.pid)
        try:
            deadline = time.monotonic() + timeout
            while runner.poll() is None:
                if time.monotonic() > deadline:
                    timed_out = True
                    break
                try:
                    pids = {process.pid, *(p.pid for p in process.children(recursive=True))}
                except psutil.NoSuchProcess:
                    break
                seen |= sample_captions(pids)
                time.sleep(0.15)
        finally:
            if runner.poll() is None:
                try:
                    for child in reversed(process.children(recursive=True)):
                        try:
                            child.terminate()
                        except psutil.NoSuchProcess:
                            pass
                except psutil.NoSuchProcess:
                    pass
                runner.terminate()
                try:
                    runner.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    runner.kill()
    return runner.returncode, timed_out, seen


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0], formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--account", help="a shard GM lane account from UO_SHARD_GM_ACCOUNTS")
    parser.add_argument("--target", choices=("source", "release"), default="source",
                        help="source: launchers/game/play.bat in this checkout; release: a packaged GUO.exe (--exe)")
    parser.add_argument("--exe", type=Path, help="the packaged GUO.exe for --target release")
    parser.add_argument("--expect", default=DEFAULT_CAPTION, help=f"the caption at both stages (default '{DEFAULT_CAPTION}')")
    parser.add_argument("--timeout", type=float, default=180.0, help="seconds before the client is stopped and the run fails")
    parser.add_argument("--out", type=Path, help="output folder (default: <build>/native_probe/<UTC stamp>-<target>)")
    parser.add_argument("--password-env", metavar="NAME",
                        help="read the lane password from this environment variable instead of the configuration")
    parser.add_argument("--self-check", action="store_true", help="check the verdict rules on canned logs and exit")
    args = parser.parse_args(argv)

    if args.self_check:
        return self_check()
    if not args.account:
        parser.error("--account is required (a shard GM lane account)")

    from guo.config import load_config

    cfg = load_config()
    if args.account not in cfg.shard_gm_accounts or not cfg.shard_gm_password:
        print(f"The lane account '{args.account}' is not in UO_SHARD_GM_ACCOUNTS, or no GM password is configured.", file=sys.stderr)
        return 2

    stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
    out = args.out or (cfg.build / "native_probe" / f"{stamp}-{args.target}")
    out.mkdir(parents=True, exist_ok=True)
    scratch = out / "scratch"
    scratch.mkdir(exist_ok=True)
    name = "native"

    client_args = ["--account", args.account, "--ui-probe", "--scratch-profile", "--no-focus",
                   "--window-size", "1280,720", "--screenshot-name", name, "--screenshot-dir", str(out)]
    argv_client, cwd = client_command(args.target, args.exe, client_args)
    password = os.environ.get(args.password_env, "") if args.password_env else cfg.shard_gm_password
    env = client_env(cfg, scratch, name, password)
    log_path = out / f"{name}-native.log"

    print(f"native probe: target={args.target} account={args.account} out={out}", flush=True)
    code, timed_out, seen = run_client(argv_client, cwd, env, log_path, args.timeout)
    result = verdict(log_path.read_bytes(), code, expected=args.expect, timed_out=timed_out)

    (out / f"{name}-native.exit").write_text(f"{0 if result.passed else 1}\n")
    (out / "verdict.txt").write_text("\n".join(result.lines()) + "\n")
    for line in result.lines():
        print(line)
    print(f"info  captions sampled beside the client (not the gate): {sorted(seen)}")
    print(f"log   {log_path}")
    return 0 if result.passed else 1


if __name__ == "__main__":
    sys.exit(main())
