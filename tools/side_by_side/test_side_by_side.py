"""SC15 tests: the ClassicUO reference is taken without typing into ClassicUO's window."""

from __future__ import annotations

import importlib.util
import json
import sys
from pathlib import Path
from types import SimpleNamespace

import pytest

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "scenario_run"))

import scenario as sc  # noqa: E402


def _load():
    spec = importlib.util.spec_from_file_location("side_by_side_run", HERE / "run.py")
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


sbs = _load()


def test_the_placing_scenario_validates_and_logs_in_without_the_login_gump():
    place = sbs.ab.Place("despise-mouth", 5401, 629)
    scen = sbs.place_scenario(place, "Second")
    assert sc.validate(scen) == []
    launch = scen["steps"][0]["do"]
    # Upstream's autologin switches, never ui.fill into the 16-character password box.
    assert "--autologin" in launch["args"]
    assert launch["args"][launch["args"].index("--character") + 1] == "Second"
    assert launch["args"][launch["args"].index("--password") + 1] == "$password"
    assert launch["settings"] == {"autologin": True}     # a run home of its own: the owner's settings.json is left alone
    assert not any(s["do"]["kind"].startswith("ui.") for s in scen["steps"])
    go = next(s for s in scen["steps"] if s["id"] == "go")
    assert go["do"]["text"] == "[go 5401 629"
    assert go["expect"]["world.position"] == {"x": 5401, "y": 629, "tolerance": 3}


def test_a_place_with_a_floor_checks_z_too():
    scen = sbs.place_scenario(sbs.ab.Place("britain-interior", 1434, 1686, z=0), "Second", facet=0)
    go = next(s for s in scen["steps"] if s["id"] == "go")
    assert go["do"]["text"] == "[go 1434 1686 0"
    assert go["expect"]["world.position"]["z"] == 0
    assert go["expect"]["world.position"]["map"] == 0
    assert sc.validate(scen) == []


def test_nothing_left_calls_the_keyboard_or_the_foreground():
    source = (HERE / "run.py").read_text(encoding="utf-8")
    assert "send_keys" not in source
    assert "ab.focus" not in source


def test_placement_rejects_a_different_character_or_tile():
    place = sbs.ab.Place("britain-docks", 1499, 1761, z=-3)
    player = {"serial": 7, "map": 0, "x": 1499, "y": 1761, "z": -3}
    assert sbs.placement_problems(player, "Second", "Second", place, 0) == []
    assert any("requested 'Second'" in p for p in sbs.placement_problems(player, "First", "Second", place, 0))
    moved = {**player, "x": 1500}
    assert any("placed x" in p for p in sbs.placement_problems(moved, "Second", "Second", place, 0))
    other_facet = {**player, "map": 1}
    assert any("facet" in p for p in sbs.placement_problems(other_facet, "Second", "Second", place, 0))


def test_classicuo_observation_rejects_a_different_serial_or_position():
    placed = {"serial": 7, "map": 0, "x": 1499, "y": 1761, "z": -3}
    dump = {"map": 0, "player": {"x": 1499, "y": 1761, "z": -3},
            "tiles": [{"x": 1499, "y": 1761, "objects": [
                {"kind": "PlayerMobile", "serial": 7, "x": 1499, "y": 1761, "z": -3}]}]}
    assert sbs.observation_problems(dump, placed) == []
    other = {"map": 0, "player": {"x": 10, "y": 10, "z": 0},
             "tiles": [{"x": 10, "y": 10, "objects": [
                 {"kind": "PlayerMobile", "serial": 9, "x": 10, "y": 10, "z": 0}]}]}
    problems = sbs.observation_problems(other, placed)
    assert any("serial" in p for p in problems)
    assert any("facet" in p or "x " in p for p in problems)


def test_saved_character_is_the_account_row():
    payload = [
        {"AccountName": "owner", "ServerName": "Dev", "LastCharacterName": "First"},
        {"AccountName": "Owner", "ServerName": "Dev", "LastCharacterName": "Second"},
    ]
    assert sbs.saved_character(payload, "owner") is None
    one = [{"AccountName": "owner", "ServerName": "Dev", "LastCharacterName": "Second"}]
    assert sbs.saved_character(one, "owner") == "Second"


def capture_pair(tmp_path, *, guo_serial=7):
    cfg = SimpleNamespace(build=tmp_path)
    folder = sbs.reference_folder(cfg, "water_docks")
    folder.mkdir(parents=True)
    token = "sbs_test"
    placed = {"serial": 7, "character": "Second", "map": 0, "x": 1499, "y": 1761, "z": -3}
    dumps = {}
    for client, serial in (("cuo", 7), ("guo", guo_serial)):
        dump = {
            "client": client, "label": token, "capture_schema": 1, "map": 0, "max_ground_z": 127, "lists": {},
            "player": {"x": 1499, "y": 1761, "z": -3, "serial": serial, "name": "Second"},
            "viewport": {"x": 0, "y": 0, "w": 1280, "h": 720}, "zoom": 0.7,
            "tiles": [{"x": 1499, "y": 1761, "objects": [
                {"kind": "PlayerMobile", "serial": serial, "x": 1499, "y": 1761, "z": -3,
                 "graphic": 400, "hue": 0, "depth": 0, "drawn": "mobiles"}
            ]}],
        }
        path = folder / f"{client}.json"
        sbs.write_json(path, dump)
        dumps[client] = {"path": str(path), "sha256": sbs.sha256(path)}
    sbs.write_json(folder / "attempt.json", {"token": token})
    sbs.write_json(folder / "capture.json", {
        "token": token, "source": "candidate-pin", "placement": placed,
        "dumps": dumps, "builds": {"guo": {"sha256": "guo-pin"}, "cuo": {"sha256": "cuo-pin"}},
    })
    return cfg, folder


def test_accept_binds_both_runtime_players_to_the_captured_builds(tmp_path):
    cfg, folder = capture_pair(tmp_path)
    assert sbs.accept_reference(cfg, "water_docks", folder / "guo.json") == 0
    identity = json.loads((folder / "identity.json").read_text(encoding="utf-8"))
    assert identity["source"] == "candidate-pin"
    assert identity["builds"]["guo"]["sha256"] == "guo-pin"
    assert identity["coverage"]["compared"] == 1
    assert identity["mismatches"] == {"map": 0, "fields": 0, "drawn": 0}
    for client in ("cuo", "guo"):
        observed = identity["dumps"][client]
        assert observed["serial"] == 7
        assert observed["facet"] == 0
        assert observed["position"] == {"x": 1499, "y": 1761, "z": -3, "serial": 7, "name": "Second"}
        assert observed["sha256"] == sbs.sha256(folder / f"{client}.json")


def test_accept_rejects_wrong_guo_character_at_identical_position(tmp_path):
    cfg, folder = capture_pair(tmp_path, guo_serial=9)
    with pytest.raises(SystemExit, match="GUO serial 9 != placed 7"):
        sbs.accept_reference(cfg, "water_docks", None)
    assert not (folder / "identity.json").exists()


@pytest.mark.parametrize("change", ["missing", "ambiguous"])
@pytest.mark.parametrize("client", ["cuo", "guo"])
def test_observation_rejects_missing_or_ambiguous_local_character(tmp_path, client, change):
    _, folder = capture_pair(tmp_path)
    dump = json.loads((folder / f"{client}.json").read_text(encoding="utf-8"))
    objects = dump["tiles"][0]["objects"]
    dump["player"].pop("serial")
    if change == "missing":
        objects[0]["kind"] = "Mobile"
    else:
        objects.append({**objects[0], "serial": 9})
    placed = {"serial": 7, "map": 0, "x": 1499, "y": 1761, "z": -3, "character": "Second"}
    assert "unambiguous local player serial" in sbs.observation_problems(dump, placed, client)[0]


@pytest.mark.parametrize("changed", ["attempt", "dump", "missing"])
def test_failed_accept_removes_the_previous_identity(tmp_path, changed):
    cfg, folder = capture_pair(tmp_path)
    assert sbs.accept_reference(cfg, "water_docks", None) == 0
    if changed == "attempt":
        sbs.write_json(folder / "attempt.json", {"token": "sbs_new"})
    if changed == "dump":
        (folder / "guo.json").write_text("{}", encoding="utf-8")
    if changed == "missing":
        (folder / "capture.json").unlink()
    with pytest.raises(SystemExit):
        sbs.accept_reference(cfg, "water_docks", None)
    assert not (folder / "identity.json").exists()


def test_dump_without_cuo_only_refuses_before_starting_anything(capsys):
    with pytest.raises(SystemExit) as stop:
        sbs.main(["--at", "5401", "629", "--dump", "despise"])
    assert "--cuo-only" in str(stop.value.code)
