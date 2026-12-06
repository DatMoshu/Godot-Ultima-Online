"""Verdict rules of the native world-entry gate, on canned client logs (no client, no shard)."""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import run  # noqa: E402

GOOD = (
    b"[GUO] window title: Godot Ultima Online stage=login build=release\r\n"
    b"[GUO] window title: Godot Ultima Online stage=world build=release\r\n"
    b"[GUO] ui probe: platform Desktop, profile v9\r\n"
    b"[GUO] ui probe: ok\r\n"
)

DEBUG = (
    b"[GUO] window title: Godot Ultima Online (DEBUG) stage=login build=debug\r\n"
    b"[GUO] window title: Godot Ultima Online (DEBUG) stage=world build=debug\r\n"
    b"[GUO] ui probe: ok\r\n"
)


def test_passes_when_both_captions_and_ui_probe_ok():
    result = run.verdict(GOOD, 0)
    assert result.passed
    assert result.titles == {"login": "Godot Ultima Online", "world": "Godot Ultima Online"}


def test_debug_build_expects_the_engine_marker():
    assert run.verdict(DEBUG, 0).passed
    assert not run.verdict(DEBUG.replace(b" (DEBUG)", b""), 0).passed


def test_wrong_world_caption_fails():
    result = run.verdict(GOOD.replace(b"Godot Ultima Online stage=world", b"Other stage=world"), 0)
    assert not result.passed
    assert any(name == "caption at world" and not ok for name, ok, _ in result.checks)


def test_missing_world_stage_fails():
    log = GOOD.replace(b"[GUO] window title: Godot Ultima Online stage=world build=release\r\n", b"")
    assert not run.verdict(log, 0).passed


def test_ui_probe_fail_fails():
    assert not run.verdict(GOOD.replace(b"[GUO] ui probe: ok", b"[GUO] ui probe: FAIL"), 0).passed


def test_nonzero_exit_and_timeout_fail():
    assert not run.verdict(GOOD, 1).passed
    assert not run.verdict(GOOD, None, timed_out=True).passed


def test_expected_caption_is_a_parameter():
    assert not run.verdict(GOOD, 0, expected="Other").passed


def test_self_check_is_clean():
    assert run.self_check() == 0
