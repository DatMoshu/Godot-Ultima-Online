"""Tests for model_pack. Everything is made here or written to a temporary folder: no game data is read."""

import json
import sqlite3
import struct
import sys
import zipfile
from pathlib import Path

import numpy as np
import pytest

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent)]

import paint  # noqa: E402
import run  # noqa: E402
import shapes  # noqa: E402
import tidy  # noqa: E402

SIZE = {1: (44, 84), 2: (44, 84), 3: (60, 60)}
SELF = {"kind": "self", "graphic": 0, "quarterTurns": 0, "faceIndex": 0, "swatchX": 0, "swatchY": 0, "swatchW": 0, "swatchH": 0, "rgb": 0}
PNG = b"\x89PNG\r\n\x1a\n" + bytes(range(64))


def face(corners, normal, role="body", texture=None, fallback=None, **more):
    return {"normal": normal, "vertices": corners, "role": role, "flags": "none", "opacityPolicy": "opaque", "partId": 0,
            "texture": {**SELF, **(texture or {})}, "fallback": {**SELF, "kind": "mirror", "faceIndex": -2, **(fallback or {})}, **more}


def box(x0=0, y0=0, x1=22, y1=22, top=10):
    return {"graphic": 1, "family": "test.box", "faces": [
        face([[x1, y0, 0], [x1, y1, 0], [x1, y1, top], [x1, y0, top]], [1, 0, 0]),
        face([[x0, y1, 0], [x0, y1, top], [x1, y1, top], [x1, y1, 0]], [0, 1, 0]),
        face([[x0, y0, top], [x1, y0, top], [x1, y1, top], [x0, y1, top]], [0, 0, 1], "top"),
        face([[x0, y0, 0], [x0, y0, top], [x0, y1, top], [x0, y1, 0]], [-1, 0, 0]),
        face([[x0, y0, 0], [x1, y0, 0], [x1, y0, top], [x0, y0, top]], [0, -1, 0])]}


def planned(mesh, graphic=1):
    return paint.plan(graphic, run.recipe(mesh, "test"), SIZE)


def test_visible_faces_take_their_paint_from_where_uo_paints_them():
    east, south, top, *_ = planned(box())
    for got in (east, south, top):
        want = paint.project(np.array(got.corners), SIZE[1])
        assert np.allclose(got.pixels, want) and got.art == 1 and got.flags & shapes.OPAQUE


def test_a_hidden_side_shows_the_one_across_from_it():
    faces = planned(box())
    west = {c[1:]: p for c, p in zip(faces[3].corners, faces[3].pixels)}
    east = {c[1:]: p for c, p in zip(faces[0].corners, faces[0].pixels)}
    assert west == east


def test_a_face_behind_another_does_not_wear_the_paint_in_front_of_it():
    mesh = box()
    mesh["faces"].append(face([[8, 2, 0], [8, 20, 0], [8, 20, 8], [8, 2, 8]], [1, 0, 0]))      # inside the box
    planes = run.recipe(mesh, "test")
    assert paint.visible(planes, SIZE[1])[5] == 0
    own = paint.project(planes[5].corners, SIZE[1])
    assert not np.allclose(planned(mesh)[5].pixels, own)


def test_the_author_can_name_another_drawing_or_a_swatch():
    mesh = box()
    mesh["faces"][0]["texture"] = {**SELF, "kind": "sibling", "graphic": 2, "quarterTurns": 1}
    mesh["faces"][1]["texture"] = {**SELF, "kind": "swatch", "graphic": 3, "swatchX": 10, "swatchY": 20, "swatchW": 12, "swatchH": 8}
    east, south, *_ = planned(mesh)
    assert east.art == 2 and south.art == 3
    assert min(p[0] for p in south.pixels) >= 10 and max(p[0] for p in south.pixels) <= 22
    assert min(p[1] for p in south.pixels) >= 20 and max(p[1] for p in south.pixels) <= 28


def test_a_sliver_keeps_its_number_so_rules_still_point_at_the_right_face():
    mesh = box()
    mesh["faces"].insert(0, face([[0, 0, 0], [1, 0, 0], [2, 0, 0]], [0, 1, 0]))
    mesh["faces"][5]["fallback"] = {**SELF, "kind": "mirror", "faceIndex": 2}
    faces = planned(mesh)
    assert len(faces) == 5
    assert faces[4].pixels != faces[3].pixels


def test_a_solid_face_never_takes_paint_from_where_there_is_none():
    # UO painted only the middle of its picture, as with an arch whose model reaches past the drawing.
    mask = np.zeros((SIZE[1][1], SIZE[1][0]), bool)
    mask[50:62, 12:30] = True
    assert paint.sample(mask) == (12, 50, 18, 12)
    for face in paint.plan(1, run.recipe(box(), "test"), SIZE, painted=lambda graphic: mask):
        assert paint.painted_share(np.array(face.pixels), mask) >= paint.PAINTED


def square(x, y, z=20.0, side=11.0, shift=0.0):
    corners = [(x, y, z), (x + side, y, z), (x + side, y + side, z), (x, y + side, z)]
    return shapes.Face(1, shapes.OPAQUE, 1, corners, [(cx + shift, cy) for cx, cy, _ in corners])


def test_faces_in_one_plane_with_one_paint_become_one():
    tiles = [square(x, y) for x in (0.0, 11.0) for y in (0.0, 11.0)]
    whole, = tidy.joined(tiles)
    assert {(x, y) for x, y, _ in whole.corners} == {(0, 0), (22, 0), (22, 22), (0, 22)}
    assert whole.pixels == [c[:2] for c in whole.corners]


def test_faces_stay_apart_where_the_paint_the_plane_or_the_outline_breaks():
    assert len(tidy.joined([square(0, 0), square(11, 0, shift=5)])) == 2        # the paint jumps
    assert len(tidy.joined([square(0, 0), square(11, 0, z=21)])) == 2           # a step
    assert len(tidy.joined([square(0, 0), square(11, 0), square(0, 11)])) == 2  # an L is not convex


def test_a_corner_halfway_stays_where_another_face_meets_it():
    # Two halves of a top join, but a wall below still has a corner at their seam: without it a gap could show.
    wall = shapes.Face(1, 1, 1, [(11.0, 0.0, 20.0), (0.0, 0.0, 20.0), (0.0, 0.0, 0.0)], [(3, 3), (9, 9), (1, 7)])
    whole = max(tidy.joined([square(0, 0), square(11, 0), wall]), key=lambda f: len(f.corners))
    assert (11, 0, 20) in whole.corners and (11, 11, 20) not in whole.corners


def test_only_what_never_shows_goes():
    faces = paint.plan(1, run.recipe(box(), "test"), SIZE)
    faces.append(shapes.Face(1, 1, 1, [(0, 0, 0), (0, 22, 0), (22, 22, 0), (22, 0, 0)], [(1, 1)] * 4))
    assert len(tidy.unseen(faces, True)) == len(faces) - 1 and len(tidy.unseen(faces, False)) == len(faces)
    for face in faces:
        face.corners = [(x, y, z / 100) for x, y, z in face.corners]
    top, = tidy.unseen(faces, True)
    assert top.flags & shapes.TWO_SIDED and min(c[2] for c in top.corners) > 0


def test_a_finish_paints_a_part_from_one_stretch_of_art_without_a_seam():
    faces = paint.plan(1, run.recipe(box(), "test"), SIZE, {"*": (3, 10, 20, 30, 25)})
    places = {}
    for got in faces:
        assert got.art == 3 and all(10 <= u <= 40 and 20 <= v <= 45 for u, v in got.pixels)
        for corner, pixel in zip(got.corners, got.pixels):
            assert places.setdefault(corner, pixel) == pixel        # faces that meet agree on their paint


def test_every_finish_names_a_stretch_for_all_parts():
    for parts in run.finishes().values():
        assert "*" in parts and all(len(row) == 5 and min(row) >= 0 and row[3] * row[4] for row in parts.values() if row)


def test_paint_never_lies_far_outside_the_art():
    for got in planned(box(-30, -30, 60, 60, 40)):
        u, v = zip(*got.pixels)
        assert min(u) >= -shapes.MARGIN and max(u) <= 44 + shapes.MARGIN and min(v) >= -shapes.MARGIN and max(v) <= 84 + shapes.MARGIN


def test_a_shape_file_reads_back_and_is_the_same_every_time():
    made = [shapes.Shape(1, "world", planned(box())), shapes.Shape(3, "props", planned(box(4, 4, 18, 18, 6), 3))]
    data = shapes.write(made, SIZE)
    assert data == shapes.write(list(reversed(made)), SIZE)
    back, sizes = shapes.read(data)
    assert [s.graphic for s in back] == [1, 3] and [s.category for s in back] == ["world", "props"] and sizes[3] == (60, 60)
    assert np.allclose(back[0].faces[2].corners, made[0].faces[2].corners, atol=1 / shapes.UNIT)


@pytest.mark.parametrize("change", [
    lambda d: d + PNG,                                      # a picture after the end
    lambda d: d[:-1],
    lambda d: d[:6] + b"\1\0" + d[8:],                      # something in a gap that has to be zero
    lambda d: d[:24 + 6 + 3] + b"\7" + d[24 + 6 + 4:],
    lambda d: PNG + d[len(PNG):],
])
def test_a_shape_file_has_no_room_for_a_picture(change):
    data = shapes.write([shapes.Shape(1, "world", planned(box()))], {1: SIZE[1]})
    with pytest.raises(ValueError):
        shapes.read(change(data))


@pytest.mark.parametrize("extra", [{"pixels": [1, 2, 3]}, {"image": "iVBORw0KGgo="}, {"albedo": PNG.hex()}])
def test_a_recipe_with_a_picture_in_a_face_is_refused(extra):
    mesh = box()
    mesh["faces"][0].update(extra)
    with pytest.raises(run.Refused):
        run.recipe(mesh, "test")
    mesh = box()
    mesh["faces"][0]["texture"].update(extra)
    with pytest.raises(run.Refused):
        run.recipe(mesh, "test")


def glb(picture=PNG):
    points = np.array([[0, 0, -1], [0, 0, 0], [1, 0, 0]], "<f4").tobytes()
    body = points + np.array([0, 1, 2], "<u2").tobytes() + b"\0\0" + picture
    doc = json.dumps({"nodes": [{"mesh": 0}], "meshes": [{"primitives": [{"attributes": {"POSITION": 0}, "indices": 1}]}],
                      "accessors": [{"bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3"},
                                    {"bufferView": 1, "componentType": 5123, "count": 3, "type": "SCALAR"}],
                      "bufferViews": [{"buffer": 0, "byteOffset": 0, "byteLength": 36}, {"buffer": 0, "byteOffset": 36, "byteLength": 6},
                                      {"buffer": 0, "byteOffset": 44, "byteLength": len(picture)}],
                      "images": [{"bufferView": 2, "mimeType": "image/png"}]}).encode()
    doc += b" " * (-len(doc) % 4)
    return b"glTF" + struct.pack("<II", 2, 28 + len(doc) + len(body)) + struct.pack("<I4s", len(doc), b"JSON") + doc + struct.pack("<I4s", len(body), b"BIN\0") + body


def test_a_model_gives_its_triangles_and_leaves_its_picture():
    (plane,) = run.model(glb(), "test")
    assert np.allclose(plane.corners, [[0, 0, 0], [0, 22, 0], [22, 22, 0]]) and abs(plane.normal[2]) == 1
    assert run.model(glb(b"another picture altogether"), "test")[0].corners.tolist() == plane.corners.tolist()


@pytest.fixture
def pack(tmp_path, monkeypatch):
    """Builds a pack from one recipe and one model, whose sources hold pictures as the real ones do."""
    monkeypatch.setattr(run, "art_sizes", lambda client: SIZE)
    monkeypatch.setattr(run.uoread, "Art", lambda client: None)
    monkeypatch.setattr(run, "ProcessPoolExecutor", Inline)
    (tmp_path / "box.json").write_text(json.dumps({**box(), "original": PNG.hex()}))
    (tmp_path / "flat.glb").write_bytes(glb())
    (tmp_path / "LICENSE").write_text("BSD 2-Clause License\n")
    (tmp_path / "a.json").write_text(json.dumps({"1": {"cat": "world", "mesh": "box.json"}, "9": {"cat": "world", "mesh": "box.json"}}))
    (tmp_path / "b.json").write_text(json.dumps({"0x0003": {"cat": "props", "mesh": "flat.glb"}}))
    common = {"title": "Test", "credit": "Someone", "licence": "BSD 2-Clause", "licenceFile": "LICENSE", "folder": "."}
    (tmp_path / "sources.json").write_text(json.dumps({"name": "Test", "sets": [
        {**common, "id": "one", "kind": "recipes", "list": "a.json", "source": "Test", "commit": "0123456789abcdef0123456789abcdef01234567"},
        {**common, "id": "two", "kind": "models", "list": "b.json"}]}))
    out = tmp_path / "pack.zip"
    report = run.build(tmp_path / "sources.json", out, {"0x0001": "art", "0x0003": "gone"}, tmp_path)
    assert report["one"]["left out"] == {"no art in this client": 1}
    return out


class Inline:
    def __init__(self, workers, initializer, initargs):
        initializer(*initargs)

    def __enter__(self):
        return self

    def __exit__(self, *_):
        return False

    def map(self, work, items, chunksize):
        return map(work, items)


def test_a_built_pack_passes_its_own_check_and_holds_no_picture(pack):
    assert run.check(pack) == {"name": "Test", "objects": {"one": 1, "two": 1}, "choices": 1, "bytes": pack.stat().st_size}
    with zipfile.ZipFile(pack) as z:
        for name in z.namelist():
            assert PNG[8:40] not in z.read(name) and PNG.hex().encode() not in z.read(name)
        assert json.loads(z.read("choices.json"))["use"] == {"0x0001": "art"}


def test_a_few_objects_can_be_made_again_without_touching_the_rest(pack, tmp_path):
    before = pack.read_bytes()
    run.build(tmp_path / "sources.json", pack, {"0x0001": "art"}, tmp_path, {1})
    assert pack.read_bytes() == before


def rewrite(pack, change):
    with zipfile.ZipFile(pack) as z:
        files = {n: z.read(n) for n in z.namelist()}
    change(files)
    with zipfile.ZipFile(pack, "w") as z:
        for name, data in files.items():
            z.writestr(name, data)


def edit(name, change):
    def apply(files):
        data = json.loads(files[name])
        change(data)
        files[name] = json.dumps(data).encode()
    return apply


@pytest.mark.parametrize("change", [
    lambda f: f.update({"page_000.png": PNG}),
    lambda f: f.update({"notes.txt": b"hello"}),
    lambda f: f.update({"one.shapes": f["one.shapes"] + PNG}),
    lambda f: f.update({"LICENCE-one.txt": f["LICENCE-one.txt"] + PNG}),
    lambda f: f.update({"LICENCE-one.txt": b"art " + b"ab" * 32}),
    edit("pack.json", lambda d: d["sets"][0].update(artSha256="ab" * 32)),
    edit("pack.json", lambda d: d["sets"][0].update(title="ab" * 32)),
    edit("pack.json", lambda d: d["sets"][0].update(credit="")),
    edit("pack.json", lambda d: d["sets"][0].update(credit="iVBORw0KGgo" * 20)),
    edit("choices.json", lambda d: d["use"].update({"0x0002": "iVBORw0KGgo="})),
])
def test_a_pack_with_a_picture_a_hash_or_no_credit_is_refused(pack, change):
    rewrite(pack, change)
    with pytest.raises(ValueError):
        run.check(pack)


def test_the_leads_word_beats_the_reviewers_and_a_guess_counts_for_nothing(tmp_path):
    db = tmp_path / "review.db"
    with sqlite3.connect(db) as d:
        d.execute("create table model(id integer, source text)")
        d.execute("create table compare(graphic integer, ours integer, machine text, verdict text, lead_verdict text)")
        d.executemany("insert into model values(?,?)", [(1, "boxes"), (2, "from_art")])
        d.executemany("insert into compare values(?,?,?,?,?)", [
            (0x10, 1, "ours", None, None), (0x11, 1, "foo", "ours", None), (0x12, 2, "foo", "ours", None),
            (0x13, 1, "ours", "ours", "foo"), (0x14, 1, "foo", "foo", "ours"), (0x15, 2, "foo", "ours", None), (0x15, 1, "foo", "ours", None),
            (0x16, 1, "foo", "look_again", None)])
    assert run.choices(db, {"boxes": "two"}) == {"0x0011": "two", "0x0012": "art", "0x0014": "two", "0x0015": "two"}


if __name__ == "__main__":
    sys.exit(pytest.main([__file__, "-q"]))
