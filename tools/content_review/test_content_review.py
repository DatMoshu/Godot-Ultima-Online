"""Synthetic tests: a made-up checkout, made-up bounds and pictures. No client, no game data."""

from __future__ import annotations

import importlib.util
import json
import sys
from pathlib import Path
from types import SimpleNamespace

import pytest
from PIL import Image

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

import checks  # noqa: E402
import discover  # noqa: E402

spec = importlib.util.spec_from_file_location("content_review_run", HERE / "run.py")
run = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = run
spec.loader.exec_module(run)

PATCH = """\
+++ b/Projects/UOContent/Custom/Stones.cs
+public class ReviewStone : Item
+{
+    [Constructible]
+    public ReviewStone() : base(0xED4)
+    {
+    }
+    public override void OnDoubleClick(Mobile from) => from.SendGump(new ReviewStoneGump(from));
+}
+public class ReviewStoneGump : Gump
+{
+    public ReviewStoneGump(Mobile from) : base(50, 50)
+    {
+    }
+}
+public class NeedsArgument : Item
+{
+    [Constructible]
+    public NeedsArgument(int amount) : base(0xEED)
+    {
+    }
+}
+public abstract class BaseReviewBeast : BaseCreature
+{
+}
+public class ReviewBeast : BaseReviewBeast
+{
+    [Constructible]
+    public ReviewBeast(int level = 1) : base(AIType.AI_Melee)
+    {
+    }
+}
+public class ReviewData : GenericPersistence
+{
+}
"""


@pytest.fixture
def checkout(tmp_path: Path) -> Path:
    ui = tmp_path / "godot/GUO/src/Game/UI/Gumps"
    ui.mkdir(parents=True)
    (ui / "OptionsGump.cs").write_text("class OptionsGump : Gump { // PORT DEVIATION (GUO): a page\n}")
    (ui / "PlainGump.cs").write_text("class PlainGump : Gump {}")
    (ui / "OwnGump.cs").write_text("internal sealed class OwnGump : Gump {}")
    (ui / "OwnGumpProbe.cs").write_text("class OwnGumpProbe : Gump {}")
    touch = tmp_path / "godot/GUO/src/Input/Touch"
    touch.mkdir(parents=True)
    (touch / "WindowMenu.cs").write_text("static class WindowMenu { void Build() { var t = UoTheme.Theme; } }")
    (touch / "Registry.cs").write_text("static class Registry { object t = UoTheme.Theme; }")
    labs = tmp_path / "godot/GUO/src/Labs/Clock"
    labs.mkdir(parents=True)
    (labs / "ClockGump.cs").write_text("class ClockGump : Gump {}")
    addon = tmp_path / "godot/GUO/addons/guo_editor"
    addon.mkdir(parents=True)
    (addon / "AssetPanel.cs").write_text("partial class AssetPanel : VBoxContainer {}")
    patches = tmp_path / "tools/modernuo/patches"
    patches.mkdir(parents=True)
    (patches / "0001-review.patch").write_text(PATCH)
    upstream = tmp_path / "sources/ClassicUO/src/ClassicUO.Client/Game/UI/Gumps"
    upstream.mkdir(parents=True)
    (upstream / "OptionsGump.cs").write_text("class OptionsGump : Gump {}")
    (upstream / "PlainGump.cs").write_text("class PlainGump : Gump {}")
    return tmp_path


def book(root: Path, manifest: dict, reviews: dict | None = None) -> run.Book:
    (root / "manifest.json").write_text(json.dumps(manifest))
    (root / "reviews.json").write_text(json.dumps(reviews or {}))
    return run.Book(root, root / "sources", root / "manifest.json", root / "reviews.json")


def test_discovery_rules(checkout: Path):
    found = {f.id: f for f in discover.inventory(checkout, checkout / "sources")}
    assert set(found) == {
        "gump.client.OwnGump", "gump.client.WindowMenu", "gump.client.Registry", "gump.client.ClockGump",
        "gump.ported.OptionsGump", "gump.editor.AssetPanel",
        "gump.shard.ReviewStoneGump", "static.shard.ReviewStone", "static.shard.NeedsArgument", "mobile.shard.ReviewBeast"}
    assert found["gump.client.ClockGump"].scope == "labs"
    assert found["gump.editor.AssetPanel"].scope == "editor"
    assert found["gump.shard.ReviewStoneGump"].opened_by == "ReviewStone"
    assert found["static.shard.ReviewStone"].constructible
    assert not found["static.shard.NeedsArgument"].constructible
    assert found["mobile.shard.ReviewBeast"].constructible  # a defaulted argument still constructs


def test_without_upstream_every_gump_file_is_a_candidate(checkout: Path):
    names = {f.name for f in discover.client_surfaces(checkout, None)}
    assert {"OwnGump", "PlainGump", "OptionsGump"} <= names


def test_fingerprint_follows_the_class_not_the_patch(checkout: Path):
    before = {f.id: f.fingerprint for f in discover.shard_content(checkout)}
    patch = checkout / "tools/modernuo/patches/0001-review.patch"
    patch.write_text(patch.read_text().replace("base(50, 50)", "base(0, 0)"))
    after = {f.id: f.fingerprint for f in discover.shard_content(checkout)}
    assert before["gump.shard.ReviewStoneGump"] != after["gump.shard.ReviewStoneGump"]
    assert before["mobile.shard.ReviewBeast"] == after["mobile.shard.ReviewBeast"]


MANIFEST = {
    "viewports": {"desktop": [800, 600]}, "pad": [1, 2, 0],
    "templates": {"static.shard": ["place:{type},{x+2},{y+2},{z}"], "mobile.shard": ["place:{type},{x+2},{y+2},{z}"],
                  "gump.shard.item": ["give:{type}", "use"], "gump.shard.mobile": ["place:{type},{x+1},{y+1},{z}", "use"]},
    "not_surfaces": {"Registry": "draws nothing"},
    "gaps": {"WindowMenu": "needs a touch session"},
    "cases": [{"id": "gump.own", "kind": "gump", "covers": ["OwnGump"], "adapter": "shotdump", "steps": ["surface:own"]}],
}


def test_reconcile_states(checkout: Path):
    b = book(checkout, MANIFEST)
    rows = {r["id"]: r for r in b.rows()}
    assert rows["gump.client.OwnGump"]["status"] == "unreviewed" and rows["gump.client.OwnGump"]["cases"] == ["gump.own"]
    assert rows["gump.client.Registry"]["status"] == "excluded"
    assert rows["gump.client.WindowMenu"]["fixture"] == "none" and rows["gump.client.WindowMenu"]["why"] == "needs a touch session"
    assert rows["static.shard.NeedsArgument"]["fixture"] == "none"
    assert b.cases["gump.shard.ReviewStoneGump"]["steps"] == ["give:ReviewStone", "use"]
    assert b.cases["mobile.shard.ReviewBeast"]["steps"] == ["place:ReviewBeast,{x+2},{y+2},{z}"]

    own = rows["gump.client.OwnGump"]
    b = book(checkout, MANIFEST, {"gump.client.OwnGump": {"verdict": "pass", "by": "t", "date": "d", "note": "n",
                                                           "fingerprint": own["fingerprint"]}})
    assert {r["id"]: r for r in b.rows()}["gump.client.OwnGump"]["status"] == "pass"
    (checkout / "godot/GUO/src/Game/UI/Gumps/OwnGump.cs").write_text("internal sealed class OwnGump : Gump { int changed; }")
    b = book(checkout, MANIFEST, b.reviews)
    assert {r["id"]: r for r in b.rows()}["gump.client.OwnGump"]["status"] == "stale"


def test_check_fails_until_reviewed(checkout: Path, capsys):
    b = book(checkout, MANIFEST)

    class Args:
        changed = None
        report = False
        verbose = False

    assert run.cmd_check(b, Args) == 1
    Args.report = True
    assert run.cmd_check(b, Args) == 0
    assert "not passed" in capsys.readouterr().out


def test_case_steps_sweep_what_they_place():
    def steps(*commands, after=()):
        return run.case_steps({"id": "a.b", "adapter": "shotdump", "steps": commands, "after": after}, "a_b")

    fixture = steps("place:Ogre,1,2,3", after=["cmd:labs fog off"])
    assert fixture[:3] == ["note:case a.b", "surface:clear", "mark:fixture"]
    assert fixture[-3:] == ["sweep", "surface:close", "cmd:labs fog off"]
    assert "sweep" not in steps("surface:voice")
    movement = steps("say:[go 1 2 0", "land:1,2")
    assert movement[2] == "mark" and "sweep" not in movement
    with pytest.raises(SystemExit):
        steps("say:[go 1 2 0", "place:Ogre,1,2,3")
    with pytest.raises(SystemExit):
        steps("surface:voice", after=["give:Ogre"])
    with pytest.raises(SystemExit):
        steps("say:[add Ogre")


@pytest.mark.parametrize("host, port, name", [
    ("127.0.0.1", 2593, "review-" + "a" * 20),
    ("127.0.0.1", 28143, None),
    ("127.0.0.1", 28143, "shared"),
    ("192.0.2.1", 28143, "review-" + "a" * 20),
])
def test_mutating_capture_refuses_before_launch(host, port, name):
    cfg = SimpleNamespace(shard_host=host, shard_port=port)
    case = {"adapter": "shotdump", "steps": ["give:FixtureItem"]}
    with pytest.raises(SystemExit, match="disposable review shard"):
        run.capture(cfg, None, [case], ["desktop"], "fixture-user", None, None, name)


def test_disposable_fixture_endpoint():
    cfg = SimpleNamespace(shard_host="127.0.0.1", shard_port=28143)
    run.require_fixture(cfg, "review-" + "a" * 20)


def gump(**kw) -> dict:
    base = {"type": "Gump", "x": 100, "y": 100, "w": 300, "h": 200, "server": 0, "opened": True, "truncated": False, "controls": []}
    return {**base, **kw}


def control(**kw) -> dict:
    base = {"type": "Label", "depth": 0, "x": 110, "y": 110, "w": 80, "h": 16, "page": 0, "graphic": -1, "loaded": True, "text": None}
    return {**base, **kw}


def failed(case: dict, surfaces: dict, size=(800, 600)) -> set[str]:
    return {k["name"] for k in checks.surface_checks(case, surfaces, size) if not k["ok"]}


CASE = {"id": "gump.own", "kind": "gump", "steps": []}


def test_a_clean_gump_passes_every_check():
    assert failed(CASE, {"gumps": [gump(controls=[control(text="Name"), control(y=130, text="Other")])]}) == set()


def test_nothing_opened():
    assert failed(CASE, {"gumps": [gump(opened=False)]}) == {"opened"}


def test_off_screen_and_under_the_top_bar():
    bar = gump(type="TopBarGump", x=0, y=0, w=600, h=27, opened=False)
    assert failed(CASE, {"gumps": [gump(x=700)]}) == {"fits_viewport"}
    assert failed(CASE, {"gumps": [bar, gump(x=0, y=0)]}) == {"clear_of_top_bar"}


def test_missing_art_and_control_outside():
    assert failed(CASE, {"gumps": [gump(controls=[control(type="GumpPic", graphic=0xFFF0, loaded=False)])]}) == {"art_loaded"}
    assert failed(CASE, {"gumps": [gump(controls=[control(x=380, w=60)])]}) == {"controls_inside"}
    scrolled = [control(type="ScrollArea", w=280, h=180), control(depth=1, x=380, w=60)]
    assert failed(CASE, {"gumps": [gump(controls=scrolled)]}) == set()


def test_labels_on_top_of_each_other():
    over = [control(text="Lamp shadows"), control(x=120, y=112, text="6")]
    assert failed(CASE, {"gumps": [gump(controls=over)]}) == {"labels_apart"}
    touching = [control(text="Kryss"), control(y=122, text="Lance")]  # stock row spacing: boxes overlap by 4 px
    assert failed(CASE, {"gumps": [gump(controls=touching)]}) == set()


def test_shard_gump_must_be_a_server_gump():
    case = {"id": "gump.shard.LotteryGump", "kind": "gump", "steps": []}
    assert failed(case, {"gumps": [gump(type="PaperDollGump")]}) == {"opened"}
    assert failed(case, {"gumps": [gump(server=5)]}) == set()


def test_world_case_needs_something_placed():
    case = {"id": "static.shard.X", "kind": "static", "steps": ["place:X,1,2,3"]}
    assert failed(case, {"gumps": [], "objects": []}) == {"placed"}
    assert failed(case, {"gumps": [], "objects": [{"kind": "item"}]}) == set()


def test_file_case_crops_and_blocks(tmp_path: Path):
    frame = Image.new("RGB", (800, 600), (30, 90, 30))
    frame.paste((200, 200, 200), (100, 100, 400, 300))
    shot = tmp_path / "frame.png"
    frame.save(shot)
    row = checks.file_case({**CASE, "adapter": "shotdump"}, "desktop", (800, 600),
                           {"shot": shot, "surfaces": {"gumps": [gump()]}, "log": []}, tmp_path / "out")
    assert row["status"] == "captured" and all(k["ok"] for k in row["checks"])
    assert Image.open(tmp_path / "out" / row["crop"]).size == (320, 220)

    Image.new("RGB", (800, 600), (0, 0, 0)).save(shot)
    row = checks.file_case({**CASE, "adapter": "shotdump"}, "desktop", (1600, 900), {"shot": shot, "surfaces": None, "log": []}, tmp_path / "out")
    assert {k["name"] for k in row["checks"] if not k["ok"]} == {"not_blank", "viewport_size"}

    row = checks.file_case({**CASE, "adapter": "shotdump"}, "desktop", (800, 600),
                           {"shot": shot, "surfaces": None, "log": ["surface nope: FAIL unknown surface"]}, tmp_path / "out")
    assert row["status"] == "blocked" and "unknown surface" in row["reason"]
    row = checks.file_case({**CASE, "adapter": "probe"}, "desktop", (800, 600), {"shot": None, "blocked": "probe wrote nothing"}, tmp_path / "out")
    assert row["status"] == "blocked" and row["reason"] == "probe wrote nothing"


def test_the_real_manifest_is_consistent():
    manifest = json.loads((HERE / "manifest.json").read_text(encoding="utf-8"))
    ids = [c["id"] for c in manifest["cases"]]
    assert len(ids) == len(set(ids))
    for case in manifest["cases"]:
        assert case["kind"] in run.KINDS and case["adapter"] in ("shotdump", "probe"), case["id"]
        assert set(case.get("viewports", ["desktop"])) <= set(manifest["viewports"]), case["id"]
        if case["adapter"] == "probe":
            assert case["probe"] in manifest["probes"], case["id"]
        for ref in case.get("references", []):
            assert ref in ids, f"{case['id']} names a reference that is not a case: {ref}"
    assert any(c.get("expect") == "fail" for c in manifest["cases"]) and any(c.get("expect") == "blocked" for c in manifest["cases"])
