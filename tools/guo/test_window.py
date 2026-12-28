"""Where visible clients go (guo/window.py)."""

from __future__ import annotations

import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from guo import client, window  # noqa: E402
from guo.window import Frame, Rect  # noqa: E402

FRAME = Frame(8, 31, 8)
K4 = (Rect(0, 0, 3840, 2112), FRAME)
HD = (Rect(0, 0, 1920, 1032), FRAME)


class Cfg:
    godot_console_exe = Path("godot-console")
    godot_project = Path("project")


def placed(args):
    size, at = args[args.index("--window-size") + 1], args[args.index("--window-position") + 1]
    return Rect(*map(int, at.split(",")), *map(int, size.split("x")))


def outer(r):
    return Rect(r.x - FRAME.side, r.y - FRAME.top, r.w + 2 * FRAME.side, r.h + FRAME.top + FRAME.bottom)


def inside(r, area):
    return r.x >= area.x and r.y >= area.y and r.x + r.w <= area.x + area.w and r.y + r.h <= area.y + area.h


def test_one_window_is_1080p_in_the_middle_of_a_big_monitor():
    r = placed(window.client_args([], screen=K4))
    assert (r.w, r.h) == (1920, 1080)
    o = outer(r)
    assert abs((o.x * 2 + o.w) - 3840) <= 1 and abs((o.y * 2 + o.h) - 2112) <= 1


def test_it_shrinks_with_its_title_bar_to_the_usable_area():
    r = placed(window.client_args([], screen=HD))
    assert inside(outer(r), HD[0]) and r.w < 1920 and abs(r.w / r.h - 16 / 9) < 0.01


@pytest.mark.parametrize("count", range(1, 9))
@pytest.mark.parametrize("screen", [K4, HD, (Rect(-2560, 40, 2560, 1400), FRAME)])
def test_several_never_overlap_and_stay_on_the_monitor(count, screen):
    rects = [outer(placed(window.client_args([], slot, count, screen))) for slot in range(count)]
    assert all(inside(r, screen[0]) for r in rects)
    for i, a in enumerate(rects):
        for b in rects[i + 1:]:
            assert a.x + a.w <= b.x or b.x + b.w <= a.x or a.y + a.h <= b.y or b.y + b.h <= a.y
    if count <= 3:
        assert len({r.y for r in rects}) == 1, "side by side"


def test_what_the_tool_said_stays():
    assert window.client_args(["--window-position", "5,5"], screen=K4) == []
    for text in ("1280,720", "1280x720"):
        args = window.client_args(["--window-size", text], screen=K4)
        assert args[0] == "--window-position" and len(args) == 2
    big = window.client_args(["--window-size", "4000x3000"], screen=K4)
    assert big == ["--window-position", f"{FRAME.side},{FRAME.top}"]


def test_a_probe_that_moves_its_window_is_left_alone():
    assert window.client_args(["--play", "--input-probe"], screen=K4) == []


def test_a_slot_outside_the_count_is_refused():
    with pytest.raises(ValueError):
        window.client_args([], 2, 2, K4)


def test_only_visible_runs_are_placed(monkeypatch):
    monkeypatch.delenv("UO_AGENT_DISPLAY", raising=False)
    monkeypatch.setattr(window, "primary", lambda: K4)
    assert "--window-position" in client.command(Cfg(), "x", display=client.VISIBLE)
    assert "--window-position" not in client.command(Cfg(), "x", display=client.LOGIC)
    if sys.platform == "win32":
        assert "--window-position" not in client.command(Cfg(), "x")


def test_light_is_small_and_slow_and_keeps_an_asked_size(monkeypatch):
    monkeypatch.setattr(window, "primary", lambda: None)
    line = client.command(Cfg(), "x", display=client.LOGIC, light=True)
    assert line[line.index("--fps") + 1] == client.LIGHT_FPS and line[line.index("--window-size") + 1] == client.LIGHT_SIZE
    line = client.command(Cfg(), "x", ["--window-size", "800x600"], display=client.LOGIC, light=True)
    assert line.count("--window-size") == 1 and "800x600" in line


@pytest.mark.skipif(sys.platform != "win32", reason="Windows")
def test_this_pc_has_a_primary_monitor():
    area, frame = window.primary()
    assert area.w >= 640 and area.h >= 480 and 0 < frame.top < 200 and 0 <= frame.side < 60
