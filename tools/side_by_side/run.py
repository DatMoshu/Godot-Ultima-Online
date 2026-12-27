#!/usr/bin/env python3
# SPDX-License-Identifier: BSD-2-Clause
"""ClassicUO and GUO, live, side by side on one monitor, standing in one place.

ab_compare takes a picture of each and quits. This leaves both running, so a
difference can be walked around and looked at from every side:

    launchers\\dev\\side_by_side.bat --monitor FireTV --place britain-street
    launchers\\dev\\side_by_side.bat --at 1602 1591
    launchers\\dev\\side_by_side.bat --list-monitors

ClassicUO takes the left half of the monitor on the owner account; GUO takes
the right half on the first of UO_SHARD_GM_ACCOUNTS, because the shard drops
one of two logins on one account. The shard is pinned to daylight.

Nothing types into ClassicUO's window. Its character is put on the tile
first, by a short GUO pass that logs in as that same character, says [go and
quits; ClassicUO then logs itself in (-autologin) and comes up already there.
GUO, on its GM account, is sent to the tile with --shard-command.

    launchers\\dev\\side_by_side.bat --cuo-only --at 5401 629

starts ClassicUO alone, placed the same way, and leaves it running for a
scenario: a GUO run on the same tile that says "renderdump NAME" makes
ClassicUO write build/render_dump/NAME/cuo.json at the same moment, the
reference a render_diff step compares against.

ClassicUO is built, configured and driven by tools/ab_compare, whose code this
reuses rather than copies, so the two tools cannot drift apart.
"""

from __future__ import annotations

import argparse
import ctypes
import hashlib
import importlib.util
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
from ctypes import wintypes
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from guo import load_config  # noqa: E402
from guo import client  # noqa: E402


def _load_ab():
    path = Path(__file__).resolve().parents[1] / "ab_compare" / "run.py"
    spec = importlib.util.spec_from_file_location("ab_compare_run", path)
    module = importlib.util.module_from_spec(spec)
    # dataclasses looks the module up by name while it runs.
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


ab = _load_ab()


# --- monitors ---------------------------------------------------------------


class _DisplayDevice(ctypes.Structure):
    _fields_ = [
        ("cb", wintypes.DWORD),
        ("DeviceName", wintypes.WCHAR * 32),
        ("DeviceString", wintypes.WCHAR * 128),
        ("StateFlags", wintypes.DWORD),
        ("DeviceID", wintypes.WCHAR * 128),
        ("DeviceKey", wintypes.WCHAR * 128),
    ]


class _MonitorInfoEx(ctypes.Structure):
    _fields_ = [
        ("cbSize", wintypes.DWORD),
        ("rcMonitor", wintypes.RECT),
        ("rcWork", wintypes.RECT),
        ("dwFlags", wintypes.DWORD),
        ("szDevice", wintypes.WCHAR * 32),
    ]


def _friendly_names() -> dict[str, str]:
    """PnP id (e.g. AMZ0000) -> the name the monitor reports (e.g. FireTV)."""
    out = subprocess.run(
        [
            "powershell",
            "-NoProfile",
            "-Command",
            "Get-CimInstance -Namespace root\\wmi -ClassName WmiMonitorID | "
            "ForEach-Object { ([Text.Encoding]::ASCII.GetString($_.UserFriendlyName)).Trim([char]0) "
            "+ '|' + $_.InstanceName }",
        ],
        capture_output=True,
        text=True,
    ).stdout
    names = {}
    for line in out.splitlines():
        if "|" in line:
            name, instance = line.split("|", 1)
            parts = instance.split("\\")
            if len(parts) > 1:
                names[parts[1].upper()] = name.strip()
    return names


def monitors() -> list[dict]:
    """Every monitor: its name, PnP id, and rectangle in desktop pixels."""
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    user32.SetProcessDPIAware()
    names = _friendly_names()
    found: list[dict] = []

    @ctypes.WINFUNCTYPE(
        wintypes.BOOL, wintypes.HMONITOR, wintypes.HDC, ctypes.POINTER(wintypes.RECT), wintypes.LPARAM
    )
    def each(hmon, _hdc, _rect, _lparam):
        info = _MonitorInfoEx()
        info.cbSize = ctypes.sizeof(info)
        user32.GetMonitorInfoW(hmon, ctypes.byref(info))
        dev = _DisplayDevice()
        dev.cb = ctypes.sizeof(dev)
        user32.EnumDisplayDevicesW(info.szDevice, 0, ctypes.byref(dev), 1)
        # \\?\DISPLAY#AMZ0000#... -> AMZ0000
        pnp = dev.DeviceID.split("#")[1].upper() if "#" in dev.DeviceID else ""
        r = info.rcWork
        found.append(
            {
                "device": info.szDevice,
                "pnp": pnp,
                "name": names.get(pnp, pnp or info.szDevice),
                "primary": bool(info.dwFlags & 1),
                "work": (r.left, r.top, r.right - r.left, r.bottom - r.top),
            }
        )
        return True

    user32.EnumDisplayMonitors(None, None, each, 0)
    return found


def pick_monitor(query: str | None) -> dict:
    all_monitors = monitors()
    if not query:
        return next(m for m in all_monitors if m["primary"])
    q = query.lower()
    for m in all_monitors:
        if q in m["name"].lower() or q == m["pnp"].lower() or q in m["device"].lower():
            return m
    listing = ", ".join(m["name"] for m in all_monitors)
    sys.exit(f"[sbs] no monitor matches {query!r}; there are: {listing}")


# --- the two clients -----------------------------------------------------------

# The window frame and title bar Windows adds around a client area of the size
# asked for; a half left this much short keeps both whole on the monitor.
FRAME_W, FRAME_H = 16, 40


def dump_dir(cfg) -> Path:
    """Where both clients write a render dump when "renderdump" is said."""
    return cfg.build / "render_dump"


def cuo_has_dump(cfg, strict: bool = False) -> bool:
    """Whether the ClassicUO build carries the injected render dump."""
    dll = cfg.upstream_build / "cuo.dll"
    if not dll.exists():
        return False
    contents = dll.read_bytes()
    return b"RenderDumpInjected" in contents and (not strict or "capture_schema".encode("utf-16-le") in contents)


def start_cuo(cfg, character: str, x: int, y: int, w: int, h: int,
              label: str | None = None, zoom: float | None = None,
              shot_spec: str | None = None) -> subprocess.Popen:
    config_dir = cfg.build / "side_by_side" / label if label and zoom is not None else None
    conf = ab.write_cuo_config(cfg, character, (w, h), config_dir=config_dir)
    if config_dir:
        write_json(conf / "Profiles" / "default.json", {
            "game_window_size": {"X": w, "Y": h},
            "game_window_position": {"X": 0, "Y": 0},
            "default_scale": zoom,
        })
    settings_path = conf / "settings.json"
    settings = json.loads(settings_path.read_text(encoding="utf-8"))
    settings["window_position"] = {"X": x, "Y": y}
    settings_path.write_text(json.dumps(settings, indent=2), encoding="utf-8")

    log = cfg.build / "side_by_side" / (f"{label}.cuo.log" if label else "cuo.log")
    log.parent.mkdir(parents=True, exist_ok=True)
    # ClassicUO echoes its login arguments. Strict evidence comes from the
    # dump and the shot trace, so keep its raw console out of the evidence.
    with (open(os.devnull, "w") if shot_spec else log.open("w", encoding="utf-8", errors="replace")) as output:
        env = {
            **os.environ,
            "FNA_GRAPHICS_ENABLE_HIGHDPI": "1",
            "__COMPAT_LAYER": "HighDpiAware",
            "GUO_RENDER_DUMP_DIR": str(dump_dir(cfg)),
        }
        if shot_spec:
            env["GUO_SHOT_DUMP"] = shot_spec
            env["GUO_SHOT_VARIANT"] = "cuo"
        return subprocess.Popen([
            str(cfg.upstream_exe),
            "-settings", str(settings_path),
            "-username", cfg.shard_owner,
            "-password", cfg.shard_owner_password,
            "-ip", cfg.shard_host,
            "-port", str(cfg.shard_port),
            "-autologin", "true",
            "-skiploginscreen",
            "-lastcharactername", character,
            "-music", "false",
        ], cwd=str(cfg.upstream_build), stdout=output, stderr=subprocess.STDOUT, env=env)


def guo_home(cfg, account: str, character: str) -> Path:
    """A client home of GUO's own for this run, drawing with ClassicUO's profile.

    The GM account's saved profile is whatever its last probe left, usually a
    640x480 world view. Rather than change it, GUO gets a home here with the
    profile ClassicUO was just given, so both draw the same view with the same
    gumps. The decode cache is the real one, joined in, so start-up stays warm.
    """
    home = cfg.build / "side_by_side" / "guohome"
    home.mkdir(parents=True, exist_ok=True)

    real = Path(os.environ["LOCALAPPDATA"]) / "GUO" / "settings.json"
    if real.exists():
        shutil.copyfile(real, home / "settings.json")

    cache = home / "cache"
    if not cache.exists():
        subprocess.run(["cmd", "/c", "mklink", "/J", str(cache), str(cfg.cache_dir)],
                       check=True, capture_output=True)

    source = ab.guo_profiles_dir(cfg) / character
    dest = home / "Data" / "Profiles" / account / cfg.shard_name / account.capitalize()
    dest.mkdir(parents=True, exist_ok=True)
    for f in ("profile.json", "gumps.xml", "macros.xml", "skillsgroups.xml"):
        if (source / f).exists():
            shutil.copyfile(source / f, dest / f)
    return home


def start_guo(cfg, go: str, character: str, x: int, y: int, w: int, h: int) -> subprocess.Popen:
    if not cfg.shard_gm_accounts:
        sys.exit("[sbs] GUO needs an account of its own: set UO_SHARD_GM_ACCOUNTS")
    account = cfg.shard_gm_accounts[0]
    home = guo_home(cfg, account, character)
    log = cfg.build / "side_by_side" / "guo.log"
    log.parent.mkdir(parents=True, exist_ok=True)
    return subprocess.Popen(
        client.command(cfg, "side_by_side: GUO beside ClassicUO", [
            "--play",
            "--stay",
            "--focus",  # a person takes this one over
            # Beside ClassicUO, so the Classic look, whatever look is saved.
            "--postfx", "off",
            "--cache-dir", str(home / "cache"),
            "--account", account,
            "--password", cfg.shard_gm_password,
            "--character", account.capitalize(),
            "--window-position", f"{x},{y}",
            "--window-size", f"{w},{h}",
            "--shard-command", f"[globallight {ab.DAYLIGHT}",
            "--shard-command", go,
        ], display=client.VISIBLE, own_profile=True),
        stdout=log.open("w", encoding="utf-8", errors="replace"),
        stderr=subprocess.STDOUT,
        env={**ab.guo_environment(cfg), "GUO_RENDER_DUMP_DIR": str(dump_dir(cfg))},
    )


def child_pids(pid: int) -> list[int]:
    """godot-console starts the real Godot as a child, and that owns the window."""
    out = subprocess.run(
        [
            "powershell",
            "-NoProfile",
            "-Command",
            f"(Get-CimInstance Win32_Process -Filter 'ParentProcessId={pid}').ProcessId",
        ],
        capture_output=True,
        text=True,
    ).stdout
    return [int(s) for s in out.split() if s.isdigit()]


def wait_window(pid: int, name: str, children: bool = False, timeout: float = 90):
    deadline = time.time() + timeout
    while time.time() < deadline:
        for p in [pid, *(child_pids(pid) if children else [])]:
            hwnd = ab.find_window(p)
            if hwnd:
                return hwnd
        time.sleep(1.0)
    raise RuntimeError(f"{name} never showed a window")


def place_window(hwnd, rect: tuple[int, int, int, int]) -> None:
    """Put the whole window, frame and all, on rect.

    Neither client can be trusted to land on another monitor by itself:
    ClassicUO pulled a negative window_position back onto the primary one.
    """
    _c, _w, user32 = ab._win32()
    user32.ShowWindow(hwnd, 9)  # SW_RESTORE
    x, y, w, h = rect
    # SWP_NOZORDER | SWP_NOACTIVATE
    user32.SetWindowPos(hwnd, 0, x, y, w, h, 0x0004 | 0x0010)


def place_scenario(place, character: str, facet: int | None = None) -> dict:
    """The scripted run that walks one named character onto the place.

    It logs in with upstream's own autologin switches, never through the
    login gump: a generated shard password is longer than the gump's 16
    characters, and --play's typed login cuts it short. `--character` is
    forwarded as `-lastcharactername`, the same switch ClassicUO is given,
    so both clients enter that character and not whichever the account
    lists first.
    """
    where = {"x": place.x, "y": place.y, "tolerance": 3, **({} if place.z is None else {"z": place.z})}
    if facet is not None:
        where["map"] = facet
    return {
        "id": "world.place_owner",
        "title": f"Put {character} on {place.go[4:]} for ClassicUO",
        "surface": "client",
        "requires": {"shard": "dev", "account": "$account", "build": "debug"},
        "timeouts": {"step_s": 60, "run_s": 300},
        "steps": [
            {"id": "launch", "say": f"Log {character} in.", "timeout_s": 240,
             "do": {"kind": "launch",
                    "args": ["--scratch-profile", "--autologin", "--account", "$account",
                             "--password", "$password", "--character", character],
                    "settings": {"autologin": True}},
             "expect": {"scene": "GameScene", "within_s": 120}},
            {"id": "settle", "say": "Wait for the world.", "do": {"kind": "wait", "seconds": 4}},
            {"id": "light", "say": "Pin the shard to daylight.",
             "do": {"kind": "chat", "text": f"[globallight {place.light}"}},
            {"id": "go", "say": "Go to the place.", "do": {"kind": "chat", "text": place.go},
             "expect": {"world.position": where, "within_s": 20}},
            {"id": "stand", "say": "Stand there a moment; the shard keeps the spot.",
             "do": {"kind": "wait", "seconds": 2}},
        ],
    }


def witness_scenario(place, label: str) -> dict:
    """A second account stands on the place and says the dump word.

    ClassicUO hears speech near it and writes the dump. Nothing is typed
    into its window. The witness is not the character under test.
    """
    where = {"x": place.x, "y": place.y, "tolerance": 3, **({} if place.z is None else {"z": place.z})}
    return {
        "id": "world.witness_dump",
        "title": f"Say renderdump where {place.go[4:]} is",
        "surface": "client",
        "requires": {"shard": "dev", "account": "$account", "build": "debug"},
        "timeouts": {"step_s": 60, "run_s": 300},
        "steps": [
            {"id": "launch", "say": "Log the witness in.", "timeout_s": 240,
             "do": {"kind": "launch",
                    "args": ["--scratch-profile", "--autologin", "--account", "$account", "--password", "$password"],
                    "settings": {"autologin": True}},
             "expect": {"scene": "GameScene", "within_s": 120}},
            {"id": "settle", "say": "Wait for the world.", "do": {"kind": "wait", "seconds": 4}},
            {"id": "go", "say": "Stand with ClassicUO.", "do": {"kind": "chat", "text": place.go},
             "expect": {"world.position": where, "within_s": 20}},
            {"id": "say", "say": "Ask both clients to dump.",
             "do": {"kind": "chat", "text": f"renderdump {label}"}},
            {"id": "stand", "say": "Leave the line time to arrive.",
             "do": {"kind": "wait", "seconds": 2}},
        ],
    }


def run_dir_from_output(text: str) -> Path | None:
    """The folder the scenario runner prints on its last PASS or FAIL line."""
    for line in reversed(text.splitlines()):
        if line.startswith(("PASS ", "FAIL ")):
            parts = line.split(maxsplit=2)
            if len(parts) == 3:
                return Path(parts[2].strip())
    return None


def client_home_from_log(text: str) -> Path | None:
    """The home whose lastcharacter.json is the character autologin entered."""
    scratch = re.findall(r"scratch home\s*:.*\((.*)\)", text)
    if scratch:
        return Path(scratch[-1].strip())
    homes = re.findall(r"client home\s*:\s*(.*)", text)
    if homes:
        return Path(homes[-1].strip())
    return None


def saved_character(payload, account: str) -> str | None:
    """The LastCharacterName saved for this account, when exactly one row says it."""
    rows = payload if isinstance(payload, list) else [payload] if isinstance(payload, dict) else []
    names = []
    for row in rows:
        if not isinstance(row, dict):
            continue
        name = row.get("LastCharacterName") or row.get("lastCharacterName")
        acct = str(row.get("AccountName") or row.get("accountName") or "")
        if name and acct.lower() == account.lower():
            names.append(str(name))
    unique = list(dict.fromkeys(names))
    if len(unique) == 1:
        return unique[0]
    return None


def player_from_events(path: Path) -> dict | None:
    """The player guo_state reported when the go step's position check passed."""
    last = None
    for line in path.read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        event = json.loads(line)
        if event.get("kind") != "expect" or event.get("step") != "go" or not event.get("ok"):
            continue
        observed = (event.get("detail") or {}).get("observed") or {}
        player = observed.get("world.position")
        if isinstance(player, dict):
            last = player
    return last


def placement_problems(player: dict | None, saved_name: str | None, character: str, place, facet: int | None) -> list[str]:
    """The placing run logged in as someone else, or not on the tile it was sent to."""
    problems = []
    if saved_name != character:
        problems.append(f"placed character {saved_name!r}, requested {character!r}")
    if not isinstance(player, dict) or "serial" not in player:
        problems.append("placement did not report the player serial")
        return problems
    for axis, wanted in (("x", place.x), ("y", place.y)):
        if int(player.get(axis, -10**9)) != int(wanted):
            problems.append(f"placed {axis} {player.get(axis)} != {wanted}")
    if place.z is not None and int(player.get("z", -10**9)) != int(place.z):
        problems.append(f"placed z {player.get('z')} != {place.z}")
    if facet is not None and int(player.get("map", -10**9)) != int(facet):
        problems.append(f"placed facet {player.get('map')} != {facet}")
    return problems


def read_placement(run_dir: Path, character: str, place, account: str, facet: int | None) -> tuple[dict, list[str]]:
    """Who the placing run logged in, and where guo_state said they stood."""
    player = player_from_events(run_dir / "events.jsonl")
    log = (run_dir / "client.log").read_text(encoding="utf-8", errors="replace") if (run_dir / "client.log").is_file() else ""
    home = client_home_from_log(log)
    saved = None
    if home is not None:
        path = home / "Data" / "Profiles" / "lastcharacter.json"
        if path.is_file():
            try:
                saved = saved_character(json.loads(path.read_text(encoding="utf-8")), account)
            except (OSError, ValueError):
                saved = None
    problems = placement_problems(player, saved, character, place, facet)
    placed = {
        "character": character,
        "serial": None if not isinstance(player, dict) else player.get("serial"),
        "map": None if not isinstance(player, dict) else player.get("map"),
        "x": None if not isinstance(player, dict) else player.get("x"),
        "y": None if not isinstance(player, dict) else player.get("y"),
        "z": None if not isinstance(player, dict) else player.get("z"),
    }
    return placed, problems


def observation_problems(dump: dict, placed: dict, who: str = "ClassicUO") -> list[str]:
    """Require the dump's local player and exact position to match placement."""
    problems = tile_problems(dump, placed, who)
    serial = _render_diff().player_serial(dump)
    if serial is None:
        problems.append(f"{who} dump has no unambiguous local player serial")
    elif serial != placed["serial"]:
        problems.append(f"{who} serial {serial} != placed {placed['serial']}")
    name = dump["player"].get("name")
    if name and name != placed.get("character"):
        problems.append(f"{who} player name differs from the placed character")
    return problems


def _render_diff():
    path = Path(__file__).resolve().parents[1] / "render_diff" / "run.py"
    spec = importlib.util.spec_from_file_location("render_diff_tool", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def place_owner(cfg, place, character: str, facet: int | None = None,
                capture: str | None = None, size: tuple[int, int] | None = None) -> tuple[dict, Path]:
    """Put one named character on the place before ClassicUO starts.

    One scripted GUO run on the owner account (tools/scenario_run, with the
    scenario above) says [globallight and [go, checks the position and
    quits. The shard keeps the character where it was left, so ClassicUO
    logs in already standing there and nothing is typed into its window.
    The password reaches the run through its environment, never a file.
    The run is accepted only when that character's saved name, serial and
    exact tile are the ones requested. A miss does not start ClassicUO.
    """
    print(f"[sbs] placing {cfg.shard_owner}/{character} with a scripted GUO run: {place.go}")
    scenario = place_scenario(place, character, facet)
    if capture:
        scenario["steps"][0]["do"]["args"].extend(["--hide-gumps", "--water-style", "classic"])
        scenario["steps"].extend([
            {"id": "settle_capture", "do": {"kind": "wait", "seconds": 8}},
            {"id": "capture", "do": {"kind": "renderdump", "name": capture}, "shot": True},
        ])
    env = {**os.environ,
           "GUO_SCENARIO_ACCOUNT": cfg.shard_owner,
           "GUO_SCENARIO_PASSWORD": cfg.shard_owner_password}
    # The scenario runner normally deletes its temporary home before returning.
    # A kept home lets us read the actual selected character, then clean it up here.
    with tempfile.TemporaryDirectory(prefix="guo-parity-") as home:
        proc = run_scenario(cfg, scenario, f"{capture or 'place_owner'}.scenario.json", env, size, Path(home))
        if proc.returncode != 0:
            sys.exit(f"[sbs] the placing run failed (exit {proc.returncode}); ClassicUO was not started")
        run_dir = run_dir_from_output(proc.stdout or "")
        if run_dir is None or not (run_dir / "events.jsonl").is_file():
            sys.exit("[sbs] the placing run did not name its folder; ClassicUO was not started")
        placed, problems = read_placement(run_dir, character, place, cfg.shard_owner, facet)
    if problems:
        sys.exit("[sbs] placement rejected: " + "; ".join(problems) + "; ClassicUO was not started")
    print(f"[sbs] placed {character} serial {placed['serial']} at facet {placed['map']} "
          f"{placed['x']},{placed['y']},{placed['z']}")
    return placed, run_dir


def stop_process(proc: subprocess.Popen) -> None:
    """End a client and the process tree it started. Nothing is typed into its window."""
    if proc.poll() is None:
        subprocess.run(["taskkill", "/PID", str(proc.pid), "/T", "/F"], capture_output=True)


def wait_for_json(path: Path, timeout: float) -> bool:
    deadline = time.time() + timeout
    while time.time() < deadline:
        if path.is_file():
            try:
                json.loads(path.read_text(encoding="utf-8"))
                return True
            except (OSError, ValueError):
                pass
        time.sleep(0.5)
    return False


def capture_classic(cfg, placed: dict, token: str, cuo: subprocess.Popen) -> tuple[Path, Path]:
    """Read the dump and clean still from ClassicUO's injected shot runner."""
    path = dump_dir(cfg) / token / "cuo.json"
    shot_dir = cfg.build / "side_by_side" / "shots" / token
    trace = shot_dir / "cuo.done"
    still = shot_dir / "cuo_classic.png"
    deadline = time.monotonic() + 120
    while not trace.is_file():
        if cuo.poll() is not None or time.monotonic() >= deadline:
            sys.exit(f"[sbs] ClassicUO did not finish the shot; expected {trace}")
        time.sleep(0.5)
    if not path.is_file() or not still.is_file():
        sys.exit(f"[sbs] ClassicUO did not produce its dump and still; see {trace}")
    problems = observation_problems(_render_diff().load(path), placed)
    if problems:
        sys.exit("[sbs] ClassicUO capture rejected: " + "; ".join(problems))
    return path, still


def run_scenario(cfg, scenario: dict, filename: str, env: dict,
                 size: tuple[int, int] | None = None, home: Path | None = None) -> subprocess.CompletedProcess:
    out = cfg.build / "side_by_side" / filename
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(scenario, indent=2), encoding="utf-8")
    runner = Path(__file__).resolve().parents[1] / "scenario_run" / "run.py"
    command = [sys.executable, str(runner), str(out), "--no-register", "--no-record"]
    if size:
        command.extend(["--size", f"{size[0]}x{size[1]}"])
    if home:
        command.extend(["--home", str(home)])
    proc = subprocess.run(command,
                          env=env, cwd=str(cfg.root), capture_output=True, text=True)
    sys.stdout.write(proc.stdout or "")
    sys.stderr.write(proc.stderr or "")
    return proc


def confirm_cuo(cfg, place, placed, cuo: subprocess.Popen, label: str) -> tuple[Path, Path]:
    """Have a witness request a uniquely labelled dump of ClassicUO's local player."""
    if not cfg.shard_gm_accounts:
        stop_process(cuo)
        sys.exit("[sbs] observing ClassicUO needs UO_SHARD_GM_ACCOUNTS; it was stopped and no reference was written")
    log = cfg.build / "side_by_side" / f"{label}.cuo.log"
    deadline = time.time() + 90
    while time.time() < deadline:
        if log.is_file() and "listening" in log.read_text(encoding="utf-8", errors="replace"):
            break
        if cuo.poll() is not None:
            sys.exit("[sbs] ClassicUO exited before it was listening; no reference was written")
        time.sleep(1)
    else:
        stop_process(cuo)
        sys.exit("[sbs] ClassicUO never listened for renderdump; no reference was written")
    account = cfg.shard_gm_accounts[0]
    proc = run_scenario(cfg, witness_scenario(place, label), f"{label}.witness.scenario.json", {
        **os.environ,
        "GUO_SCENARIO_ACCOUNT": account,
        "GUO_SCENARIO_PASSWORD": cfg.shard_gm_password,
    })
    path = dump_dir(cfg) / label / "cuo.json"
    run_dir = run_dir_from_output(proc.stdout or "")
    if proc.returncode != 0 or run_dir is None or not wait_for_json(path, 30):
        stop_process(cuo)
        sys.exit("[sbs] ClassicUO wrote no observation dump; it was stopped and no reference was written")
    dump = json.loads(path.read_text(encoding="utf-8"))
    problems = observation_problems(dump, placed)
    if problems:
        stop_process(cuo)
        sys.exit("[sbs] ClassicUO is not the placed character: " + "; ".join(problems)
                 + "; it was stopped and no reference was written")
    return path, run_dir


def source_revision(root: Path) -> str:
    proc = subprocess.run(["git", "-C", str(root), "rev-parse", "HEAD"], capture_output=True, text=True)
    return (proc.stdout or "").strip()


def tile_problems(dump: dict, placed: dict, who: str) -> list[str]:
    problems = []
    if type(dump.get("map")) is not int or dump["map"] != placed["map"]:
        problems.append(f"{who} facet {dump.get('map')} != placed {placed['map']}")
    player = dump.get("player") or {}
    for axis in ("x", "y", "z"):
        if type(player.get(axis)) is not int or player[axis] != placed[axis]:
            problems.append(f"{who} {axis} {player.get(axis)} != placed {placed[axis]}")
    return problems


def write_json(path: Path, value: dict) -> None:
    temporary = path.with_name(f".{path.name}.{uuid.uuid4().hex}.tmp")
    temporary.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")
    temporary.replace(path)


def sha256(path: Path) -> str:
    with path.open("rb") as contents:
        return hashlib.file_digest(contents, "sha256").hexdigest()


def reference_folder(cfg, name: str) -> Path:
    if not re.fullmatch(r"[A-Za-z0-9_-]+", name):
        sys.exit("[sbs] reference name must contain only letters, digits, _ and -")
    return dump_dir(cfg) / name


def capture_view(dump: dict, client: str) -> tuple[dict, float]:
    viewport, zoom = dump.get("viewport"), dump.get("zoom")
    if (dump.get("capture_schema") != 1 or not isinstance(viewport, dict)
            or any(type(viewport.get(key)) is not int or viewport[key] <= 0 for key in ("w", "h"))
            or type(zoom) not in (int, float) or not math.isfinite(zoom) or zoom <= 0):
        raise ValueError(f"{client} dump is missing its runtime viewport or zoom")
    return viewport, zoom


def accept_reference(cfg, name: str, guo_path: Path | None) -> int:
    """Bind the pair collected by a single sequential capture attempt."""
    folder = reference_folder(cfg, name)
    (folder / "identity.json").unlink(missing_ok=True)
    (folder / "diff.md").unlink(missing_ok=True)
    try:
        capture = json.loads((folder / "capture.json").read_text(encoding="utf-8"))
        token = capture["token"]
        if json.loads((folder / "attempt.json").read_text(encoding="utf-8"))["token"] != token:
            sys.exit("[sbs] capture was superseded by a newer attempt")
        files = {"cuo": folder / "cuo.json", "guo": folder / "guo.json"}
        for client, path in files.items():
            if sha256(path) != capture["dumps"][client]["sha256"]:
                sys.exit(f"[sbs] {client} dump changed after capture")
        if guo_path is not None and sha256(guo_path) != capture["dumps"]["guo"]["sha256"]:
            sys.exit("[sbs] GUO dump does not belong to this capture attempt")
        tool = _render_diff()
        cuo, guo = (tool.load(path) for path in files.values())
        if any(dump.get("label") != token or dump.get("client") != client
               for client, dump in zip(files, (cuo, guo))):
            sys.exit("[sbs] dump client or capture label does not match this attempt")
        placed = capture["placement"]
        problems = observation_problems(cuo, placed) + observation_problems(guo, placed, "GUO")
        views = {client: capture_view(dump, client) for client, dump in zip(files, (cuo, guo))}
        cuo_view, cuo_zoom = views["cuo"]
        guo_view, guo_zoom = views["guo"]
        if any(cuo_view[key] != guo_view[key] for key in ("w", "h")) or not math.isclose(cuo_zoom, guo_zoom, abs_tol=1e-5):
            problems.append("runtime viewport size or zoom differs between clients")
        covered = tool.coverage(cuo, guo)
    except (OSError, ValueError, KeyError, TypeError) as error:
        sys.exit(f"[sbs] {name} has no complete capture: {error}")
    if covered["compared"] == 0:
        problems.append("empty comparison coverage")
    if problems:
        sys.exit("[sbs] reference rejected: " + "; ".join(problems))
    report = tool.compare(cuo, guo)
    (folder / "diff.md").write_text("\n".join(report) + "\n", encoding="utf-8")
    counts = _diff_counts(report)
    identity = {
        "source": capture["source"],
        "capture": token,
        "label": name,
        "character": placed.get("character"),
        "serial": placed.get("serial"),
        "facet": placed.get("map"),
        "x": placed.get("x"),
        "y": placed.get("y"),
        "z": placed.get("z"),
        "viewport": {client: view for client, (view, _) in views.items()},
        "zoom": {client: zoom for client, (_, zoom) in views.items()},
        "builds": capture["builds"],
        "dumps": {
            client: {**capture["dumps"][client], "serial": tool.player_serial(dump),
                     "time": dump.get("time"), "facet": dump["map"], "position": dump["player"]}
            for client, dump in zip(files, (cuo, guo))
        },
        "coverage": covered,
        "mismatches": counts,
    }
    write_json(folder / "identity.json", identity)
    print(f"[sbs] bound {folder / 'identity.json'}")
    print(f"[sbs] coverage {covered['compared']}  map {counts['map']}  fields {counts['fields']}  drawn {counts['drawn']}")
    if sum(counts.values()):
        print("[sbs] renderer mismatches remain; the strict threshold was not changed")
        return 1
    return 0


_SECTION = re.compile(r"^## (Map|Fields|Drawn): (\d+)(?: only in ClassicUO, (\d+) only in GUO)?")


def _diff_counts(report: list[str]) -> dict:
    """The same map/field/drawn counts the scenario runner reads out of a report."""
    counts = {"map": 0, "fields": 0, "drawn": 0}
    for line in report:
        match = _SECTION.match(line)
        if match:
            counts[match.group(1).lower()] = int(match.group(2)) + int(match.group(3) or 0)
    return counts


def settle_cuo(hwnd, login_wait: float) -> None:
    """Wait for ClassicUO to log in, then make it fill its window (ab.nudge: no focus, no keys)."""
    time.sleep(login_wait)
    ab.nudge(hwnd)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="side_by_side", description=__doc__.splitlines()[0])
    parser.add_argument("--monitor", default=os.environ.get("UO_COMPARE_MONITOR"),
                        help="monitor name, PnP id or \\\\.\\DISPLAYn (default: primary)")
    parser.add_argument("--place", help="a place from ab_compare, e.g. britain-street")
    parser.add_argument("--at", nargs="+", type=int, metavar="N", help="X Y [Z]")
    parser.add_argument("--character", help="ClassicUO's character (default: GUO's last played)")
    parser.add_argument("--map", type=int, default=None, help="facet the placed character and ClassicUO must be on")
    parser.add_argument("--accept", metavar="NAME", help="bind NAME after both dumps match the verified placement")
    parser.add_argument("--guo", type=Path, help="with --accept: optionally verify a copy of the captured GUO dump")
    parser.add_argument("--login-wait", type=float, default=20.0)
    parser.add_argument("--dump", metavar="LABEL",
                        help="with --cuo-only: capture both clients sequentially for reference LABEL")
    parser.add_argument("--cuo-only", action="store_true",
                        help="start ClassicUO alone on the place and leave it running, for a scenario's renderdump")
    parser.add_argument("--size", nargs=2, type=int, metavar=("W", "H"), default=(1280, 720),
                        help="ClassicUO's window and game window with --cuo-only (default 1280 720, a scenario client's)")
    parser.add_argument("--list-monitors", action="store_true")
    args = parser.parse_args(argv)

    if args.list_monitors:
        for m in monitors():
            x, y, w, h = m["work"]
            print(f"{m['name']:<16} {m['pnp']:<10} {w}x{h} at {x},{y}{'  (primary)' if m['primary'] else ''}")
        return 0

    if args.accept:
        return accept_reference(load_config(), args.accept, args.guo)

    if args.place:
        place = next((p for p in ab.PLACES if p.name == args.place), None)
        if place is None:
            sys.exit(f"[sbs] no place {args.place!r}; there are: {', '.join(p.name for p in ab.PLACES)}")
    elif args.at and len(args.at) in (2, 3):
        x, y, *z = args.at
        place = ab.Place(f"at-{x}-{y}", x, y, z[0] if z else None)
    else:
        sys.exit("[sbs] say where: --place NAME or --at X Y [Z]")
    if args.dump and not args.cuo_only:
        # It used to be typed into ClassicUO's window; nothing types there now.
        sys.exit("[sbs] --dump goes with --cuo-only; "
                 "side by side, say \"renderdump NAME\" in GUO's window and both dump")
    go = place.go

    cfg = load_config()
    token = f"sbs_{uuid.uuid4().hex}"
    if args.dump:
        folder = reference_folder(cfg, args.dump)
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "identity.json").unlink(missing_ok=True)
        write_json(folder / "attempt.json", {"token": token})
        for filename in ("capture.json", "diff.md", "cuo.json", "guo.json"):
            (folder / filename).unlink(missing_ok=True)
    if not cfg.upstream_exe.exists() or not cuo_has_dump(cfg, strict=bool(args.dump)):
        ab.build_cuo(cfg)

    character = args.character or ab.last_played(cfg) or "Guoprobe"
    mon = pick_monitor(args.monitor)
    mx, my, mw, mh = mon["work"]

    if args.cuo_only:
        return cuo_only(cfg, place, character, (mx, my), tuple(args.size), args.login_wait, args.dump, args.map, token)

    half = mw // 2
    left = (mx, my, half, mh)
    right = (mx + half, my, mw - half, mh)
    w, h = half - FRAME_W, mh - FRAME_H
    print(f"[sbs] {mon['name']}: {mw}x{mh} at {mx},{my}; each client about {w}x{h}")
    print(f"[sbs] both to {go[1:]}")

    place_owner(cfg, place, character, args.map)
    cuo = start_cuo(cfg, character, mx, my, w, h)
    print(f"[sbs] ClassicUO (pid {cuo.pid}) on the left, as {cfg.shard_owner}/{character}")
    guo = start_guo(cfg, go, character, mx + half, my, w, h)
    print(f"[sbs] GUO (pid {guo.pid}) on the right, as {cfg.shard_gm_accounts[0]}")

    cuo_hwnd = wait_window(cuo.pid, "ClassicUO")
    place_window(cuo_hwnd, left)
    guo_hwnd = wait_window(guo.pid, "GUO", children=True)
    place_window(guo_hwnd, right)

    settle_cuo(cuo_hwnd, args.login_wait)
    # Both move their own windows as they enter the world (ClassicUO applies
    # the profile's window then), so the places are set again after it.
    time.sleep(args.login_wait / 2)
    place_window(cuo_hwnd, left)
    ab.nudge(cuo_hwnd)
    place_window(guo_hwnd, right)

    print("[sbs] Both in place. Say \"renderdump NAME\" in GUO's window to dump both;")
    print(r"[sbs] compare with: launchers\dev\render_diff.bat NAME")
    print("[sbs] Close either window when done.")
    return 0


def cuo_only(cfg, place, character: str, origin: tuple[int, int], size: tuple[int, int],
             login_wait: float, dump: str | None, facet: int | None, token: str) -> int:
    """ClassicUO alone, standing on the place and listening for "renderdump"; left running.

    The game window is set to the client window's size, which is how GUO
    frames its own, so a scenario's GUO at the same size draws the same part
    of the world. Readiness is printed only after ClassicUO's own dump shows
    the placed character's serial and exact facet, x, y and z. A miss stops
    ClassicUO and writes no reference. Its pid goes to
    build/side_by_side/cuo.pid for whoever stops it.
    """
    w, h = size
    build_paths = {
        "guo": cfg.godot_project / ".godot" / "mono" / "temp" / "bin" / "Debug" / "GUO.dll",
        "cuo": cfg.upstream_build / "cuo.dll",
    }
    source = source_revision(cfg.root)
    builds = {client: sha256(path) for client, path in build_paths.items()} if dump else {}
    if dump and not source:
        sys.exit("[sbs] could not identify the capture checkout")
    placed, guo_run = place_owner(cfg, place, character, facet, token if dump else None, size)
    zoom = None
    shot_spec = None
    if dump:
        guo_path = guo_run / "render_dump" / token / "guo.json"
        guo_dump = _render_diff().load(guo_path)
        problems = observation_problems(guo_dump, placed, "GUO")
        if problems:
            sys.exit("[sbs] GUO capture rejected: " + "; ".join(problems))
        viewport, zoom = capture_view(guo_dump, "GUO")
        w, h = viewport["w"], viewport["h"]
        shots = cfg.build / "side_by_side" / "shots"
        shot_spec = f"{shots};{token};{placed['x']};{placed['y']};{placed['z']};{zoom};hide|wait:1000|say:renderdump {token}|shot:classic"
    cuo = start_cuo(cfg, character, origin[0], origin[1], w, h, token, zoom, shot_spec)
    try:
        hwnd = wait_window(cuo.pid, "ClassicUO")
        if dump:
            cuo_path, cuo_still = capture_classic(cfg, placed, token, cuo)
            folder = reference_folder(cfg, dump)
            if json.loads((folder / "attempt.json").read_text(encoding="utf-8"))["token"] != token:
                sys.exit("[sbs] capture was superseded by a newer attempt")
            if source_revision(cfg.root) != source or any(sha256(path) != builds[client]
                                                         for client, path in build_paths.items()):
                sys.exit("[sbs] source or managed assembly changed while capturing")
            files = {"cuo": cuo_path, "guo": guo_path}
            records = {client: {"sha256": sha256(path), "path": str(path)}
                       for client, path in files.items()}
            for client, path in files.items():
                shutil.copyfile(path, folder / f"{client}.json")
            write_json(folder / "capture.json", {
                "token": token, "source": source, "placement": placed,
                "builds": {client: {"path": str(path), "sha256": builds[client]} for client, path in build_paths.items()},
                "dumps": records, "guo_run": str(guo_run), "cuo_still": str(cuo_still),
            })
        else:
            settle_cuo(hwnd, login_wait)
            confirm_cuo(cfg, place, placed, cuo, token)
    except BaseException:
        stop_process(cuo)
        raise
    (cfg.build / "side_by_side" / "cuo.pid").write_text(str(cuo.pid), encoding="ascii")
    print(f"[sbs] ClassicUO (pid {cuo.pid}) is {character} serial {placed['serial']} "
          f"on facet {placed['map']} {placed['x']},{placed['y']},{placed['z']}, {w}x{h}")
    if dump:
        print(f"[sbs] captured both clients; run --accept {dump} to verify the pair")
    print("[sbs] Close its window, or end that pid, when done.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
