"""The client command every tool uses (guo/client.py), and that no tool builds one any other way."""

from __future__ import annotations

import ast
import re
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from guo import client  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]

# Tools that start Godot with client-looking words but not the client, or not on this machine.
NOT_A_CLIENT_HERE = {
    "tools/android/run.py": "bakes arguments into an APK that runs on a device",
    "tools/steamdeck/run.py": "writes the start script of a Steam Deck",
    "tools/web/run.py": "the client runs in a browser from a URL",
    "tools/windows/run.py": "exports; it starts no client",
    "tools/competition_bench/run.py": "starts a Labs probe scene, not the client's main scene",
    "tools/worktree_setup/run.py": "imports the project",
    "tools/guo/client.py": "is the helper",
}

# Launcher lines that run Godot with client arguments and may do so directly.
DIRECT_LAUNCHERS = {
    "launchers/game/play": "the player's launcher: a person, titled PLAYER BUILD",
    "launchers/game/boat_demo": "a demo a person watches",
}


class Cfg:
    godot_console_exe = Path("godot-console")
    godot_project = Path("project")


def test_command_is_an_agent_run_with_no_sound_out(monkeypatch):
    monkeypatch.delenv("UO_AGENT_DISPLAY", raising=False)
    monkeypatch.setenv("UO_AGENT_NAME", "tester")
    monkeypatch.setattr(client.window, "primary", lambda: None)
    line = client.command(Cfg(), "walk  about", ["--play"], display=client.VISIBLE)
    engine, user = line[:line.index("--")], line[line.index("--") + 1:]
    assert engine == ["godot-console", "--audio-driver", "Dummy", "--path", "project"]
    assert user == ["--agent", "tester: walk about", "--no-autologin", "--play"]


def test_a_tool_that_logs_in_itself_keeps_that(monkeypatch):
    args = client.agent_args("x", ["--autologin"], sound=True, own_profile=True, who="w")
    assert args == ["--agent", "w: x", "--sound", "--own-profile", "--autologin"]


def test_display_modes(monkeypatch):
    monkeypatch.delenv("UO_AGENT_DISPLAY", raising=False)
    logic = client.command(Cfg(), "x", display=client.LOGIC)
    assert "--headless" in logic[:logic.index("--")] and logic[0] == "godot-console"
    hidden = client.command(Cfg(), "x")
    if sys.platform == "win32":
        assert Path(hidden[2]).name == "desktop.py" and "--headless" not in hidden
    monkeypatch.setenv("UO_AGENT_DISPLAY", "visible")
    assert client.command(Cfg(), "x")[0] == "godot-console"
    assert client.command(Cfg(), "x", display=client.LOGIC)[1] == "--headless"


def test_speakers_only_when_asked():
    assert "Dummy" in client.command(Cfg(), "x", sound=True, display=client.VISIBLE)
    assert "Dummy" not in client.command(Cfg(), "x", speakers=True, display=client.VISIBLE)


def test_label_needs_a_purpose():
    with pytest.raises(ValueError):
        client.label("  ")
    assert client.label("x", "a:b") == "a-b: x"


def _tool_sources():
    for path in sorted((ROOT / "tools").rglob("*.py")):
        rel = path.relative_to(ROOT).as_posix()
        if path.name.startswith("test_") or "/modernuo/src/" in rel or rel.startswith(("tools/godot", "tools/comfy/")):
            continue
        yield rel, path.read_text(encoding="utf-8-sig", errors="replace")


STARTS = re.compile(r"godot_console_exe|GODOT_CONSOLE|play\.bat|play\.sh")
USER_ARGS = re.compile(r"""["'](--play|--account|--screenshot|--shard-command|--perf-probe|--login-probe|--pregame-probe|--input-probe)["']""")


def test_every_tool_that_starts_a_client_uses_the_helper():
    missing = [rel for rel, text in _tool_sources()
               if rel not in NOT_A_CLIENT_HERE and STARTS.search(text) and USER_ARGS.search(text)
               and not re.search(r"client\.(command|wrap|agent_args)\(", text)]
    assert not missing, "start the client with guo.client (an agent run), not by hand: " + ", ".join(missing)


def test_no_tool_hand_builds_the_client_line():
    by_hand = re.compile(r"""godot_console_exe\)[^\n]*["']--["']\s*,\s*["']--(play|perf-probe|pregame-probe)""")
    assert [rel for rel, text in _tool_sources() if rel not in NOT_A_CLIENT_HERE and by_hand.search(text)] == []


def test_every_launcher_that_starts_a_client_is_an_agent_run():
    offenders = []
    for path in sorted((ROOT / "launchers").rglob("*")):
        rel = path.relative_to(ROOT).with_suffix("").as_posix()
        if path.suffix not in (".bat", ".sh") or "_shared" in rel or rel in DIRECT_LAUNCHERS:
            continue
        for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
            # A window or a shard: Godot with client arguments and not headless. Headless probes open nothing.
            if (re.match(r'\s*(if !?\s*)?(exec )?"(%GODOT_CONSOLE%|\$GODOT_CONSOLE)"', line) and re.search(r"\s--(\s|$)", line)
                    and "--headless" not in line):
                offenders.append(f"{rel}{path.suffix}: {line.strip()[:80]}")
    assert not offenders, "use tools/guo/client.py:\n" + "\n".join(offenders)


def test_every_start_with_a_window_is_silent():
    """--headless already uses the dummy audio driver; anything else says so, unless a person plays."""
    loud = []
    for rel, text in _tool_sources():
        for start in re.finditer(r"\[\s*str\(\w+\.godot_console_exe\),(.{0,80})", text, re.S):
            if not re.search(r"--audio-driver|--headless|--version", start.group(0)):
                loud.append(rel)
    for path in sorted((ROOT / "launchers").rglob("*")):
        rel = path.relative_to(ROOT).with_suffix("").as_posix()
        if path.suffix not in (".bat", ".sh") or "_shared" in rel or rel in DIRECT_LAUNCHERS:
            continue
        loud += [f"{rel}{path.suffix}" for line in path.read_text(encoding="utf-8", errors="replace").splitlines()
                 if re.match(r'\s*(if !?\s*)?(exec )?"(%GODOT_CONSOLE%|\$GODOT_CONSOLE)"', line)
                 and not re.search(r"--audio-driver Dummy|--headless|--version", line)]
    assert not loud, "add --audio-driver Dummy before the --: " + ", ".join(loud)


def test_every_editor_start_is_silent():
    """An editor start is written out by hand, often from a variable, so look at every list that says --editor."""
    loud = []
    for rel, text in _tool_sources():
        for node in ast.walk(ast.parse(text)):
            if isinstance(node, ast.List):
                said = {e.value for e in node.elts if isinstance(e, ast.Constant) and isinstance(e.value, str)}
                # A --headless inside a condition is not in `said`: that start has a window when the condition fails.
                if "--editor" in said and not said & {"--headless", "--audio-driver"}:
                    loud.append(f"{rel}:{node.lineno}")
    assert not loud, "add --audio-driver Dummy to the editor start: " + ", ".join(loud)


def test_allow_list_names_real_files():
    assert all((ROOT / rel).is_file() for rel in NOT_A_CLIENT_HERE)
