"""The one way a tool starts the GUO client: the command line of an agent run.

Every client a tool starts carries ``--agent "who: what for"`` (no splash, no
sound, no focus, a scratch profile, a title that says whose it is), uses the
dummy audio driver, and by default opens on a desktop of its own
(tools/guo/desktop.py). tools/guo/test_client.py fails when a tool builds a
client command any other way.

    command = client.command(cfg, "playtest: walk and talk", ["--play", "--input-probe"])
    subprocess.Popen(command, env=...)

Display modes:
    hidden   picture: real renderer and GPU, nothing on screen (Windows; visible elsewhere)
    logic    Godot --headless: no picture at all, for checks that read no pixels
    visible  an ordinary window that never takes focus (measuring, or a person watches):
             in the world 1920x1080 or what fits, centred on the primary monitor (the login
             screen is the classic small window at that place's top left); with slot and
             count several sit side by side (tools/guo/window.py). A size or position among
             the client's own arguments wins.

light=True is for a run nobody looks at that still needs a renderer: a small window that
draws 12 frames a second, the lowest the client takes (in a scratch profile: the client saves
its frame limit, so --own-profile keeps its own). A run that reads no pixels at all uses logic, which draws nothing.

UO_AGENT_DISPLAY=visible shows hidden runs, to watch one. UO_AGENT_NAME says
who; launchers pass it through.

From a launcher:
    python tools/guo/client.py --what "playtest" [--display hidden] -- <client args>
"""

from __future__ import annotations

import argparse
import os
import subprocess
import sys
from pathlib import Path
from typing import Sequence

if __package__ in (None, ""):
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from guo import window  # noqa: E402
from guo.config import Config, load_config  # noqa: E402

HIDDEN, LOGIC, VISIBLE = "hidden", "logic", "visible"
DISPLAYS = (HIDDEN, LOGIC, VISIBLE)
LIGHT_SIZE, LIGHT_FPS = "640x480", "12"  # 12 is the client's lowest frame limit
_WRAPPER = Path(__file__).resolve().with_name("desktop.py")


def label(what: str, who: str | None = None) -> str:
    """The "who: what for" text --agent asks for."""
    who = (who or os.environ.get("UO_AGENT_NAME") or "agent").replace(":", "-").strip()
    what = " ".join(what.split())
    if not what:
        raise ValueError("say what the run is for")
    return f"{who}: {what}"


def display_mode(requested: str) -> str:
    if requested not in DISPLAYS:
        raise ValueError(f"display must be one of {', '.join(DISPLAYS)}: {requested!r}")
    override = (os.environ.get("UO_AGENT_DISPLAY") or "").strip().lower()
    # Watching a hidden run is the override's job; it never takes a picture away.
    if requested == HIDDEN and override == VISIBLE:
        return VISIBLE
    if requested == HIDDEN and sys.platform != "win32":
        return VISIBLE
    return requested


def agent_args(what: str, user_args: Sequence[str] = (), *, who: str | None = None, sound: bool = False,
               own_profile: bool = False) -> list[str]:
    """The client's arguments: --agent and the overrides, then the tool's own.

    A tool keeps the login it had: without --autologin among its arguments the
    client is told not to log in by itself. own_profile is for a tool that
    prepares a client home of its own, or measures against a saved profile.
    """
    user_args = [str(a) for a in user_args]
    args = ["--agent", label(what, who)]
    if "--autologin" not in user_args:
        args.append("--no-autologin")
    if sound:
        args.append("--sound")
    if own_profile:
        args.append("--own-profile")
    return args + user_args


def wrap(command: Sequence[str], display: str = HIDDEN) -> list[str]:
    """``command`` as it has to be started for the display mode (--headless is the caller's)."""
    if display_mode(display) == HIDDEN:
        return [sys.executable, "-I", str(_WRAPPER), "--", *map(str, command)]
    return [str(part) for part in command]


def engine_args(display: str, sound: bool = False) -> list[str]:
    """Engine flags of an agent run; they go before the ``--``."""
    args = ["--headless"] if display_mode(display) == LOGIC else []
    # A movie keeps its sound track under the dummy driver; only a test of the
    # speakers themselves leaves it off.
    if not sound:
        args += ["--audio-driver", "Dummy"]
    return args


def command(cfg: Config, what: str, user_args: Sequence[str] = (), *, who: str | None = None,
            display: str = HIDDEN, engine: Sequence[str] = (), exe: Path | str | None = None,
            project: Path | str | None = None, sound: bool = False, speakers: bool = False,
            own_profile: bool = False, light: bool = False, slot: int = 0, count: int = 1) -> list[str]:
    """The whole command of a client started by a tool.

    ``exe`` without ``project`` is an exported client. ``engine`` goes before
    the ``--``. ``sound`` unmutes the client; ``speakers`` also lets it be heard,
    which only a test of the audio output itself wants. ``slot`` of ``count`` is
    this client's place when several are visible at once.
    """
    user_args = [str(a) for a in user_args]
    if light:
        user_args = [*([] if "--fps" in user_args else ["--fps", LIGHT_FPS]), *([] if "--window-size" in user_args else ["--window-size", LIGHT_SIZE]), *user_args]
    if display_mode(display) == VISIBLE:
        user_args = [*window.client_args(user_args, slot, count), *user_args]
    if exe is None:
        exe, project = cfg.godot_console_exe, project or cfg.godot_project
    line = [str(exe), *engine_args(display, speakers)]
    if project is not None:
        line += ["--path", str(project)]
    line += [str(a) for a in engine]
    line += ["--", *agent_args(what, user_args, who=who, sound=sound or speakers, own_profile=own_profile)]
    return wrap(line, display)


def environment(cfg: Config, base: dict[str, str] | None = None) -> dict[str, str]:
    """The settings the client reads from its environment, as common.bat sets them.

    What is already set wins, so this is safe inside a launcher and fills the
    gaps outside one.
    """
    env = dict(os.environ if base is None else base)
    for key, value in (("UO_CLIENT_DATA", cfg.client_data), ("UO_CACHE_DIR", cfg.cache_dir),
                       ("UO_CLIENT_VERSION", cfg.client_version), ("UO_SHARD_HOST", cfg.shard_host),
                       ("UO_SHARD_PORT", cfg.shard_port), ("UO_SHARD_OWNER", cfg.shard_owner),
                       ("UO_SHARD_OWNER_PASSWORD", cfg.shard_owner_password),
                       ("UO_SHARD_GM_ACCOUNTS", ",".join(cfg.shard_gm_accounts)),
                       ("UO_SHARD_GM_PASSWORD", cfg.shard_gm_password)):
        if value and not env.get(key):
            env[key] = str(value)
    return env


def main(argv: list[str] | None = None) -> int:
    argv = sys.argv[1:] if argv is None else argv
    split = argv.index("--") if "--" in argv else len(argv)
    parser = argparse.ArgumentParser(description="Start the client as an agent run; arguments after -- are the client's.")
    parser.add_argument("--what", required=True, help="what the run is for")
    parser.add_argument("--display", choices=DISPLAYS, default=HIDDEN)
    parser.add_argument("--own-profile", action="store_true", help="keep the usual client home and profile")
    parser.add_argument("--speakers", action="store_true", help="a test of the audio output: let it be heard")
    parser.add_argument("--light", action="store_true", help="nobody looks: a small window at 12 frames a second")
    parser.add_argument("--slot", type=int, default=0, help="this client's place among --count visible ones, from 0")
    parser.add_argument("--count", type=int, default=1, help="how many visible clients share the primary monitor")
    parser.add_argument("--engine", action="append", default=[], help="an engine flag, before the -- (repeatable)")
    args = parser.parse_args(argv[:split])
    user_args = argv[split + 1:]
    try:
        cfg = load_config()
        line = command(cfg, args.what, user_args, display=args.display, engine=args.engine,
                       own_profile=args.own_profile, speakers=args.speakers, light=args.light,
                       slot=args.slot, count=args.count)
        return subprocess.call(line, env=environment(cfg))
    except (ValueError, OSError) as error:
        print(f"[client] FATAL: {error}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
