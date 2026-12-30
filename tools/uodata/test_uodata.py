"""Synthetic tests for tools/uodata custom-MUL map folder pairing guidance."""
from __future__ import annotations

import importlib.util
import json
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))

spec = importlib.util.spec_from_file_location("uodata_run", HERE / "run.py")
uodata = importlib.util.module_from_spec(spec)
spec.loader.exec_module(uodata)


def test_verify_missing_dir(tmp_path, capsys):
    rc = uodata.main(["verify", "--data-dir", str(tmp_path / "nope"), "--quiet"])
    assert rc == uodata.WIZARD_EXIT
    assert "no UO client data" in capsys.readouterr().out


def test_verify_empty_dir_has_no_custom_map_hint(tmp_path, capsys):
    empty = tmp_path / "empty"
    empty.mkdir()
    manifest = tmp_path / "manifest.json"
    rc = uodata.main(["verify", "--data-dir", str(empty), "--out", str(manifest), "--quiet"])
    assert rc == 1
    out = capsys.readouterr().out
    assert "HINT:" not in out
    assert json.loads(manifest.read_text(encoding="utf-8"))["custom_map_only"] is False


def test_verify_standalone_custom_mul_prints_pairing_hint(tmp_path, capsys):
    custom = tmp_path / "custom_map"
    custom.mkdir()
    for name in ("map0.mul", "statics0.mul", "staidx0.mul"):
        (custom / name).write_bytes(b"\x00" * 16)
    manifest = tmp_path / "manifest.json"

    rc = uodata.main(["verify", "--data-dir", str(custom), "--out", str(manifest)])
    out = capsys.readouterr().out
    assert rc == 1
    assert "[uodata] HINT: Custom map/statics files detected" in out
    assert "--files-override" in out and "guo_data.json" in out
    assert json.loads(manifest.read_text(encoding="utf-8"))["custom_map_only"] is True

    rc_q = uodata.main(["verify", "--data-dir", str(custom), "--quiet"])
    out_q = capsys.readouterr().out
    assert rc_q == 1
    assert "[uodata] HINT: Custom map/statics files detected" in out_q
