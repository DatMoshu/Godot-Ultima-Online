#!/usr/bin/env python3
"""uohd_assets - check the optional files of the UOHD views (ADR-0062).

GUO ships none of these files, because each is made from UO client data or belongs to someone else. The views work
without any of them. This tool says which are installed, whether the client will accept them and how to get the rest:

    run.py check               every input: found or missing, valid or not, and what the client does without it
    run.py sample --out DIR    a tiny pack of drawn bricks, with no game data in it, for tests

It reads the UO install (UO_CLIENT_DATA) and never writes to it. The files belong in UOHD_ASSETS_DIRECTORY, or in the
uohd folder of the workspace.

Exit 0 when everything installed is usable, 1 when something installed is broken, 2 when the sample cannot be written.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import struct
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent)]

import pack  # noqa: E402
import walls  # noqa: E402
from guo.config import launcher_settings, load_config, native_path  # noqa: E402

VERSION = 1

# ClassicUO's table (HuesHelper): five bits to eight.
_FIVE = [i * 255 // 31 for i in range(32)]


def colour(value: int) -> int:
    if not value:
        return 0
    return _FIVE[value >> 10 & 31] << 24 | _FIVE[value >> 5 & 31] << 16 | _FIVE[value & 31] << 8 | 255


class Folders:
    """Where the client looks (Render/Uohd/UohdAssets.cs): keep the two in step."""

    def __init__(self) -> None:
        self.config = load_config()
        settings = launcher_settings(self.config.root)

        def get(key: str) -> str:
            return native_path(os.path.expandvars(os.environ.get(key) or settings.get(key) or "")).strip()

        self.root = Path(get("UOHD_ASSETS_DIRECTORY") or self.config.workspace_dir / "uohd")
        self.client = Path(self.config.client_data) if str(self.config.client_data) not in ("", ".") else None

        def models(key: str, name: str) -> Path:
            if get(key):
                return Path(get(key))
            shared = self.root / name
            legacy = self.client / name if self.client else None
            return legacy if not shared.is_dir() and legacy and legacy.is_dir() else shared

        self.world = models("UOHD_WORLD_MODELS_DIRECTORY", "world_models")
        self.characters = models("UOHD_MODELS_DIRECTORY", "models3d")
        self.shapes = self.root / "shapes" / "shapes.jsonl"
        self.rooms = self.root / "enclosures"


def check_world(folders: Folders) -> str:
    info = pack.inspect(folders.world)
    return f"{info['graphics']} graphics on {info['pages']} pages"


def check_characters(folders: Folders) -> str:
    bodies = [p for p in (folders.characters / "bodies").glob("body_*.*") if p.suffix in (".glb", ".json")]
    if not bodies:
        raise ValueError("the bodies folder holds no body_<id>.glb")
    for path in bodies:
        if path.suffix == ".glb" and path.open("rb").read(4) != b"glTF":
            raise ValueError(f"{path.name} is not a glTF binary")
        if path.stat().st_size > 64 << 20:
            raise ValueError(f"{path.name} is over the client's 64 MB limit")
    return f"{len(bodies)} bodies"


def check_shapes(folders: Folders) -> str:
    text = folders.shapes.read_text(encoding="utf-8")
    records = sum(line.lstrip().startswith("{") for line in text.splitlines())
    if not records:
        raise ValueError("no records")
    return f"{records} footprints (they must be the same file the shard uses)"


def room_contract(path: Path) -> tuple[int, str]:
    data = path.read_bytes()
    magic, version, facet, _, length = struct.unpack_from("<iiiQi", data, 0)
    if magic != 0x414D4F55 or version != 1 or not 0 <= length <= 1 << 20:
        raise ValueError(f"{path.name} is not a version 1 room archive")
    return facet, data[24:24 + length].decode("utf-8")


def check_rooms(folders: Folders) -> str:
    """Room data fits one exact set of map and art files. Name the file that differs instead of just 'mismatch'."""
    facets = sorted(p.parent for p in folders.rooms.glob("*/topology.uoma"))
    hashes: dict[Path, str] = {}
    for folder in facets:
        facet, contract = room_contract(folder / "topology.uoma")
        if str(facet) != folder.name:
            raise ValueError(f"the archive in {folder.name} is for facet {facet}")
        for line in contract.splitlines()[1:]:
            kind, name, expected = line.split(" ")
            source = (folders.client if kind == "asset" else folders.shapes.parent) or Path("?")
            path = source / name
            if kind == "shape" and name.endswith("overrides.jsonl") and not path.exists():
                path = HERE.parent.parent / "godot/GUO/src/Game/Shapes" / name
            if not path.exists():
                raise ValueError(f"facet {facet} was baked with {name}, which is missing here")
            if path not in hashes:
                hashes[path] = hashlib.sha256(path.read_bytes()).hexdigest()
            if hashes[path] != expected.lower():
                raise ValueError(f"facet {facet} was baked from a different {name} than yours")
    return f"{len(facets)} facets, all matching this install"


INPUTS = [
    ("World models", lambda f: f.world / "models.bin", check_world, "buildings are shaped from the original art, other props are pictures",
     "not needed. Models of your own, or somebody else's, win over the shapes GUO makes"),
    ("Characters", lambda f: f.characters / "bodies", check_characters, "people and animals use the original sprites",
     "not public. GUO has no source it may point to; the original sprites are the supported look"),
    ("Footprints", lambda f: f.shapes, check_shapes, "sub-tile walking checks whole tiles, as ClassicUO does",
     "from the UOHD shard you play on; it must match the shard's own copy, so GUO does not make one"),
    ("Room data", lambda f: next(iter(sorted(f.rooms.glob("*/topology.uoma"))), f.rooms / "0" / "topology.uoma"),
     check_rooms, "roofs lift by ClassicUO's height rule",
     "from the UOHD project, baked from exactly your map files; there is no public baker yet"),
]


def check(as_json: bool) -> int:
    folders, rows, broken = Folders(), [], 0
    for name, where, test, without, source in INPUTS:
        path = where(folders)
        state, detail = "missing", ""
        if path.exists():
            try:
                state, detail = "ok", test(folders)
            except (ValueError, KeyError, OSError, struct.error, UnicodeDecodeError) as error:
                state, detail, broken = "broken", str(error), broken + 1
        rows.append({"input": name, "state": state, "path": str(path), "detail": detail, "without": without, "source": source})
    if as_json:
        print(json.dumps({"root": str(folders.root), "inputs": rows}, indent=2))
        return 1 if broken else 0
    client = folders.client
    print(f"UOHD views: optional files. Shared folder: {folders.root}")
    print(f"  UO install    {'ok     ' if client and client.is_dir() else 'MISSING'}  {client or 'set UO_CLIENT_DATA in config.local.bat'}")
    for row in rows:
        print(f"  {row['input']:<13} {row['state'].upper() if row['state'] == 'broken' else row['state']:<8} {row['path']}")
        if row["detail"]:
            print(f"{'':25}{row['detail']}")
        if row["state"] != "ok":
            print(f"{'':25}without it: {row['without']}")
            print(f"{'':25}get it:     {row['source']}")
    print("Nothing here is required. The views are under Options, 3D view; GUO_UOHD_WORLD=1 shows their extras.")
    return 1 if broken else 0


def writable(folder: Path) -> str | None:
    """A pack someone else made is theirs. Only replace a folder this tool wrote, or an empty one."""
    if (folder / "models.bin").exists() and not (folder / "generated.json").exists():
        return f"{folder} holds a pack this tool did not make. Choose another folder with --out."
    return None


def sample_art(axis: str, height: int = 80) -> tuple[int, int, list[int]]:
    """A brick strip standing on the tile's south (x) or east (y) edge, drawn here, from no game file."""
    width, tall = 44, height + 22
    art = [0] * (width * tall)
    for step in range(22):
        column = step if axis == walls.ALONG_X else 43 - step
        foot = tall - 22 + step + 1
        for lift in range(height):
            course = lift // 8
            mortar = lift % 8 == 0 or (step + course % 2 * 5) % 11 == 0
            art[(foot - 1 - lift) * width + column] = 0x6318 if mortar else 0x5143 + (course & 1)
    return width, tall, art


def sample(out: Path) -> int:
    if refusal := writable(out):
        print(refusal)
        return 2
    models = []
    for graphic, axes in ((1, "x"), (2, "y"), (3, "xy")):
        pieces = [sample_art(a) for a in axes]
        width, height, art = pieces[0]
        for _, _, other in pieces[1:]:
            art = [a or b for a, b in zip(art, other)]
        models.append(pack.Model(graphic, "sample", [q for p in walls.planes(width, height, art) for q in walls.quads(p, width, height, art, 20, colour)]))
    summary = pack.write(out, models, {"version": VERSION, "sample": True})
    pack.inspect(out)
    print(f"Sample pack: {summary['graphics']} graphics, {summary['quads']} walls, no game data. Written to {out}")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command")
    look = commands.add_parser("check", help="what is installed, and is it usable")
    look.add_argument("--json", action="store_true")
    tiny = commands.add_parser("sample", help="a tiny pack with no game data")
    tiny.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    if args.command == "sample":
        return sample(args.out)
    return check(getattr(args, "json", False))


if __name__ == "__main__":
    sys.exit(main())
