#!/usr/bin/env python3
"""model_pack - build and check a pack of 3D models for the 3D views (docs/data_formats.md, "Downloaded models").

A pack holds shapes and, for every face, the place in UO's own art that paints it. The client paints the shapes from the
player's own UO files. The pack holds no picture, no colour and no hash of a UO file, and this tool refuses to write or
accept one that does.

    run.py build --sources FILE --out PACK.zip [--choices FILE]
    run.py build ... --only 0x3E59,0x3E5B        make these again and keep the rest of PACK.zip as it is
    run.py choices --review DB --out FILE        which set to use where a reviewer preferred another one
    run.py check PACK.zip                        read a pack the way the client does

It reads the UO install (UO_CLIENT_DATA) for the size of each piece of art, and never writes to it.
"""

from __future__ import annotations

import argparse
import functools
import json
import os
import re
import sqlite3
import struct
import sys
import zipfile
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent)]

import paint  # noqa: E402
import shapes
import tidy  # noqa: E402
from guo import uoread  # noqa: E402
from guo.config import load_config  # noqa: E402

VERSION = 1
FORMAT = "guo-model-pack"
ART_CHOICE = "art"      # this object keeps the shape the client reads from its art
ROLES = ("unknown body top underside end tread riser reveal sill soffit pane leaf roofSlope roofGable cloth tiller").split()
FACE_KEYS = {"normal", "vertices", "role", "flags", "partId", "texture", "fallback", "opacityPolicy", "materialPart"}
RULE_KEYS = {"kind", "graphic", "quarterTurns", "faceIndex", "swatchX", "swatchY", "swatchW", "swatchH", "rgb"}
RULE_KINDS = {"self", "mirror", "sibling", "swatch", "flat"}
SET_KEYS = {"id", "title", "credit", "licence", "licenceFile", "source", "commit", "file", "objects"}
PICTURES = (b"\x89PNG", b"\xff\xd8\xff", b"DDS ", b"GIF8", b"RIFF", b"\xabKTX", b"II*\0", b"MM\0*", b"glTF")
MODEL_HEIGHT = 4 / (22 * 2 ** .5)       # one UO height unit in tiles, in a glTF model
SMALLEST = 1 / 64                       # a face thinner than this shows nothing


class Refused(ValueError):
    pass


def _numbers(values, count: int, what: str) -> list[float]:
    if isinstance(values, dict):
        if set(values) != {"x", "y", "z"}:
            raise Refused(f"{what}: unknown fields {sorted(values)}")
        values = [values["x"], values["y"], values["z"]]
    if not isinstance(values, list) or len(values) != count or not all(type(v) in (int, float) for v in values):
        raise Refused(f"{what}: expected {count} numbers")
    return values


def _rule(raw: dict, what: str) -> paint.Rule:
    if set(raw) - RULE_KEYS or raw.get("kind") not in RULE_KINDS:
        raise Refused(f"{what}: a paint rule this tool does not know: {sorted(set(raw) - RULE_KEYS) or raw.get('kind')}")
    if any(type(v) is not int for k, v in raw.items() if k != "kind" and v is not None):
        raise Refused(f"{what}: a paint rule holds something other than numbers")
    get = lambda key, other=0: other if raw.get(key) is None else raw[key]  # noqa: E731
    # A flat colour was taken from UO's picture, so it stays out: the client uses the average of the player's art.
    return paint.Rule(raw["kind"], get("graphic"), get("quarterTurns"), get("faceIndex", -2),
                      (get("swatchX"), get("swatchY"), get("swatchW"), get("swatchH")))


def recipe(mesh: dict, what: str) -> list[paint.Plane]:
    """The faces of an UltimateAssets mesh.json. Only known fields are read, and an unknown one in a face is an error."""
    planes = []
    for number, face in enumerate(mesh.get("faces") or []):
        where = f"{what} face {number}"
        if set(face) - FACE_KEYS:
            raise Refused(f"{where}: unknown fields {sorted(set(face) - FACE_KEYS)}")
        corners = np.array([_numbers(v, 3, where) for v in face["vertices"]], float)
        planes.append(paint.Plane(corners, ROLES.index(face["role"]), face.get("opacityPolicy") == "opaque",
                                  "twoSided" in str(face["flags"]), int(face["partId"] or 0),
                                  _rule(face["texture"], where), _rule(face["fallback"], where)))
        normal = np.array(_numbers(face["normal"], 3, where), float)
        plane = planes[-1]
        if plane.normal @ normal < 0:
            plane.normal = -plane.normal
    return planes


def model(data: bytes, what: str) -> list[paint.Plane]:
    """The triangles of a .glb: positions and indices, nothing else. Its picture is never looked at."""
    if data[:4] != b"glTF":
        raise Refused(f"{what} is not a .glb")
    length = struct.unpack_from("<I", data, 12)[0]
    doc, body = json.loads(data[20:20 + length]), data[28 + length:]

    def read(index: int) -> np.ndarray:
        a = doc["accessors"][index]
        view = doc["bufferViews"][a["bufferView"]]
        kind, width = np.dtype({5121: "u1", 5123: "<u2", 5125: "<u4", 5126: "<f4"}[a["componentType"]]), {"SCALAR": 1, "VEC3": 3}[a["type"]]
        if view.get("byteStride", kind.itemsize * width) != kind.itemsize * width:
            raise Refused(f"{what}: interleaved models are not read")
        return np.frombuffer(body, kind, a["count"] * width, view.get("byteOffset", 0) + a.get("byteOffset", 0)).reshape(-1, width)

    planes = []
    for node in doc["nodes"]:
        if "mesh" not in node:
            continue
        if {"matrix", "rotation", "scale", "children"} & set(node):
            raise Refused(f"{what}: turned or nested parts are not read")
        for part, piece in enumerate(doc["meshes"][node["mesh"]]["primitives"]):
            points = read(piece["attributes"]["POSITION"]).astype(float) + node.get("translation", [0, 0, 0])
            points = np.stack([points[:, 0] * 22, 22 + points[:, 2] * 22, points[:, 1] / MODEL_HEIGHT], -1)
            for triangle in read(piece["indices"]).reshape(-1, 3):
                plane = paint.Plane(points[triangle.astype(int)], 0, True, False, part, paint.Rule(), paint.Rule("mirror"))
                plane.normal = -plane.normal     # x east, z south, y up turns the other way round
                planes.append(plane)
    return planes


def _one(job: tuple) -> tuple[shapes.Shape | None, str]:
    kind, graphic, category, path, sizes = job
    what = f"0x{graphic:04X}"
    if graphic not in sizes:
        return None, "no art in this client"
    try:
        data = Path(path).read_bytes()
    except FileNotFoundError:
        return None, "its file is missing"
    planes = recipe(json.loads(data.decode("utf-8-sig")), what) if kind == "recipes" else model(data, what)
    planes_ok = [p for p in planes if np.ptp(p.corners, 0).max() >= SMALLEST]
    if not planes_ok:
        return None, "no faces"
    for plane in planes:
        # Roof art is ragged at its rim. Drawn as it is, the pieces of a roof would leave holes between them.
        plane.opaque |= plane.role in (ROLES.index("roofSlope"), ROLES.index("roofGable")) and category == "world"
    finish = finishes().get(graphic) if kind == "recipes" else None
    faces = paint.plan(graphic, planes, sizes, finish if finish and all(row[0] in sizes for row in finish.values() if row) else None,
                       painted if _art else None, category == "world")
    faces = tidy.tidy(faces, category == "props")
    return (shapes.Shape(graphic, category, faces), "") if faces else (None, "no faces")


@functools.lru_cache(1)
def finishes() -> dict[int, dict[str, tuple]]:
    return {int(graphic, 16): {part: (int(row[0], 16), *row[1:]) if row else () for part, row in entry["parts"].items()}
            for entry in json.loads((HERE / "finishes.json").read_text(encoding="utf-8"))["finishes"] for graphic in entry["graphics"]}


_art: uoread.Art | None = None


@functools.lru_cache(512)
def painted(graphic: int) -> np.ndarray:
    """Which pixels of a piece of art UO painted, and one pixel around them. Its colours are skipped unread."""
    raw = _art.get_static(graphic)
    width, height = struct.unpack_from("<HH", raw, 4)
    rows = struct.unpack_from(f"<{height}H", raw, 8)
    mask = np.zeros((height, width), bool)
    for y, row in enumerate(rows):
        at, x = 8 + 2 * height + 2 * row, 0
        while True:
            skip, run = struct.unpack_from("<HH", raw, at)
            if not skip and not run:
                break
            x += skip
            mask[max(0, y - 1):y + 2, max(0, x - 1):x + run + 1] = True
            x += run
            at += 4 + 2 * run
    return mask


def art_sizes(client: Path) -> dict[int, tuple[int, int]]:
    art, sizes = uoread.Art(client), {}
    for graphic in range(0x10000):
        raw = art.get_static(graphic)
        if raw and len(raw) >= 8:
            width, height = struct.unpack_from("<HH", raw, 4)
            if 0 < width <= 1024 and 0 < height <= 1024:
                sizes[graphic] = (width, height)
    return sizes


def jobs(entry: dict, base: Path, sizes: dict) -> list[tuple]:
    """Each object of a set: a JSON list {graphic: {"cat", "mesh"}} and the folder its files are in."""
    folder = base / entry["folder"]
    listing = json.loads((base / entry["list"]).read_text(encoding="utf-8"))
    return [(entry["kind"], int(g, 0), row.get("cat") or "props", str(folder / row["mesh"]), sizes)
            for g, row in listing.items() if row.get("mesh")]


def _text(data) -> bytes:
    return (json.dumps(data, indent=1, sort_keys=True) + "\n").encode()


def build(sources: Path, out: Path, choices: dict | None, client: Path, only: set[int] | None = None) -> dict:
    workers = max(1, min(12, (os.cpu_count() or 4) - 4))
    plan = json.loads(sources.read_text(encoding="utf-8"))
    sizes, files, sets, report = art_sizes(client), {}, [], {}
    kept = {}
    if only:
        check(out)
        with zipfile.ZipFile(out) as z:
            kept = {e["id"]: shapes.read(z.read(f"{e['id']}.shapes"))[0] for e in plan["sets"]}
    for entry in plan["sets"]:
        work = [job for job in jobs(entry, sources.parent, None) if not only or job[1] in only]
        # Hand each worker the table once, not with every job.
        with ProcessPoolExecutor(workers, initializer=_start, initargs=(sizes, client)) as pool:
            done = list(pool.map(_with_sizes, work, chunksize=40))
        made = [s for s, _ in done if s] + [s for s in kept.get(entry["id"], []) if s.graphic not in only]
        skipped: dict[str, int] = {}
        for _, why in done:
            if why:
                skipped[why] = skipped.get(why, 0) + 1
        name = entry["id"]
        used = {s.graphic for s in made} | {f.art for s in made for f in s.faces}
        files[f"{name}.shapes"] = shapes.write(made, {g: sizes[g] for g in used})
        files[f"LICENCE-{name}.txt"] = (sources.parent / entry["licenceFile"]).read_bytes().replace(b"\r\n", b"\n")
        sets.append({"id": name, "title": entry["title"], "credit": entry["credit"], "licence": entry["licence"],
                     "licenceFile": f"LICENCE-{name}.txt", "source": entry.get("source", ""),
                     "commit": entry.get("commit", ""), "file": f"{name}.shapes", "objects": len(made)})
        report[name] = {"objects": len(made), "faces": sum(len(s.faces) for s in made), "left out": skipped}
    known = {s["id"] for s in sets} | {ART_CHOICE}
    use = {g: c for g, c in (choices or {}).items() if c in known}
    files["pack.json"] = _text({"format": FORMAT, "version": VERSION, "name": plan["name"], "sets": sets})
    files["choices.json"] = _text({"version": 1, "use": use})
    out.parent.mkdir(parents=True, exist_ok=True)
    part = out.with_name(out.name + ".part")
    with zipfile.ZipFile(part, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for name in sorted(files):
            z.writestr(zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0)), files[name], zipfile.ZIP_DEFLATED)
    try:
        check(part)
        part.replace(out)
    finally:
        part.unlink(missing_ok=True)
    return {**report, "choices": len(use), "bytes": out.stat().st_size}


_sizes: dict = {}


def _start(sizes: dict, client: Path | None = None) -> None:
    global _sizes, _art
    _sizes, _art = sizes, client and uoread.Art(client)


def _with_sizes(job: tuple):
    return _one((*job[:-1], _sizes))


def check(pack: Path) -> dict:
    """Accepts only what the format names. A picture, a colour, a hash or an unknown file is refused."""
    with zipfile.ZipFile(pack) as z:
        names = z.namelist()
        if len(names) != len(set(names)) or "pack.json" not in names or "choices.json" not in names:
            raise Refused("this is not a model pack")
        body = {n: z.read(n) for n in names}
    info, choice = json.loads(body["pack.json"]), json.loads(body["choices.json"])
    if set(info) != {"format", "version", "name", "sets"} or info["format"] != FORMAT or info["version"] != VERSION:
        raise Refused("this is not a model pack of a version this tool knows")
    allowed, counts = {"pack.json", "choices.json"}, {}
    for entry in info["sets"]:
        if set(entry) != SET_KEYS or not re.fullmatch(r"[a-z0-9]{1,16}", entry["id"]) or entry["id"] == ART_CHOICE:
            raise Refused("a set has unknown fields or a bad name")
        if entry["file"] != f"{entry['id']}.shapes" or entry["licenceFile"] != f"LICENCE-{entry['id']}.txt":
            raise Refused(f"set {entry['id']} names files that are not its own")
        if not entry["credit"] or not entry["licence"] or not re.fullmatch(r"([0-9a-f]{40})?", entry["commit"]):
            raise Refused(f"set {entry['id']} has no credit or licence, or a bad commit")
        allowed |= {entry["file"], entry["licenceFile"]}
        found, _ = shapes.read(body[entry["file"]])
        if len(found) != entry["objects"]:
            raise Refused(f"set {entry['id']} does not hold the number of objects it names")
        counts[entry["id"]] = len(found)
    if set(names) != allowed:
        raise Refused(f"files that do not belong in a pack: {sorted(set(names) ^ allowed)}")
    if set(choice) != {"version", "use"} or choice["version"] != 1 or not all(
            re.fullmatch(r"0x[0-9A-F]{4}", g) and c in {*counts, ART_CHOICE} for g, c in choice["use"].items()):
        raise Refused("choices.json holds something other than choices")
    for name, data in body.items():
        if name.endswith(".shapes"):
            continue        # read() above gave every byte a meaning
        if any(mark in data for mark in PICTURES) or b"\0" in data:
            raise Refused(f"{name} holds a picture")
        words = data.decode("utf-8")
        commits = [entry["commit"] for entry in info["sets"]] if name == "pack.json" else []
        if any(w not in commits for w in re.findall(r"\b[0-9a-fA-F]{32,}\b", words)) or re.search(r"[A-Za-z0-9+/]{120,}", words):
            raise Refused(f"{name} holds a hash or packed data")
    return {"name": info["name"], "objects": counts, "choices": len(choice["use"]), "bytes": pack.stat().st_size}


def choices(review: Path, sets: dict[str, str]) -> dict[str, str]:
    """The objects a person judged. The lead's word comes first, then the reviewer's; a guess by a program is not used."""
    with sqlite3.connect(f"file:{review.as_posix()}?mode=ro", uri=True, timeout=30) as db:
        rows = db.execute("select c.graphic, m.source, c.verdict, c.lead_verdict from compare c join model m on m.id = c.ours "
                          "where c.verdict in ('ours', 'foo') or c.lead_verdict in ('ours', 'foo')").fetchall()
    use, order = {}, [*sets, None]
    for lead in (True, False):
        decided = dict(use)
        for graphic, source, verdict, lead_verdict in sorted(rows, key=lambda r: order.index(r[1] if r[1] in sets else None)):
            word = lead_verdict if lead else verdict
            if word in ("ours", "foo") and f"0x{graphic:04X}" not in decided and use.get(f"0x{graphic:04X}") in (None, "foo"):
                use[f"0x{graphic:04X}"] = "foo" if word == "foo" else sets.get(source, ART_CHOICE)
    return dict(sorted((g, c) for g, c in use.items() if c != "foo"))


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    p = commands.add_parser("build")
    p.add_argument("--sources", type=Path, required=True)
    p.add_argument("--out", type=Path, required=True)
    p.add_argument("--choices", type=Path)
    p.add_argument("--only", type=lambda text: {int(g, 16) for g in text.split(",")}, metavar="GRAPHICS")
    p = commands.add_parser("choices")
    p.add_argument("--review", type=Path, required=True)
    p.add_argument("--out", type=Path, required=True)
    p.add_argument("--set", action="append", default=[], metavar="SOURCE=SET", help="a source in the review and its set in the pack")
    p = commands.add_parser("check")
    p.add_argument("pack", type=Path)
    args = parser.parse_args(argv)
    try:
        if args.command == "build":
            use = json.loads(args.choices.read_text(encoding="utf-8"))["use"] if args.choices else None
            result = build(args.sources, args.out, use, Path(load_config().client_data), args.only)
        elif args.command == "choices":
            use = choices(args.review, dict(s.split("=", 1) for s in args.set))
            args.out.write_bytes(_text({"version": 1, "use": use}))
            result = {"choices": len(use)}
        else:
            result = check(args.pack)
    except (ValueError, KeyError, OSError, zipfile.BadZipFile, sqlite3.Error) as error:
        print(f"[model_pack] refused: {error}", file=sys.stderr)
        return 1
    print("[model_pack] " + json.dumps(result))
    return 0


if __name__ == "__main__":
    sys.exit(main())
