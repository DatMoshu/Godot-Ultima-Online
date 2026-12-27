"""The dev world's accounts, leases, snapshot and restore, on a temporary folder; no server."""

from __future__ import annotations

import importlib.util
import json
import re
import sys
import time
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))

spec = importlib.util.spec_from_file_location("dev_world_run", Path(__file__).with_name("run.py"))
dev_world = importlib.util.module_from_spec(spec)
spec.loader.exec_module(dev_world)


@pytest.fixture(autouse=True)
def settings(monkeypatch):
    for name in ("UO_DEVWORLD_AGENTS", "UO_DEVWORLD_GMS", "UO_DEVWORLD_PLAYERS", "UO_DEVWORLD_AGENT_PREFIX",
                 "UO_DEVWORLD_GM_PREFIX", "UO_DEVWORLD_PLAYER_PREFIX", "UO_DEVWORLD_AGENT_ROLE"):
        monkeypatch.delenv(name, raising=False)


def made(tmp_path):
    return dev_world.accounts(tmp_path, "owner", "ownersecret")


def test_accounts_default_list_and_passwords_stay(tmp_path):
    rows = made(tmp_path)
    assert [r["username"] for r in rows] == (["owner"] + [f"agent{i:02d}" for i in range(1, 9)]
                                             + [f"gm{i:02d}" for i in range(1, 5)] + [f"player{i:02d}" for i in range(1, 5)])
    assert [r["role"] for r in rows if r["kind"] == "owner"] == ["owner"]
    assert {r["role"] for r in rows if r["kind"] == "player"} == {"lane"}
    others = [r["password"] for r in rows[1:]]
    assert len(set(others)) == len(others) and all(len(p) == 16 for p in others)
    names = [r["character"] for r in rows]
    assert len(set(names)) == len(names) and all(re.fullmatch(r"[A-Za-z ]{2,16}", n) for n in names)
    assert len({(r["x"], r["y"]) for r in rows}) == len(rows)
    assert made(tmp_path) == rows


def test_names_and_count_come_from_settings(tmp_path, monkeypatch):
    monkeypatch.setenv("UO_DEVWORLD_AGENTS", "2")
    monkeypatch.setenv("UO_DEVWORLD_AGENT_PREFIX", "bot")
    monkeypatch.setenv("UO_DEVWORLD_GMS", "0")
    monkeypatch.setenv("UO_DEVWORLD_PLAYERS", "1")
    assert [r["username"] for r in made(tmp_path)] == ["owner", "bot01", "bot02", "player01"]


def test_manifest_has_exactly_the_seeder_fields(tmp_path):
    entry = dev_world.manifest(made(tmp_path), lambda x, y: 7)[1]
    patch = (ROOT / "tools/modernuo/patches/0028-dev-shard-seed.patch").read_text(encoding="utf-8")
    fields = re.findall(r"public required (?:string|int) (\w+) \{", patch)
    assert sorted(entry) == sorted(f.lower() for f in fields) and entry["z"] == 7


def test_two_leases_never_give_the_same_account(tmp_path):
    made(tmp_path)
    taken = [dev_world.lease(tmp_path, "agent", f"w{i}") for i in range(8)]
    assert len(set(taken)) == 8
    with pytest.raises(dev_world.Problem):
        dev_world.lease(tmp_path, "agent", "one too many")
    assert dev_world.lease(tmp_path, "gm", "w") == "gm01"
    with pytest.raises(dev_world.Problem):
        dev_world.release(tmp_path, taken[0], "someone else")
    assert dev_world.release(tmp_path, taken[3], "w3")
    assert dev_world.lease(tmp_path, "agent", "next") == taken[3]
    assert not dev_world.release(tmp_path, "agent99")


def test_an_expired_lease_is_free_again(tmp_path, monkeypatch):
    made(tmp_path)
    first = dev_world.lease(tmp_path, "agent", "a", hours=1)
    real = time.time()
    monkeypatch.setattr(dev_world.time, "time", lambda: real + 7200)
    assert dev_world.lease(tmp_path, "agent", "b") == first
    assert dev_world.leased(tmp_path)[first]["who"] == "b"


def world(folder, text):
    saves = folder / "shard" / "Saves"
    (saves / "Mobiles").mkdir(parents=True, exist_ok=True)
    (saves / "Mobiles" / "Mobiles.bin").write_text(text, encoding="utf-8")


def read(path):
    return (path / "Mobiles" / "Mobiles.bin").read_text(encoding="utf-8")


def test_reset_restores_the_snapshot_and_keeps_what_was_there(tmp_path):
    with pytest.raises(dev_world.Problem):
        dev_world.restore(tmp_path)
    world(tmp_path, "made")
    dev_world.take_snapshot(tmp_path)
    world(tmp_path, "played on")
    (tmp_path / "shard" / "Saves" / "new.bin").write_text("x", encoding="utf-8")
    kept = dev_world.restore(tmp_path)
    assert read(tmp_path / "shard" / "Saves") == "made"
    assert not (tmp_path / "shard" / "Saves" / "new.bin").exists()
    assert read(kept / "Saves") == "played on"


def test_old_backups_go(tmp_path):
    for i in range(dev_world.KEEP_BACKUPS + 2):
        world(tmp_path, str(i))
        dev_world.back_up(tmp_path, "t")
    assert len(list((tmp_path / "backups").iterdir())) == dev_world.KEEP_BACKUPS


def test_the_generators_are_those_of_populate():
    bat = (ROOT / "launchers/shard/populate.bat").read_text(encoding="utf-8")
    assert list(dev_world.GENERATORS) == re.findall(r'--shard-command "([^"]+)"', bat)


def test_server_config_listens_on_loopback_and_lets_every_account_in(tmp_path):
    class Cfg:
        tools = ROOT / "tools"
        client_data = Path("data")

    dev_world.configure(Cfg(), tmp_path, 2600, 17)
    conf = json.loads((tmp_path / "Configuration" / "modernuo.json").read_text(encoding="utf-8"))
    assert conf["listeners"] == ["127.0.0.1:2600"]
    assert int(conf["settings"]["accountHandler.maxAccountsPerIP"]) >= 17


def test_only_the_two_quiet_generators_may_be_silent():
    typed = "".join(f"[GUO] shard command: {c}\n" for c in dev_world.GENERATORS)
    quiet = typed + '[GUO] shard command: no reply to "[GenChamps".\n'
    assert dev_world.unexpected_silence(quiet) == []
    assert dev_world.unexpected_silence(typed + '[GUO] shard command: no reply to "[Save".\n') == ["[Save"]
    assert dev_world.unexpected_silence("[GUO] shard command: [TelGen\n") is None
