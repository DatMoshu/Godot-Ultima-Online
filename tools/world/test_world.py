"""Tests for tools/world: the texmap patch set on a made-up install (no game data needed).

    python tools/world/test_world.py
"""

from __future__ import annotations

import importlib.util
import json
import struct
import sys
import tempfile
import zipfile
from pathlib import Path
from types import SimpleNamespace

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("world_run", HERE / "run.py")
world = importlib.util.module_from_spec(spec)
spec.loader.exec_module(world)
uoart = world.uoart

FAILS: list[str] = []


def check(ok: bool, what: str) -> None:
    print(("ok   " if ok else "FAIL ") + what)
    if not ok:
        FAILS.append(what)


def fake_install(folder: Path, entries: int = 8) -> None:
    """texidx.mul and texmaps.mul with `entries` 64x64 textures, each one colour (its index)."""
    idx, mul = bytearray(), bytearray()
    for n in range(entries):
        idx += struct.pack("<iii", len(mul), 0x2000, 0)
        mul += struct.pack("<H", n + 1) * (64 * 64)
    (folder / "texidx.mul").write_bytes(bytes(idx))
    (folder / "texmaps.mul").write_bytes(bytes(mul))
    (folder / "TexTerr.def").write_text("# index {group}\n6 {2} 1\n", encoding="latin-1")


def snapshot_checks(root: Path, data: Path) -> None:
    project = root / "legacy"
    blocks = project / "blocks" / "0"
    blocks.mkdir(parents=True)
    # Only the first two columns need to exist in this synthetic facet.
    (data / "map0.mul").write_bytes(bytes(world.MAP_BLOCK * 1024))
    (data / "staidx0.mul").write_bytes(bytes(world.IDX_SIZE * 1024))
    (data / "statics0.mul").write_bytes(bytes(world.STATIC_SIZE))
    meta = project / "project.json"
    meta.write_text(json.dumps({"name": "legacy", "base": {"fingerprint": world.install_fingerprint(data)}}))
    cfg = SimpleNamespace(client_data=data)
    pack = root / "legacy.zip"
    journal = project / ".block-transaction.json"

    def body(x, z):
        return json.dumps({"format": 1, "facet": 0, "block": [x, 0], "statics": [],
                           "land": [" ".join([f"0001:{z}"] * 8)] * 8})

    journal.write_text(json.dumps([{"Facet": 0, "Bx": x, "By": 0, "Text": body(x, 1)} for x in range(2)]))
    for x in range(2):
        (blocks / f"{x}_0.json").write_text(body(x, 2 - x))
    for verb, action in [("export", lambda: world.cmd_export(cfg, project, root / "partial", False)),
                         ("pack", lambda: world.cmd_pack(cfg, project, pack))]:
        try:
            action()
        except OSError as error:
            check("Reopen" in str(error), f"{verb} refuses an interrupted legacy save")
        else:
            check(False, f"{verb} accepted an interrupted legacy save")
    check(not pack.exists() and not (root / "partial").exists(), "no partial output")
    (blocks / "0_0.json").write_text(body(0, 1))
    journal.unlink()
    with world.saved_blocks(project):
        if sys.platform == "win32":
            import ctypes
            open_file = ctypes.WinDLL("kernel32", use_last_error=True).CreateFileW
            open_file.restype = ctypes.c_void_p
            handle = open_file(str(meta), 0x80000000, 0, None, 3, 0, None)
            denied = handle == ctypes.c_void_p(-1).value
            if not denied:
                ctypes.windll.kernel32.CloseHandle(ctypes.c_void_p(handle))
            check(denied and ctypes.get_last_error() == 32, "first writer excluded while taking snapshot")
        else:
            import fcntl
            with meta.open("rb") as writer:
                try:
                    fcntl.flock(writer, fcntl.LOCK_EX | fcntl.LOCK_NB)
                except BlockingIOError:
                    check(True, "first writer excluded while taking snapshot")
                else:
                    check(False, "first writer acquired snapshot lock")
    for z in (1, 2):
        if z == 2:
            (project / ".block-edits.log").write_bytes(b"")
            for x in range(2):
                (blocks / f"{x}_0.json").write_text(body(x, z))
        snap = world.project_blocks(project)[0]
        check(len(snap) == 2 and all(list(b.land_z) == [z] * 64 for b in snap.values()), f"whole snapshot at {z}")
        out = root / f"map-{z}"
        check(world.cmd_export(cfg, project, out, False, ul_root=root / "live") == 0, f"export at {z}")
        with world.open_facet(out, 0) as facet:
            check(all(list(facet.read(x, 0).land_z) == [z] * 64 for x in range(2)), "whole exported map")
        check(world.cmd_pack(cfg, project, pack) == 0, f"pack at {z}")
        with zipfile.ZipFile(pack) as archive:
            check(all(archive.read(f"legacy/blocks/0/{x}_0.json").decode() == body(x, z) for x in range(2)), "whole pack")
        if z == 1:
            check(not (project / ".block-edits.log").exists(), "generated project needs no writes")


def main() -> int:
    from PIL import Image

    with tempfile.TemporaryDirectory() as tmp:
        tmp = Path(tmp)
        data, out, project = tmp / "install", tmp / "export", tmp / "project"
        for f in (data, out, project / "assets" / "art" / "texmaps"):
            f.mkdir(parents=True)
        (project / "project.json").write_text("{}")
        log = project / ".block-edits.log"
        log.write_bytes(b"unfinished")
        try:
            world.project_blocks(project)
        except OSError as error:
            check("Reopen" in str(error), "export requires recovery of a crashed save")
        else:
            check(False, "export refused a partial snapshot")
        log.write_bytes(b"")
        check(not world.project_blocks(project), "export accepts a drained project")
        fake_install(data)
        snapshot_checks(tmp, data)
        before = {f: (data / f).read_bytes() for f in ("texidx.mul", "texmaps.mul")}
        # one texmap: a 64x64 gradient, replacing entry 3
        png = project / "assets" / "art" / "texmaps" / "0x0003.png"
        im = Image.new("RGB", (64, 64))
        im.putdata([(x * 4, y * 4, 128) for y in range(64) for x in range(64)])
        im.save(png)
        texmaps = uoart.project_assets(project)["texmaps"]
        check([i for i, _ in texmaps] == [3], "the project's texmaps are found by index")

        lines, files = [], {}
        check(world.export_texmaps(data, texmaps, out, lines, files) == 0, "a 64x64 texmap exports")
        check(any(line.startswith("texmaps.mul=") for line in lines) and any(line.startswith("texidx.mul=") for line in lines),
              "files_override gains texmaps.mul and texidx.mul")
        cfg = SimpleNamespace(client_data=data)
        check(world.verify_texmaps(cfg, texmaps, out) == 0, "verify decodes it back and finds every other entry untouched")
        check(all((data / f).read_bytes() == b for f, b in before.items()), "the install is not written")

        # the loader's reading of the patched entry: offset past the install's data, 0x2000 long
        at, length, _ = struct.unpack_from("<iii", (out / "texidx.mul").read_bytes(), 3 * uoart.TEXIDX_RECORD)
        size, px = uoart.decode_texmap((out / "texmaps.mul").read_bytes()[at:at + length])
        check(at == len(before["texmaps.mul"]) and length == 0x2000 and size == 64, "the entry is appended, 64x64")
        check(px[0] == uoart.to16(0, 0, 128, 255, True) and px[63] == uoart.to16(252, 0, 128, 255, True),
              "its pixels are the PNG's in UO colour, row by row")

        # a changed byte is caught
        raw = bytearray((out / "texmaps.mul").read_bytes())
        raw[at + 10] ^= 0xFF
        (out / "texmaps.mul").write_bytes(bytes(raw))
        check(world.verify_texmaps(cfg, texmaps, out) == 1, "a changed pixel fails verify")

        # a wrong size or an index past texidx is refused
        bad = project / "assets" / "art" / "texmaps" / "0x0004.png"
        Image.new("RGB", (44, 44)).save(bad)
        check(world.export_texmaps(data, [(4, bad)], out, [], {}) == 1, "a texmap that is not 64 or 128 square is refused")
        check(world.export_texmaps(data, [(99, png)], out, [], {}) == 1, "an index past the install's texidx is refused")
        check(world.texterr_redirected(data) == {6}, "TexTerr.def's redirected indices are read")

    print(f"test_world: {'OK' if not FAILS else 'FAILED'} ({len(FAILS)} failing)")
    return 0 if not FAILS else 1


def test_world() -> None:
    FAILS.clear()
    assert main() == 0, f"test_world failed: {FAILS}"


if __name__ == "__main__":
    sys.exit(main())
