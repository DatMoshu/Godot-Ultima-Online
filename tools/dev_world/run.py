#!/usr/bin/env python3
"""A ready dev world: a private shard with a populated world, accounts with
finished characters, and a snapshot to reset to.

    launchers\\shard\\dev_world.bat make [--force] [--from DIST]
    launchers\\shard\\dev_world.bat reset
    launchers\\shard\\dev_world.bat status
    launchers\\shard\\dev_world.bat start | stop
    launchers\\shard\\dev_world.bat account lease [--role agent] [--who NAME]
    launchers\\shard\\dev_world.bat account release NAME | account list
    launchers\\shard\\dev_world.bat run "what for" [-- <client args>]

Everything lives in UO_DEVWORLD_DIR (default <workspace>\\dev_world), outside
the checkout: the server copy (shard\\), the snapshot, backups of what a reset
or a remake replaced, the accounts and their passwords (accounts.json) and the
account leases. The server listens on 127.0.0.1:UO_DEVWORLD_PORT only. The
shared shard is not touched: its build is only read.

make needs a server built from this checkout's patches (0028 and 0029):
launchers\\shard\\fetch.bat and build.bat. It seeds the accounts, types the
world generators in as the owner (the list of populate.bat) and saves.
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from guo import client, shard_secrets  # noqa: E402
from guo.config import Config, load_config  # noqa: E402

EXE = "ModernUO.exe" if sys.platform == "win32" else "ModernUO"
SKIP = {"Archives", "Backups", "Logs", "Saves", "Configuration", "temp"}
KEEP_BACKUPS = 3
LEASE_HOURS = 8.0

# launchers/shard/populate.bat types the same list; test_run.py holds them equal.
GENERATORS = (
    "[TelGen", "[MoonGen", "[DoorGen", "[GenerateSpawners Data/Spawns/**/*.json", "[SignGen", "[Decorate",
    "[GenChamps", "[DecorateMag", "[GenStealArties", "[SHTelGen", "[SecretLocGen", "[GenLeverPuzzle",
    "[GenGauntlet", "[GenKhaldun", "[Save",
)

# Silent in a good run: the spawners keep the server busy past the client's patience, and the
# champion and gauntlet generators say nothing. Silence from any other command means it did not run.
QUIET_GENERATORS = ("[GenerateSpawners", "[GenChamps", "[GenGauntlet")

# Character names: the shard refuses digits, and names that start like a rank.
NUMBERS = ("One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve",
           "Thirteen", "Fourteen", "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen", "Twenty")
# role -> (character name word, seed role or None for the setting, row on the plaza)
ROLES = {"agent": ("Courier", None, 0), "gm": ("Warden", "staff", 1), "player": ("Walker", "lane", 2)}

# The street south of the West Britain bank, Felucca.
FACET = 0
PLAZA_X, PLAZA_Y = 1424, 1698
OWNER_AT = (1434, 1696)


class Problem(Exception):
    """Something the person can fix; printed without a traceback."""


def _setting(name: str, default: str) -> str:
    from guo.config import launcher_settings, find_repo_root

    value = os.environ.get(name) or launcher_settings(find_repo_root()).get(name) or default
    return value.strip()


def home(cfg: Config) -> Path:
    configured = _setting("UO_DEVWORLD_DIR", "")
    if configured and "%" not in configured:
        return Path(configured)
    return Path(cfg.workspace_dir) / "dev_world"


def port() -> int:
    return int(_setting("UO_DEVWORLD_PORT", "2600"))


def counts() -> dict[str, tuple[str, int]]:
    """role -> (account prefix, how many), from the settings."""
    found = {}
    for role, plural in (("agent", "AGENT"), ("gm", "GM"), ("player", "PLAYER")):
        prefix = _setting(f"UO_DEVWORLD_{plural}_PREFIX", role)
        number = int(_setting(f"UO_DEVWORLD_{plural}S", "8" if role == "agent" else "4"))
        if not 0 <= number <= len(NUMBERS):
            raise Problem(f"UO_DEVWORLD_{plural}S must be 0 to {len(NUMBERS)}")
        if not prefix.isalnum() or not prefix.isascii():
            raise Problem(f"UO_DEVWORLD_{plural}_PREFIX must be letters and digits")
        found[role] = (prefix, number)
    return found


def read_json(path: Path, default):
    return json.loads(path.read_text(encoding="utf-8")) if path.is_file() else default


def write_private(path: Path, value) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + ".tmp")
    tmp.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")
    try:
        os.chmod(tmp, 0o600)
    except OSError:
        pass
    os.replace(tmp, path)


def accounts(folder: Path, owner: str, owner_password: str) -> list[dict]:
    """The dev world's accounts, making any that are missing; existing passwords stay."""
    path = folder / "accounts.json"
    known = {row["username"]: row for row in read_json(path, [])}
    agent_role = _setting("UO_DEVWORLD_AGENT_ROLE", "staff")
    if agent_role not in ("staff", "lane"):
        raise Problem("UO_DEVWORLD_AGENT_ROLE must be staff or lane")
    rows = [{"username": owner, "password": owner_password, "role": "owner", "kind": "owner",
             "character": "Steward", "x": OWNER_AT[0], "y": OWNER_AT[1]}]
    for kind, (prefix, number) in counts().items():
        word, role, row = ROLES[kind]
        for i in range(number):
            username = f"{prefix}{i + 1:02d}"
            if username.lower() == owner.lower():
                raise Problem(f"the owner account {owner} has the name of a {kind} account")
            old = known.get(username, {})
            rows.append({"username": username, "password": old.get("password") or shard_secrets.generate(),
                         "role": role or agent_role, "kind": kind, "character": f"{word} {NUMBERS[i]}",
                         "x": PLAZA_X + 2 * i, "y": PLAZA_Y + 2 * row})
    write_private(path, rows)
    return rows


def ground(cfg: Config, x: int, y: int) -> int:
    from guo import uomap

    with uomap.open_facet(Path(cfg.client_data), FACET) as facet:
        return facet.read(x // 8, y // 8).land_z[(y % 8) * 8 + (x % 8)]


def manifest(rows: list[dict], heights) -> list[dict]:
    """The seed manifest of patch 0028: exactly its fields."""
    return [{"username": r["username"], "password": r["password"], "role": r["role"], "character": r["character"],
             "facet": FACET, "x": r["x"], "y": r["y"], "z": heights(r["x"], r["y"])} for r in rows]


# --- the server ----------------------------------------------------------------

def listening(number: int) -> bool:
    with socket.socket() as s:
        s.settimeout(0.5)
        return s.connect_ex(("127.0.0.1", number)) == 0


def pid_alive(pid: int, exe: Path) -> bool:
    """True if pid is running and is this copy's server."""
    if sys.platform != "win32":
        try:
            return Path(os.readlink(f"/proc/{pid}/exe")).resolve() == exe.resolve()
        except OSError:
            return False
    out = subprocess.run(["powershell", "-NoProfile", "-Command", f"(Get-Process -Id {int(pid)} -ErrorAction SilentlyContinue).Path"],
                         capture_output=True, text=True).stdout.strip()
    return bool(out) and Path(out).resolve() == exe.resolve()


def running(folder: Path) -> int | None:
    pid = read_json(folder / "server.json", {}).get("pid")
    return pid if pid and pid_alive(pid, folder / "shard" / EXE) else None


def configure(cfg: Config, shard: Path, number: int, total: int) -> None:
    templates = cfg.tools / "modernuo" / "config"
    text = (templates / "modernuo.template.json").read_text(encoding="utf-8")
    text = text.replace("@UO_CLIENT_DATA@", json.dumps(str(cfg.client_data))[1:-1])
    text = text.replace("@UO_SHARD_NAME@", "GUO Dev World").replace("@UO_SHARD_LISTENER@", f"127.0.0.1:{number}")
    conf = json.loads(text)
    # Every account can be on at once from this machine, with room for a person's second window.
    conf.setdefault("settings", {})["accountHandler.maxAccountsPerIP"] = str(max(16, total + 8))
    (shard / "Configuration").mkdir(parents=True, exist_ok=True)
    (shard / "Configuration" / "modernuo.json").write_text(json.dumps(conf, indent=2) + "\n", encoding="utf-8")
    shutil.copyfile(templates / "expansion.json", shard / "Configuration" / "expansion.json")


def install(cfg: Config, folder: Path, source: Path) -> None:
    """A fresh server copy with no world: the build, without its saves and history."""
    if not (source / EXE).is_file():
        raise Problem(f"no built server at {source}; run launchers\\shard\\fetch.bat and build.bat")
    library = source / "Assemblies" / "UOContent.dll"
    if not library.is_file() or b"DevShardSeed" not in library.read_bytes():
        raise Problem(f"the server at {source} was built without the account seeder (patches 0028, 0029); "
                      "run launchers\\shard\\fetch.bat and build.bat from this checkout")
    shard = folder / "shard"
    if shard.exists():
        shutil.rmtree(shard)
    shutil.copytree(source, shard, ignore=lambda d, names: [n for n in names if Path(d) == source and n in SKIP])


def start(cfg: Config, folder: Path, wait_s: float = 240) -> None:
    if running(folder):
        print(f"[dev_world] already running (pid {running(folder)})")
        return
    number = port()
    if listening(number):
        raise Problem(f"something else listens on 127.0.0.1:{number}; set UO_DEVWORLD_PORT")
    shard = folder / "shard"
    if not (shard / EXE).is_file():
        raise Problem("no dev world yet; run: dev_world make")
    env = dict(os.environ, UO_SHARD_SEED_MANIFEST=str((folder / "seed.json").resolve()))
    log = (folder / "server.log").open("w", encoding="utf-8", errors="replace")
    flags = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0) | getattr(subprocess, "CREATE_NO_WINDOW", 0)
    proc = subprocess.Popen([str(shard / EXE)], cwd=str(shard), env=env, stdin=subprocess.DEVNULL, stdout=log,
                            stderr=subprocess.STDOUT, creationflags=flags)
    log.close()
    write_private(folder / "server.json", {"pid": proc.pid, "port": number})
    end = time.monotonic() + wait_s
    while time.monotonic() < end:
        if listening(number):
            print(f"[dev_world] up: pid {proc.pid}, 127.0.0.1:{number}")
            return
        if proc.poll() is not None:
            raise Problem(f"the server exited {proc.returncode} while starting; see {folder / 'server.log'}")
        time.sleep(1)
    raise Problem(f"not listening after {wait_s:.0f} s; see {folder / 'server.log'}")


def stop(folder: Path) -> bool:
    """Ends only this copy's server, by the pid it was started with."""
    pid = running(folder)
    if not pid:
        return False
    if sys.platform == "win32":
        subprocess.run(["taskkill", "/PID", str(pid), "/T", "/F"], capture_output=True)
    else:
        os.kill(pid, 15)
    for _ in range(60):
        if not pid_alive(pid, folder / "shard" / EXE):
            break
        time.sleep(0.5)
    write_private(folder / "server.json", {"port": port()})
    print(f"[dev_world] stopped pid {pid}")
    return True


# --- snapshot and restore ---------------------------------------------------------

def tree_stamp(folder: Path) -> tuple[int, int, float]:
    files = [f for f in folder.rglob("*") if f.is_file()]
    return len(files), sum(f.stat().st_size for f in files), max((f.stat().st_mtime for f in files), default=0.0)


def wait_saved(saves: Path, since: float, quiet_s: float = 8, limit_s: float = 300) -> None:
    """The world is written in the background: wait for files newer than ``since`` that have stopped changing."""
    end = time.monotonic() + limit_s
    last, unchanged = None, time.monotonic()
    while time.monotonic() < end:
        stamp = tree_stamp(saves) if saves.is_dir() else (0, 0, 0.0)
        if stamp != last:
            last, unchanged = stamp, time.monotonic()
        elif stamp[2] > since and time.monotonic() - unchanged >= quiet_s:
            return
        time.sleep(1)
    raise Problem(f"the server wrote no finished save under {saves}")


def back_up(folder: Path, why: str) -> Path | None:
    """Keeps a copy of the current world before something replaces it; the oldest copies go."""
    saves = folder / "shard" / "Saves"
    if not saves.is_dir() or not any(saves.iterdir()):
        return None
    base = folder / "backups"
    target = base / f"{dt.datetime.now():%Y%m%d-%H%M%S-%f}-{why}"
    shutil.copytree(saves, target / "Saves")
    for old in sorted(p for p in base.iterdir() if p.is_dir())[:-KEEP_BACKUPS]:
        shutil.rmtree(old, ignore_errors=True)
    return target


def take_snapshot(folder: Path) -> None:
    saves = folder / "shard" / "Saves"
    fresh, target = folder / "snapshot.new", folder / "snapshot"
    shutil.rmtree(fresh, ignore_errors=True)
    shutil.copytree(saves, fresh / "Saves")
    write_private(fresh / "snapshot.json", {"taken": f"{dt.datetime.now():%Y-%m-%d %H:%M}"})
    shutil.rmtree(target, ignore_errors=True)
    os.replace(fresh, target)


def restore(folder: Path) -> Path | None:
    """The snapshot back in place of the current world, which is backed up first. The server must be stopped."""
    source = folder / "snapshot" / "Saves"
    if not source.is_dir():
        raise Problem("no snapshot yet; run: dev_world make")
    kept = back_up(folder, "before-reset")
    saves = folder / "shard" / "Saves"
    shutil.rmtree(saves, ignore_errors=True)
    shutil.copytree(source, saves)
    return kept


# --- leases ------------------------------------------------------------------------

def lease(folder: Path, role: str, who: str, hours: float = LEASE_HOURS) -> str:
    """Takes a free account of the role; two callers never get the same one (the file is created exclusively)."""
    rows = [r for r in read_json(folder / "accounts.json", []) if r["kind"] == role]
    if not rows:
        raise Problem(f"no {role} accounts; run: dev_world make")
    leases = folder / "leases"
    leases.mkdir(parents=True, exist_ok=True)
    now = time.time()
    for row in rows:
        path = leases / f"{row['username']}.json"
        try:
            old = json.loads(path.read_text(encoding="utf-8"))
        except FileNotFoundError:
            old = None
        except ValueError:
            old = {"until": path.stat().st_mtime + hours * 3600}
        if old is not None:
            if old.get("until", 0) > now:
                continue
            # Expired: whoever renames it away first may take it.
            stale = path.with_suffix(f".stale-{os.getpid()}")
            try:
                os.rename(path, stale)
            except OSError:
                continue
            stale.unlink(missing_ok=True)
        try:
            with path.open("x", encoding="utf-8") as handle:
                json.dump({"who": who, "until": now + hours * 3600}, handle)
        except FileExistsError:
            continue
        return row["username"]
    raise Problem(f"every {role} account is leased; see: dev_world account list")


def release(folder: Path, name: str, who: str | None = None) -> bool:
    path = folder / "leases" / f"{name}.json"
    held = read_json(path, None)
    if held is None:
        return False
    if who and held.get("who") != who:
        raise Problem(f"{name} is leased by {held.get('who')}, not {who}")
    path.unlink()
    return True


def leased(folder: Path) -> dict[str, dict]:
    now = time.time()
    found = {}
    for path in sorted((folder / "leases").glob("*.json")) if (folder / "leases").is_dir() else []:
        held = read_json(path, {})
        if held.get("until", 0) > now:
            found[path.stem] = held
    return found


# --- commands ------------------------------------------------------------------------

def client_env(cfg: Config, password: str) -> dict[str, str]:
    env = client.environment(cfg)
    env.update({"UO_SHARD_HOST": "127.0.0.1", "UO_SHARD_PORT": str(port()), "GUO_ACCOUNT_PASSWORD": password})
    return env


def populate(cfg: Config, folder: Path, owner: dict) -> None:
    args = ["--play", "--autologin", "--account", owner["username"], "--character", owner["character"]]
    for command in GENERATORS:
        args += ["--shard-command", command]
    log = folder / "populate.log"
    print(f"[dev_world] generating the world (a few minutes); log {log}")
    with log.open("w", encoding="utf-8", errors="replace") as out:
        code = subprocess.run(client.command(cfg, "dev_world: generate the world", args, display=client.LOGIC),
                              env=client_env(cfg, owner["password"]), stdout=out, stderr=subprocess.STDOUT,
                              timeout=2400).returncode
    silent = unexpected_silence(log.read_text(encoding="utf-8", errors="replace"))
    if silent is None:
        raise Problem(f"the client did not type every world generator (exit {code}); see {log}")
    if silent:
        raise Problem(f"no answer to {', '.join(silent)}; see {log}")


def unexpected_silence(log: str) -> list[str] | None:
    """Commands that should have answered and did not; None when not every command was typed."""
    typed = re.findall(r"^\[GUO\] shard command: (\[.*?)\s*$", log, re.M)
    if not set(GENERATORS) <= set(typed):
        return None
    silent = re.findall(r'^\[GUO\] shard command: no reply to "(.*)"\.\s*$', log, re.M)
    return [c for c in silent if not c.startswith(QUIET_GENERATORS)]


def cmd_make(cfg: Config, source: Path, force: bool) -> None:
    folder = home(cfg)
    if (folder / "snapshot").is_dir() and not force:
        raise Problem(f"a dev world already exists in {folder}; reset restores it, make --force builds a new one")
    stop(folder)
    kept = back_up(folder, "before-make")
    if kept:
        print(f"[dev_world] the old world is kept in {kept}")
    path, _ = shard_secrets.ensure(cfg.workspace_dir)
    secret = cfg.shard_owner_password or shard_secrets.read(path)[shard_secrets.OWNER_KEY]
    began = time.monotonic()
    install(cfg, folder, source)
    rows = accounts(folder, cfg.shard_owner, secret)
    write_private(folder / "seed.json", manifest(rows, lambda x, y: ground(cfg, x, y)))
    configure(cfg, folder / "shard", port(), len(rows))
    start(cfg, folder)
    try:
        since = time.time()
        populate(cfg, folder, rows[0])
        wait_saved(folder / "shard" / "Saves", since)
    finally:
        stop(folder)
    take_snapshot(folder)
    print(f"[dev_world] made in {time.monotonic() - began:.0f} s: {len(rows)} accounts, snapshot taken. "
          "Start it with: dev_world start")


def cmd_reset(cfg: Config) -> None:
    folder = home(cfg)
    began = time.monotonic()
    was_up = stop(folder)
    kept = restore(folder)
    if was_up:
        start(cfg, folder)
    print(f"[dev_world] reset in {time.monotonic() - began:.1f} s" + (f"; what was there is kept in {kept}" if kept else ""))


def cmd_status(cfg: Config) -> None:
    folder = home(cfg)
    print(f"[dev_world] folder   : {folder}")
    pid = running(folder)
    print(f"[dev_world] server   : {f'running, pid {pid}' if pid else 'stopped'} (127.0.0.1:{port()})")
    taken = read_json(folder / "snapshot" / "snapshot.json", {}).get("taken")
    print(f"[dev_world] snapshot : {taken or 'none (run: dev_world make)'}")
    rows = read_json(folder / "accounts.json", [])
    by_kind = {kind: sum(r["kind"] == kind for r in rows) for kind in ("owner", "agent", "gm", "player")}
    print(f"[dev_world] accounts : " + ", ".join(f"{n} {k}" for k, n in by_kind.items()))
    print(f"[dev_world] passwords: {folder / 'accounts.json'} (never printed)")
    for name, held in leased(folder).items():
        print(f"[dev_world] leased   : {name} by {held.get('who')}")


def cmd_run(cfg: Config, what: str, role: str, who: str, display: str, extra: list[str]) -> int:
    folder = home(cfg)
    if not running(folder):
        raise Problem("the dev world is not running; run: dev_world start")
    name = lease(folder, role, who)
    try:
        row = next(r for r in read_json(folder / "accounts.json", []) if r["username"] == name)
        args = ["--play", "--autologin", "--account", name, "--character", row["character"], *extra]
        print(f"[dev_world] {name} leased for {who}: {what}", flush=True)
        return subprocess.call(client.command(cfg, what, args, who=who, display=display),
                               env=client_env(cfg, row["password"]))
    finally:
        release(folder, name)


def main(argv: list[str] | None = None) -> int:
    argv = sys.argv[1:] if argv is None else argv
    split = argv.index("--") if "--" in argv else len(argv)
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    sub = ap.add_subparsers(dest="command", required=True)
    make = sub.add_parser("make")
    make.add_argument("--force", action="store_true", help="build anew over an existing dev world (it is backed up)")
    make.add_argument("--from", dest="source", type=Path, help="built ModernUO Distribution (default UO_SHARD_DIST)")
    for name in ("reset", "status", "start", "stop"):
        sub.add_parser(name)
    account = sub.add_parser("account").add_subparsers(dest="action", required=True)
    take = account.add_parser("lease")
    take.add_argument("--role", choices=["agent", "gm", "player"], default="agent")
    take.add_argument("--who", default=os.environ.get("UO_AGENT_NAME") or "agent")
    take.add_argument("--hours", type=float, default=LEASE_HOURS)
    give = account.add_parser("release")
    give.add_argument("name")
    give.add_argument("--who")
    account.add_parser("list")
    run = sub.add_parser("run")
    run.add_argument("what")
    run.add_argument("--role", choices=["agent", "gm", "player"], default="agent")
    run.add_argument("--who", default=os.environ.get("UO_AGENT_NAME") or "agent")
    run.add_argument("--display", choices=client.DISPLAYS, default=client.HIDDEN)
    args = ap.parse_args(argv[:split])
    try:
        cfg = load_config()
        folder = home(cfg)
        if args.command == "make":
            cmd_make(cfg, (args.source or cfg.shard_dist).resolve(), args.force)
        elif args.command == "reset":
            cmd_reset(cfg)
        elif args.command == "status":
            cmd_status(cfg)
        elif args.command == "start":
            start(cfg, folder)
        elif args.command == "stop":
            if not stop(folder):
                print("[dev_world] not running")
        elif args.command == "run":
            return cmd_run(cfg, args.what, args.role, args.who, args.display, argv[split + 1:])
        elif args.action == "lease":
            print(lease(folder, args.role, args.who, args.hours))
        elif args.action == "release":
            print("[dev_world] released" if release(folder, args.name, args.who) else "[dev_world] was not leased")
        else:
            for name, held in leased(folder).items():
                print(f"{name}\t{held.get('who')}")
        return 0
    except (Problem, OSError, subprocess.TimeoutExpired) as error:
        print(f"[dev_world] FAILED: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
