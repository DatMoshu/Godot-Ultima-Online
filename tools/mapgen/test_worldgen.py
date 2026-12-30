"""The map maker's Python steps. Run: python -m pytest tools/mapgen/test_worldgen.py

The last tests make a real 256x256 map; they need the client data and the .NET SDK and are skipped without them.
"""
import json
import re
import sys
import time
from pathlib import Path

import numpy as np
import pytest
from scipy import ndimage

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent)]

import run as cli  # noqa: E402
from guo.config import load_config  # noqa: E402
from worldgen import bridges, check, grid, make, mapfiles, pictures, pieces, roads, towns, uotiles, walk, world  # noqa: E402
from worldgen.land import biomes, pipeline, settings, sketch  # noqa: E402

GRASS, WATER = 0x0003, 0x00A8


def land(shape, seed=5, size=(256, 256), **sliders):
    return pipeline.generate(size, seed, sketch.load_shape(shape), make.land_settings({**dict.fromkeys(make.SLIDERS, 50), **sliders}))


@pytest.fixture(scope="module")
def island():
    return land("island")


# ------------------------------------------------------------------------------------------- work in strips of rows
@pytest.fixture(params=(1, 700, 1 << 18), ids=("tiny strips", "small strips", "one strip"))
def rng(request, monkeypatch):
    monkeypatch.setattr(grid, "_CELLS", request.param)
    return np.random.default_rng(4)


def masks(rng, h=61, w=83):
    yield np.zeros((h, w), bool)
    for share in (0.004, 0.1, 0.5, 0.9, 1):
        yield rng.random((h, w)) < share
        yield ndimage.gaussian_filter(rng.random((h, w)), 2) > 0.5 + 0.04 * (0.5 - share)


@pytest.mark.parametrize("reach", (grid.disc(2), grid.disc(40), grid.diamond(3), grid.box(2)))
def test_near_opened_and_closed_are_scipys(rng, reach):
    up, side = np.ogrid[-len(reach) + 1:len(reach), -reach[0]:reach[0] + 1]
    shape = abs(side) <= np.array(reach)[abs(up)]
    for mask in masks(rng):
        assert np.array_equal(grid.near(mask, reach), ndimage.binary_dilation(mask, shape))
        assert np.array_equal(grid.opened(mask, reach), ndimage.binary_opening(mask, shape))
        assert np.array_equal(grid.closed(mask, reach), ndimage.binary_closing(mask, shape))


def test_distances_and_nearest_cells_are_scipys(rng):
    for mask in masks(rng):
        if not mask.any():
            assert np.isinf(grid.distance(mask, 5)).all()   # nothing to measure to
            continue
        far, nearest = ndimage.distance_transform_edt(~mask, return_indices=True)
        for limit in (3, 200):
            assert np.array_equal(grid.distance(mask, limit), np.where(far > limit, np.inf, far.astype("f4")))
        y, x = np.nonzero(~mask)
        assert np.array_equal(grid.nearest(mask, y, x), nearest[:, y, x])


def test_smoothing_is_scipys(rng):
    a = rng.random((61, 83), "f4") * 50
    assert np.array_equal(grid.gaussian(a, 2.5), ndimage.gaussian_filter(a, 2.5))
    assert np.array_equal(grid.mean(a, 7), ndimage.uniform_filter(a, 7))
    assert np.array_equal(grid.enlarge(a[:20, :30], 120, 80), ndimage.zoom(a[:20, :30], 4, order=1))


def test_pieces_are_scipys(rng):
    for mask in masks(rng):
        for corners in (False, True):
            labels, count = ndimage.label(mask, np.ones((3, 3)) if corners else None)
            mine, cells = grid.pieces(mask, corners)
            assert np.array_equal(mine, labels) and np.array_equal(cells, np.bincount(labels.ravel(), minlength=count + 1))
        assert np.array_equal(grid.drop_small(mask, 9), mask & (cells[labels] >= 9))
        assert np.array_equal(grid.filled(mask), ndimage.binary_fill_holes(mask))


# ---------------------------------------------------------------------------------------------------- the land
def test_same_seed_same_land(island):
    again = land("island")
    assert all(np.array_equal(island[k], again[k]) for k in ("height", "biome", "water"))
    assert not np.array_equal(island["biome"], land("island", seed=6)["biome"])


@pytest.mark.parametrize("shape", sketch.shape_names())
def test_every_land_shape_ends_in_sea(shape):
    water = land(shape, size=(384, 256))["water"]
    border = np.concatenate([water[:8].ravel(), water[-8:].ravel(), water[:, :8].ravel(), water[:, -8:].ravel()])
    assert (border == biomes.WATER.index("ocean")).mean() > 0.97
    assert 0.1 < (water == 0).mean() < 0.8


def test_sliders_do_what_they_say():
    from functools import partial
    big = partial(land, "island", size=(512, 512))
    island = big()

    def share(res, *names):
        return np.isin(res["biome"], [biomes.ENGINE_BIOMES.index(n) for n in names]).mean()
    woods = ("forest", "dense_forest", "jungle")
    assert share(big(forest=0), *woods) < share(island, *woods) < share(big(forest=100), *woods)
    assert not (big(rivers=0)["water"] == biomes.WATER.index("river")).any()
    assert share(big(warmth=0), "snow", "tundra") > share(big(warmth=100), "snow", "tundra")
    assert share(big(mountains=0), "mountain", "high_mountain", "snow") <= share(big(mountains=100), "mountain", "high_mountain", "snow")


def test_unknown_setting_is_refused():
    with pytest.raises(ValueError):
        settings.load(no_such_setting=1)


# --------------------------------------------------------------------------------------- the world folder, names
def flat_world(size=256, river=True):
    water = np.ones((size, size), "u1")
    water[20:-20, 20:-20] = 0
    if river:
        water[20:-20, 126:130] = biomes.WATER.index("river")
    biome = np.where(water == 0, biomes.ENGINE_BIOMES.index("grassland"), biomes.ENGINE_BIOMES.index("deep_water")).astype("u1")
    return world.World("flat", 3, {"height": np.where(water == 1, -5, 2).astype("i2"), "biome": biome, "water": water}, {"nodes": [], "edges": []})


def test_world_round_trip_and_damage(tmp_path):
    made = flat_world(64, river=False)
    world.save(made, tmp_path / "w")
    back = world.load(tmp_path / "w")
    assert back.size == (64, 64) and back.seed == 3 and np.array_equal(back.rasters["biome"], made.rasters["biome"])
    (tmp_path / "w" / "biome.bin").write_bytes(b"\0" * 4096)
    with pytest.raises(ValueError, match="changed after"):
        world.load(tmp_path / "w")


def test_nothing_here_names_a_game_or_carries_a_machine_path():
    names = re.compile("|".join(["feluc" + "ca", "tram" + "mel", "britan" + "nia", "sosar" + "ia", "dragon", "landscaper", r"[a-z]:[\\/](?!/)"]), re.I)
    for path in HERE.rglob("*"):
        if path.suffix in (".py", ".json", ".cs", ".txt", ".csproj") and not {"bin", "obj", "__pycache__"} & set(path.parts) and path != Path(__file__).resolve():
            found = names.search(path.read_text(encoding="utf-8"))
            assert not found, f"{path.name}: {found[0]}"


def test_world_folder_and_shapes_hold_no_tile_numbers():
    for path in (HERE / "worldgen").rglob("*.json"):
        assert "0x" not in path.read_text(encoding="utf-8"), path.name


# ------------------------------------------------------------------------------------------------------- roads
def test_roads_join_places_and_stay_dry():
    w = flat_world()
    made = roads.plan(w)
    assert made["places"] >= 2 and made["roads"] >= 1 and made["bridges"] >= 1
    nodes = {n["id"]: [n["x"], n["y"]] for n in w.networks["nodes"]}
    for edge in w.networks["edges"]:
        assert nodes[edge["from"]] == edge["path"][0] and nodes[edge["to"]] == edge["path"][-1]
        if edge["class"] == "ferry":
            continue
        decks = {tuple(c) for b in edge.get("bridges", []) for c in b["cells"]}
        assert all(w.rasters["water"][y, x] == 0 or (x, y) in decks for x, y in edge["path"])
        assert all(max(abs(a[0] - b[0]), abs(a[1] - b[1])) == 1 for a, b in zip(edge["path"], edge["path"][1:]))


@pytest.mark.parametrize("shape,seed", [("archipelago", 14), ("continent", 12)])
def test_boats_only_cross_between_lands_and_no_road_doubles_back(shape, seed):
    res = land(shape, seed, (512, 512))
    w = world.World(shape, seed, {k: res[k] for k in ("height", "biome", "water")}, {"nodes": [], "edges": []})
    roads.plan(w)
    masses = ndimage.label(np.isin(w.rasters["water"], [0, 3, 4]), np.ones((3, 3), int))[0]

    def land_at(p):
        return int(masses[max(0, p[1] - 6):p[1] + 7, max(0, p[0] - 6):p[0] + 7].max())

    for e in w.networks["edges"]:
        path = [tuple(p) for p in e["path"]]
        if e["class"] == "ferry":
            assert land_at(path[0]) != land_at(path[-1]), e["id"]
        else:
            assert len(set(path)) == len(path), e["id"]


def test_no_roads_when_asked():
    w = flat_world()
    assert roads.plan(w, 0)["roads"] == 0 and w.networks["edges"] == []


# ------------------------------------------------------------------------------------------- map files, bridges
class Items:
    """Client tile data for the few tiles these tests use."""
    known = 0x10000

    def __init__(self):
        self.land_flags = np.zeros(0x4000, "u8")
        self.land_flags[WATER:WATER + 4] = mapfiles.WET | mapfiles.IMPASSABLE
        self.item_flags, self.item_height = np.zeros(0x10000, "u8"), np.zeros(0x10000, "i4")
        for style in uotiles.load().bridges["styles"].values():
            self.item_flags[style["deck"]] = mapfiles.SURFACE
            for ids in style.get("rail", {}).values():
                self.item_flags[ids], self.item_height[ids] = mapfiles.IMPASSABLE, 5
            for ids in style.get("stairs", {}).values():
                self.item_flags[ids], self.item_height[ids] = mapfiles.SURFACE | mapfiles.BRIDGE, 5
        self.land_wet, self.item_wet = (self.land_flags & mapfiles.WET) != 0, (self.item_flags & mapfiles.WET) != 0


def meadow(river=None, size=96):
    tile, z = np.full((size, size), GRASS, "u2"), np.zeros((size, size), "i1")
    if river:
        tile[:, river[0]:river[1]], z[:, river[0]:river[1]] = WATER, -5
    return mapfiles.Map(tile, z, np.empty(0, mapfiles.STATIC))


def crossing(first, last, tier="road", width=2, y=48):
    path = [[x, y] for x in range(10, 86)]
    span = {"axis": "x", "a": [first - 1, y], "b": [last, y], "cells": [[x, y] for x in range(first, last)]}
    return {"nodes": [], "edges": [{"id": "road:0", "class": "road", "tier": tier, "width": width, "path": path, "bridges": [span]}]}


def test_map_files_round_trip_and_blank_first_record(tmp_path):
    m = meadow()
    m.statics = np.array([(1, 1, -3, 0x0CCA, 0), (95, 95, 7, 0xFFFF, 9), (1, 2, 5, 0x0CCB, 1)], mapfiles.STATIC)
    mapfiles.write(m, tmp_path, 2)
    index = np.fromfile(tmp_path / "staidx2.mul", "<i4")
    assert index[0] == 7 and (tmp_path / "statics2.mul").read_bytes()[:7] == bytes(7)
    back = mapfiles.read(tmp_path, 2, (96, 96))
    assert np.array_equal(back.tile, m.tile) and np.array_equal(back.z, m.z)
    assert sorted(back.statics.tolist()) == sorted(m.statics.tolist())
    with pytest.raises(ValueError):
        mapfiles.read(tmp_path, 2, (104, 96))


@pytest.mark.parametrize("tier, width, wide, style", [("trail", 1, 6, "rope"), ("road", 2, 4, "small_wood"), ("road", 2, 14, "wood"), ("highway", 3, 10, "stone")])
def test_every_bridge_style_can_be_crossed(tier, width, wide, style):
    m, items, net = meadow((40, 40 + wide)), Items(), crossing(40, 40 + wide, tier, width)
    built = bridges.build(m, items, net, 1)
    assert [(b["ok"], b["style"]) for b in built] == [(True, style)]
    report = check.check(m, items, net, built)
    assert report["bridges"] == {"built": 1, "crossed": 1}, report
    assert not [p for p in report["problems"] if "bridge" in p["check"]]


def test_bridges_too_close_for_two_ramps_share_one_deck():
    m, items, net = meadow((40, 43)), Items(), crossing(40, 43)
    m.tile[:, 50:53], m.z[:, 50:53] = WATER, -5
    net["edges"][0]["bridges"] += crossing(50, 53)["edges"][0]["bridges"]
    built = bridges.build(m, items, net, 1)
    assert len(built) == 2 and built[0]["deck_z"] == built[1]["deck_z"]
    assert check.check(m, items, net, built)["bridges"] == {"built": 2, "crossed": 2}


def test_bridges_close_to_each_other_are_built_without_ramps():
    near, turned, far = ({"axis": axis, "a": a, "b": b} for axis, a, b in (("x", [10, 40], [12, 40]), ("y", [21, 34], [21, 36]), ("x", [90, 40], [99, 40])))
    assert bridges._crowded([near, turned, far]) == {0, 1}


def test_a_river_without_a_bridge_cannot_be_walked():
    m = meadow((40, 44))
    assert not walk.route(m, Items(), (30, 48), (60, 48)) and walk.route(m, Items(), (30, 48), (30, 20))


def test_easy_ways_and_regions_agree_with_the_exact_search():
    rng, items, size = np.random.default_rng(3), Items(), 24
    style = uotiles.load().bridges["styles"]["stone"]
    kinds = [style["deck"][0], style["rail"]["x"][0], style["stairs"]["x"][0]]
    easy = 0
    for _ in range(40):
        m = meadow((9, 12), size)
        m.z += rng.integers(0, 4, m.z.shape, "i1")
        m.statics = np.zeros(200, mapfiles.STATIC)
        for name, values in (("x", size), ("y", size), ("z", 6)):
            m.statics[name] = rng.integers(0, values, 200)
        m.statics["id"] = rng.choice(kinds, 200)
        ground = walk.ground(m, items)
        labels, cells = walk.regions(ground)
        assert np.array_equal(labels == 0, ground.blocked) and cells.sum() == (labels > 0).sum()
        for start, goal in rng.integers(0, size, (12, 2, 2)).tolist():
            there, back = walk.route(m, items, start, goal), walk.route(m, items, goal, start)
            joined = labels[start[1], start[0]] > 0 and labels[start[1], start[0]] == labels[goal[1], goal[0]]
            assert joined or not (there or back)
            if walk.easy_way(ground, start, goal, 0, 0, size, size):
                assert there and back
                easy += 1
    assert easy > 20


def test_pictures_are_written_as_they_are(tmp_path, monkeypatch):
    from PIL import Image
    monkeypatch.setattr(grid, "_CELLS", 900)
    height, biome, water = (np.random.default_rng(k).integers(0, 6, (70, 130)) for k in range(3))
    picture = pictures.relief(height, biome, water)
    pictures.save(picture, tmp_path / "a.png")
    with Image.open(tmp_path / "a.png") as im:
        assert im.mode == "RGB" and np.array_equal(np.asarray(im), picture)


def test_checker_finds_what_is_wrong():
    items, net = Items(), crossing(40, 44)
    m = meadow((40, 44))
    net["edges"][0]["bridges"] = []
    m.tile[10, 10] = 0x3FFF                                   # no such ground
    m.tile[20, 20] = uotiles.load().table["ground"]["land"]["forest"][0]   # forest in grass without an edge
    m.z[70, 70] = 100
    found = {p["check"]: p for p in check.check(m, items, net, [])["problems"]}
    assert found["land tile that is not in uo-tiles.json"]["at"] == [[10, 10]]
    assert "two grounds that meet without an edge" in found and "cliff higher than a wall" in found
    assert found["road that runs into water"]["count"] == 4


def test_cut_off_road_edges_are_repaired():
    tiles, m = uotiles.load(), meadow()
    m.tile[:] = tiles.table["ground"]["land"]["beach"][0]
    m.tile[50, 50] = tiles.pairs["grassland", "dirt"]["N"][0]
    assert check.repair(m) == 1
    assert uotiles.GROUND[tiles.ground[m.tile[50, 50]]] == "beach"


# ------------------------------------------------------------------------------------------- the command line
def said(capsys):
    return [json.loads(line) for line in capsys.readouterr().out.splitlines() if line.startswith("{")]


def test_choices(capsys):
    assert cli.main(["choices"]) == 0
    assert set(said(capsys)[0]["lands"]) == {"island", "continent", "archipelago", "two_continents", "inland_sea", "peninsula", "fjords"}


def picture(path, light=255):
    from PIL import Image, ImageDraw
    im = Image.new("L", (300, 200), 0)
    ImageDraw.Draw(im).ellipse((20, 40, 160, 180), fill=light)
    im.save(path)
    return path


def test_a_drawing_becomes_the_land(tmp_path):
    shape = {"picture": picture(tmp_path / "a.png"), "margin": 0.035}
    cfg = make.land_settings(dict.fromkeys(make.SLIDERS, 50))
    dry = pipeline.generate((384, 256), 5, shape, cfg)["water"] != biomes.WATER.index("ocean")
    assert dry[100:180, 70:160].mean() > 0.9 and dry[:, 260:].mean() < 0.05
    with pytest.raises(ValueError, match="light land and dark sea"):
        sketch.from_picture(picture(tmp_path / "b.png", light=0), 384, 256, cfg)
    (tmp_path / "c.png").write_text("no picture")
    with pytest.raises(ValueError, match="could not be read"):
        sketch.from_picture(tmp_path / "c.png", 384, 256, cfg)


@pytest.mark.parametrize("shape", sketch.shape_names())
@pytest.mark.parametrize("edge", make.EDGES)
def test_the_sea_slider_sets_how_much_is_sea(shape, edge):
    def dry(sea):
        cfg = make.land_settings({**dict.fromkeys(make.SLIDERS, 50), "sea": sea}, edge)
        return np.mean([(pipeline._outline((1536, 1024), seed, sketch.load_shape(shape), cfg) > 0).mean() for seed in (5, 9)])
    little, normal, much = dry(10), dry(50), dry(90)
    assert little > normal + 0.05 and normal > much + 0.05


def test_border_and_cold_end_follow_the_choice():
    def made(**choice):
        return pipeline.generate((256, 256), 5, sketch.load_shape("continent"), make.land_settings({**dict.fromkeys(make.SLIDERS, 50), "warmth": 0}, **choice))
    cold = [biomes.ENGINE_BIOMES.index(n) for n in ("snow", "tundra")]
    north, south = (np.isin(made(snow=end)["biome"], cold) for end in ("north", "south"))
    assert north[:128].sum() > north[128:].sum() and south[:128].sum() < south[128:].sum()
    res = made(edge="open")["water"] == 0
    assert np.concatenate([res[0], res[-1], res[:, 0], res[:, -1]]).any()


def test_output_is_never_written_over_or_into_the_client(tmp_path, monkeypatch, capsys):
    from types import SimpleNamespace
    client = tmp_path / "client"
    client.mkdir()
    cfg = SimpleNamespace(build=tmp_path / "build", client_data=client)
    (tmp_path / "used").mkdir()
    (tmp_path / "used" / "mine.txt").write_text("keep")
    for folder in (client / "map", tmp_path / "used"):
        with pytest.raises(SystemExit) as stop:
            cli.new_folder(cfg, folder)
        assert stop.value.code == 2 and said(capsys)[0]["event"] == "error"
    assert (tmp_path / "used" / "mine.txt").read_text() == "keep"


@pytest.fixture(scope="module")
def client():
    cfg = load_config()
    if not cfg.client_data or not (Path(cfg.client_data) / "tiledata.mul").is_file():
        pytest.skip("needs the client data")


@pytest.fixture(scope="module")
def real(client, tmp_path_factory):
    out = tmp_path_factory.mktemp("maps")
    assert cli.main(["generate", "--size", "256", "--seed", "42", "--out", str(out / "a")]) == 0
    return out


def test_a_whole_map(real):
    assert cli.main(["generate", "--size", "256", "--seed", "42", "--out", str(real / "b")]) == 0
    a, b = (json.loads((real / n / "run.json").read_text()) for n in "ab")
    assert a["hash"] == b["hash"] and a["size"] == [256, 256]
    assert (real / "a" / "preview.png").stat().st_size > 1000
    report = json.loads((real / "a" / "check.json").read_text())
    assert report["bridges"]["built"] == report["bridges"]["crossed"]
    assert not {p["check"] for p in report["problems"]} & {"land tile that is not in uo-tiles.json", "object the client data does not know"}


def test_export(real, capsys):
    assert cli.main(["export", "--run", str(real / "a"), "--out", str(real / "out"), "--facet", "3", "--project", str(real / "project"), "--origin", "64,128"]) == 0
    assert json.loads((real / "out" / "stage.json").read_text())["map"] == {"3": [256, 256]}
    override = dict(line.split("=", 1) for line in (real / "out" / "files_override.txt").read_text().splitlines())
    assert set(override) == {"map3.mul", "staidx3.mul", "statics3.mul"} and all(Path(p).is_file() for p in override.values())
    marker = json.loads((real / "project" / "generated.json").read_text())
    assert marker["origin"] == [64, 128] and len(list((real / "project" / "blocks" / "3").glob("*.json"))) == 32 * 32
    meta = json.loads((real / "project" / "project.json").read_text())
    assert meta["format"] == 1 and meta["name"] == "project" and meta["base"].get("fingerprint")
    import subprocess
    subprocess.run([sys.executable, str(HERE.parent / "world" / "run.py"), "export",
                    "--project", str(real / "project"), "--out", str(real / "world_export")], check=True)
    assert (real / "world_export" / "map3.mul").is_file()
    with open(real / "a" / "map" / "map0.mul", "r+b") as f:
        f.write(b"\1")
    capsys.readouterr()
    assert cli.main(["export", "--run", str(real / "a"), "--out", str(real / "out2")]) == 2
    assert "changed after it finished" in said(capsys)[-1]["message"]


def test_helpers_make_the_same_buildings(client):
    helped, alone = pieces.Pieces(["smithy", "house_l"]), pieces.Pieces()
    assert [helper.wait(120) for helper in helped._helpers] == [0, 0]
    until = time.monotonic() + 10
    while len(helped._made) < 8 and time.monotonic() < until:
        time.sleep(0.01)
    assert helped._made == {(name, facing): alone(name, facing) for name in ("smithy", "house_l") for facing in "SNEW"}
    assert {"smithy", "house_l"} < set(towns.buildings())


@pytest.fixture(scope="module")
def settled(client, tmp_path_factory):
    out = tmp_path_factory.mktemp("towns") / "run"
    assert cli.main(["generate", "--land", "continent", "--size", "768", "--seed", "4", "--out", str(out)]) == 0
    return out


def test_towns_stand_on_dry_land_and_can_be_entered(settled):
    plan = json.loads((settled / "towns.json").read_text())["towns"]
    assert len(plan) > 3 and sum(len(t["buildings"]) for t in plan) > 10
    assert len({t["name"] for t in plan}) == len(plan) and all(t["name"].isalpha() for t in plan)
    water = world.load(settled / "world").rasters["water"] > 0
    taken = np.zeros((768, 768), bool)
    for b in (b for t in plan for b in t["buildings"]):
        at = np.s_[b["y"]:b["y"] + b["size"][1], b["x"]:b["x"] + b["size"][0]]
        assert not taken[at].any(), "two buildings share ground"
        taken[at] = True
        assert not water[at].any(), "a building stands in water"
    assert "building you cannot reach from its town" not in {p["check"] for p in json.loads((settled / "check.json").read_text())["problems"]}


def test_a_shard_gets_the_doors_and_the_people(settled, tmp_path):
    assert cli.main(["export", "--run", str(settled), "--out", str(tmp_path / "out"), "--facet", "2"]) == 0
    shard = tmp_path / "out" / "shard"
    assert "Facing=" in (shard / "Decoration" / "Ilshenar" / "generated_doors.cfg").read_text()
    people = json.loads((shard / "generated_spawners.json").read_text())
    assert people and {p["map"] for p in people} == {"Ilshenar"} and len({p["guid"] for p in people}) == len(people)


def test_no_towns_when_asked(client, tmp_path):
    assert cli.main(["generate", "--size", "256", "--seed", "4", "--towns", "0", "--out", str(tmp_path / "run")]) == 0
    assert json.loads((tmp_path / "run" / "towns.json").read_text())["towns"] == []


def test_bad_size_leaves_nothing(tmp_path, capsys, monkeypatch):
    monkeypatch.setattr(cli, "build", lambda *a, **k: pytest.fail("built the tile step for a map that cannot be made"))
    assert cli.main(["generate", "--size", "250", "--out", str(tmp_path / "x")]) == 2
    assert not (tmp_path / "x").exists() and "multiples of 8" in said(capsys)[-1]["message"]
