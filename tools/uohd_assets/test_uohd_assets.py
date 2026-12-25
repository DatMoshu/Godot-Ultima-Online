"""Tests for uohd_assets. Everything is drawn here or written to a temporary folder: no game data is read."""

import hashlib
import json
import struct
import sys
from pathlib import Path

import pytest

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent)]

import pack  # noqa: E402
import run  # noqa: E402
import walls  # noqa: E402


@pytest.fixture
def folders(tmp_path, monkeypatch):
    """A machine with an empty UO install and nothing optional installed."""
    client = tmp_path / "client"
    client.mkdir()
    for key in ("UOHD_WORLD_MODELS_DIRECTORY", "UOHD_MODELS_DIRECTORY"):
        monkeypatch.setenv(key, "")
    monkeypatch.setenv("UOHD_ASSETS_DIRECTORY", str(tmp_path / "uohd"))
    monkeypatch.setenv("UO_CLIENT_DATA", str(client))
    return tmp_path


def _pixel(quad, corner):
    return quad.corners[corner], quad.pixels[corner]


@pytest.mark.parametrize("axis", ["x", "y"])
def test_a_strip_on_a_tile_edge_becomes_one_plane_across_the_tile(axis):
    width, height, art = run.sample_art(axis)
    (plane,) = walls.planes(width, height, art)
    assert plane.axis == axis and plane.at == pytest.approx(1, abs=.03)
    (face,) = walls.quads(plane, width, height, art, 20, run.colour)
    along, across = (0, 1) if axis == "x" else (1, 0)
    assert sorted({round(c[along], 3) for c in face.corners}) == [0, 22]
    assert all(c[across] == pytest.approx(22, abs=.6) for c in face.corners)
    assert min(c[2] for c in face.corners) == pytest.approx(0, abs=.6)
    assert max(c[2] for c in face.corners) == pytest.approx(20, abs=.6)


def test_seen_from_uos_own_angle_the_plane_is_the_original_picture():
    """Project every painted pixel of the cell back through the tile: it must land on its own place in the art."""
    width, height, art = run.sample_art("x")
    (plane,) = walls.planes(width, height, art)
    (face,) = walls.quads(plane, width, height, art, 20, run.colour)
    (x0, y0, z0), (u0, v0) = _pixel(face, 0)
    (x1, _, _), (u1, v1) = _pixel(face, 1)
    (_, _, z3), (_, v3) = _pixel(face, 3)
    wrong = 0
    for x in range(width):
        for y in range(height):
            if not art[y * width + x]:
                continue
            fx = (x + .5 - width / 2) / 22 + y0 / 22
            z = (height - 44 + (fx + y0 / 22) * 22 - (y + .5)) / 4
            s, t = (fx * 22 - x0) / (x1 - x0), (z - z0) / (z3 - z0)
            column, row = int(u0 + s * (u1 - u0)), int(v0 + s * (v1 - v0) + t * (v3 - v0))
            wrong += face.cell[row][column] != run.colour(art[y * width + x])
    assert wrong == 0


def test_corner_pieces_give_two_planes_and_ornaments_none():
    a, b = run.sample_art("x"), run.sample_art("y")
    corner = [p or q for p, q in zip(a[2], b[2])]
    assert [p.axis for p in walls.planes(a[0], a[1], corner)] == ["x", "y"]
    post = [0x7FFF if 20 <= i % 44 < 24 else 0 for i in range(44 * 60)]
    assert walls.planes(44, 60, post) == []
    flat = [0x7FFF if i // 44 > 50 else 0 for i in range(44 * 60)]
    assert walls.planes(44, 60, flat) == []


def test_paint_above_the_wall_becomes_a_level_top_that_does_not_rise():
    width, height, art = run.sample_art("x", 88)  # 80 pixels of face, then 8 of painted top
    (plane,) = walls.planes(width, height, art)
    face, top = walls.quads(plane, width, height, art, 20, run.colour)
    assert max(c[2] for c in face.corners) == pytest.approx(20, abs=.3)
    assert {round(c[2], 3) for c in top.corners} == {round(face.corners[2][2], 3)}
    assert top.normal == (0, 0, 127) and top.cell is face.cell
    assert min(c[1] for c in top.corners) < min(c[1] for c in face.corners)


def test_the_same_input_gives_the_same_bytes(tmp_path):
    assert run.sample(tmp_path / "a") == 0 and run.sample(tmp_path / "b") == 0
    names = sorted(p.name for p in (tmp_path / "a").iterdir())
    assert names == ["categories.json", "generated.json", "models.bin", "page_000.png"]
    for name in names:
        assert (tmp_path / "a" / name).read_bytes() == (tmp_path / "b" / name).read_bytes()


def test_the_pack_reads_back_and_every_kind_of_damage_is_named(tmp_path):
    run.sample(tmp_path)
    assert pack.inspect(tmp_path)["graphics"] == 3
    good = (tmp_path / "models.bin").read_bytes()
    listing = (tmp_path / "categories.json").read_text()
    for damage, words in (
        (good[:-1], "header describes"),
        (b"NOPE" + good[4:], "not a UOWM"),
        (good[:4] + struct.pack("<I", 2) + good[8:], "version 2"),
        (good[:32] + struct.pack("<H", 9) + good[34:], "out of order"),
    ):
        (tmp_path / "models.bin").write_bytes(damage)
        with pytest.raises(ValueError, match=words):
            pack.inspect(tmp_path)
    (tmp_path / "models.bin").write_bytes(good)
    (tmp_path / "categories.json").write_text(listing.replace(hashlib.sha256(good).hexdigest(), "0" * 64))
    with pytest.raises(ValueError, match="another models.bin"):
        pack.inspect(tmp_path)
    (tmp_path / "categories.json").write_text(listing)
    (tmp_path / "page_000.png").unlink()
    with pytest.raises(ValueError, match="page images are missing"):
        pack.inspect(tmp_path)


def test_check_is_calm_with_nothing_installed_and_fails_on_a_broken_file(folders, capsys):
    assert run.check(False) == 0
    text = capsys.readouterr().out
    assert text.count("missing") == 4 and "Nothing here is required" in text
    world = folders / "uohd" / "world_models"
    run.sample(world)
    capsys.readouterr()
    assert run.check(True) == 0
    states = {r["input"]: r["state"] for r in json.loads(capsys.readouterr().out)["inputs"]}
    assert states == {"World models": "ok", "Characters": "missing", "Footprints": "missing", "Room data": "missing"}
    (world / "models.bin").write_bytes(b"UOWM")
    assert run.check(False) == 1
    assert "BROKEN" in capsys.readouterr().out


def test_room_data_names_the_file_that_differs(folders, capsys):
    (folders / "client" / "map0.mul").write_bytes(b"mine")
    room = folders / "uohd" / "enclosures" / "0"
    room.mkdir(parents=True)
    contract = f"rooms code\nasset map0.mul {hashlib.sha256(b'theirs').hexdigest()}\n".encode()
    (room / "topology.uoma").write_bytes(struct.pack("<iiiQi", 0x414D4F55, 1, 0, 7, len(contract)) + contract)
    assert run.check(False) == 1
    assert "facet 0 was baked from a different map0.mul than yours" in capsys.readouterr().out


def test_build_never_writes_into_the_install_or_over_someone_elses_pack(folders, capsys):
    assert run.build(folders / "client" / "world_models") == 2
    assert "inside the UO install" in capsys.readouterr().out
    assert list((folders / "client").iterdir()) == []
    theirs = folders / "theirs"
    theirs.mkdir()
    (theirs / "models.bin").write_bytes(b"UOWM theirs")
    assert run.build(theirs) == 2 and run.sample(theirs) == 2
    assert (theirs / "models.bin").read_bytes() == b"UOWM theirs"
    capsys.readouterr()
    assert run.build(folders / "out") == 2  # an install without art
    assert "Cannot read the UO install" in capsys.readouterr().out
    assert not (folders / "out").exists()


if __name__ == "__main__":
    sys.exit(pytest.main([__file__, "-q"]))


def test_build_names_a_configured_folder_that_is_not_there(folders, monkeypatch, capsys):
    monkeypatch.setenv("UO_CLIENT_DATA", str(folders / "gone"))
    assert run.build(folders / "out") == 2
    assert f"{folders / 'gone'} does not exist" in capsys.readouterr().out
    assert not (folders / "out").exists()
