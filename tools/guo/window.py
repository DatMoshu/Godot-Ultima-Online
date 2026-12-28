"""Where a tool's visible client windows go: the primary monitor, centred, or side by side.

    window.client_args([], slot=0, count=1)   -> ["--window-size", "1920x1080", "--window-position", "320,162"]

A position given on the command line wins over the one a profile saved, at the start
and again after login (GameController.PinnedWindowPosition), so nothing moves it back.
"""

from __future__ import annotations

import sys
from typing import NamedTuple, Sequence

SIZE = (1920, 1080)
# The client moves its own window to check that it finds its way back; a pinned position switches that off.
MOVES_ITS_OWN_WINDOW = ("--input-probe",)


class Rect(NamedTuple):
    x: int
    y: int
    w: int
    h: int


class Frame(NamedTuple):
    """What Windows draws around a client area: one side, the top and the bottom."""
    side: int
    top: int
    bottom: int


def primary() -> tuple[Rect, Frame] | None:
    """The primary monitor without its taskbar, in real pixels, and a window's frame there. None off Windows."""
    if sys.platform != "win32":
        return None
    import ctypes
    from ctypes import wintypes

    user32 = ctypes.WinDLL("user32", use_last_error=True)
    aware = getattr(user32, "SetThreadDpiAwarenessContext", None)
    before = None
    if aware is not None:
        aware.restype, aware.argtypes = ctypes.c_void_p, [ctypes.c_void_p]
        before = aware(ctypes.c_void_p(-4))  # per monitor, as Godot is: real pixels, not scaled ones
    try:
        area = wintypes.RECT()
        if not user32.SystemParametersInfoW(0x0030, 0, ctypes.byref(area), 0):  # SPI_GETWORKAREA
            return None
        # SM_CXSIZEFRAME, SM_CYSIZEFRAME, SM_CXPADDEDBORDER, SM_CYCAPTION
        side, edge, pad, caption = (user32.GetSystemMetrics(i) for i in (32, 33, 92, 4))
    finally:
        if before:
            aware(before)
    rect = Rect(area.left, area.top, area.right - area.left, area.bottom - area.top)
    return (rect, Frame(side + pad, caption + edge + pad, edge + pad)) if rect.w > 0 and rect.h > 0 else None


def columns(count: int) -> int:
    """Side by side up to three; two rows from four on."""
    return count if count <= 3 else (count + 1) // 2


def cell(area: Rect, slot: int, count: int) -> Rect:
    """Window ``slot`` of ``count``'s share of the monitor."""
    if count < 1 or not 0 <= slot < count:
        raise ValueError(f"slot {slot} of {count} windows")
    cols = columns(count)
    rows = -(-count // cols)
    w, h = area.w // cols, area.h // rows
    return Rect(area.x + slot % cols * w, area.y + slot // cols * h, w, h)


def fit(area: Rect, frame: Frame, size: tuple[int, int], *, shrink: bool) -> Rect:
    """A client area of ``size`` centred in ``area`` with its frame; ``shrink`` keeps the shape and makes it fit."""
    room_w, room_h = area.w - 2 * frame.side, area.h - frame.top - frame.bottom
    w, h = size
    if shrink and (w > room_w or h > room_h):
        scale = min(room_w / w, room_h / h)
        w, h = int(w * scale) // 2 * 2, int(h * scale) // 2 * 2
    # A size somebody asked for is kept even when it is too big; its title bar stays in reach.
    return Rect(area.x + frame.side + max(0, (room_w - w) // 2), area.y + frame.top + max(0, (room_h - h) // 2), w, h)


def asked_size(user_args: Sequence[str]) -> tuple[int, int] | None:
    """The --window-size among the client's arguments (W,H or WxH)."""
    if "--window-size" not in user_args:
        return None
    try:
        w, h = user_args[list(user_args).index("--window-size") + 1].lower().replace("x", ",").split(",")
        return int(w), int(h)
    except (IndexError, ValueError):
        return None


def client_args(user_args: Sequence[str], slot: int = 0, count: int = 1,
                screen: tuple[Rect, Frame] | None = None) -> list[str]:
    """The size and position a visible client still needs; what the tool already said stays."""
    user_args = [str(a) for a in user_args]
    if "--window-position" in user_args or any(a in user_args for a in MOVES_ITS_OWN_WINDOW):
        return []
    screen = screen or primary()
    if screen is None:
        return []
    area, frame = screen
    asked = asked_size(user_args)
    if asked is None and "--window-size" in user_args:
        return []  # not a size this can read: leave it to the client
    at = fit(cell(area, slot, count), frame, asked or SIZE, shrink=asked is None)
    args = [] if asked else ["--window-size", f"{at.w}x{at.h}"]
    return args + ["--window-position", f"{at.x},{at.y}"]
