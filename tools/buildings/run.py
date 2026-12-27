"""Town buildings from the user's own UO client: inns, shops, guild halls, keeps, terraces, market stalls.

    python tools/buildings/run.py list                                  the specs
    python tools/buildings/run.py build SPEC --out DIR [--facing S]     map piece, door list, picture and multi
    python tools/buildings/run.py sheet --out DIR [SPEC ...]            one picture of every spec
    python tools/buildings/run.py put SPEC --project DIR --at X,Y       stand one on a World project's map
    python tools/buildings/run.py parts                                 every word a spec may use

SPEC is a name from `list` or a path to a spec file. Without --facing, `build` makes all four (S, E, N, W).
How to use it: tools/buildings/README.md. File formats: docs/data_formats.md, "Town buildings".
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))

from buildgen import spec as specs  # noqa: E402

FACINGS = ["S", "E", "N", "W"]


class Problem(Exception):
    """Something the user can fix, said in one sentence."""


def cmd_list(a) -> int:
    for path in specs.all_specs():
        s = specs.load(path)
        size = "x".join(str(v) for v in s.get("size", [])) or "-"
        print(f"{path.stem:28} {s.get('kind', ''):18} {size:8} {s.get('storeys', '')}")
    return 0


def _build(spec: dict, kit) -> dict:
    from buildgen import build as B
    try:
        return B.build(spec, kit)
    except (KeyError, IndexError, TypeError, AttributeError) as e:
        raise Problem(f"{spec.get('name')}: the spec has a value the generator does not know ({type(e).__name__}: {e}); "
                      "see `run.py parts`") from e
    except ValueError as e:
        raise Problem(f"{spec.get('name')}: {e}") from e


def failed(res: dict) -> list[str]:
    return [p["name"] for p in res["probes"] if not p["pass"]]


def cmd_build(a) -> int:
    from buildgen import output, stock
    from buildgen.kit import Kit
    path = specs.find(a.spec)
    spec = specs.load(path)
    if a.seed is not None:
        spec["seed"] = a.seed
    stock.client_data()
    name = path.stem                                  # the name `list` shows
    out = Path(a.out) / name
    kit, report = Kit(), []
    for facing in [a.facing] if a.facing else FACINGS:
        res = _build({**spec, "facing": facing}, kit)
        doc = output.write_building(res, out / facing, f"{name}_{facing}")
        row = {"facing": facing, "pass": res["pass"], "failed": failed(res), "statics": len(doc["statics"]),
               "doors": len(doc["doors"]), "multi": doc["multi"]}
        report.append(row)
        multi = "multi" if doc["multi"]["fits"] else f"no multi: {doc['multi']['why'][0]}"
        print(f"{name} {facing}: {'ok' if res['pass'] else 'FAILED ' + ', '.join(row['failed'])}, "
              f"{row['statics']} statics, {row['doors']} doors, {multi}")
    (out / "build.json").write_text(json.dumps({"spec": spec, "facings": report}, indent=1) + "\n", encoding="utf-8", newline="\n")
    print(f"written to {out}")
    return 0 if all(r["pass"] for r in report) else 1


def cmd_sheet(a) -> int:
    from PIL import Image

    from buildgen import pictures, stock
    from buildgen.kit import Kit
    paths = [specs.find(s) for s in a.spec] or specs.all_specs()
    stock.client_data()
    kit, tiles, bad = Kit(), [], []
    w, h = 520, 440
    for path in paths:
        spec = specs.load(path)
        res = _build({**spec, "facing": a.facing}, kit)
        if not res["pass"]:
            bad.append(f"{path.stem}: {', '.join(failed(res))}")
        tiles.append(pictures.labelled(pictures.framed(res, w, h), path.stem, 18))
    cols = min(a.cols, len(tiles))
    sheet = Image.new("RGB", (w * cols, h * ((len(tiles) + cols - 1) // cols)), (10, 14, 18))
    for k, tile in enumerate(tiles):
        sheet.paste(tile, ((k % cols) * w, (k // cols) * h))
    out = Path(a.out) / f"buildings_{a.facing}.png"
    out.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(out)
    for line in bad:
        print(f"FAILED {line}")
    print(f"{len(tiles)} buildings in {out}")
    return 1 if bad else 0


def cmd_put(a) -> int:
    from buildgen import output, put, stock
    from buildgen.kit import Kit
    try:
        x, y = (int(v) for v in a.at.split(","))
    except ValueError:
        raise Problem(f"--at takes two whole numbers, X,Y (got {a.at!r})") from None
    spec = specs.load(specs.find(a.spec))
    stock.client_data()
    res = _build({**spec, "facing": a.facing}, Kit())
    if not res["pass"]:
        raise Problem(f"{spec['name']} fails its checks ({', '.join(failed(res))}); it was not placed")
    from guo import load_config
    try:
        summary = put.put(output.piece(res), Path(a.project), (x, y), a.facet, a.level, load_config().client_version)
    except put.Refused as e:
        raise Problem(str(e)) from e
    print(json.dumps(summary, indent=1))
    return 0


def cmd_parts(a) -> int:
    from buildgen import furnish, parts, programs, shapes, themes
    cat = parts.catalogue()
    cat["kind"] = sorted(set(programs.PROGRAMS) | set(shapes.SHAPE_PROGRAMS) | {"stalls", "terrace"})
    cat["shape"] = list(shapes.SHAPES)
    cat["area_theme"] = themes.list_themes()
    cat["trade"] = sorted(programs.TRADES)
    cat["room_type"] = sorted(set(furnish.RECIPES) | {"bedroom", "kitchen", "scullery", "store", "strongroom", "office",
                                                      "hall", "common", "bank_hall"})
    cat["free"] = sorted(parts.FREE)
    print(json.dumps(cat, indent=1))
    return 0


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(prog="buildings", description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("list", help="the specs").set_defaults(fn=cmd_list)
    p = sub.add_parser("build", help="map piece, door list, picture and multi")
    p.add_argument("spec")
    p.add_argument("--out", required=True)
    p.add_argument("--facing", choices=FACINGS)
    p.add_argument("--seed", type=int)
    p.set_defaults(fn=cmd_build)
    p = sub.add_parser("sheet", help="one picture of every spec")
    p.add_argument("spec", nargs="*")
    p.add_argument("--out", required=True)
    p.add_argument("--facing", choices=FACINGS, default="S")
    p.add_argument("--cols", type=int, default=6)
    p.set_defaults(fn=cmd_sheet)
    p = sub.add_parser("put", help="stand one on a World project's map")
    p.add_argument("spec")
    p.add_argument("--project", required=True)
    p.add_argument("--at", required=True, help="X,Y: the map cell of the piece's north-west corner")
    p.add_argument("--facet", type=int, default=0)
    p.add_argument("--facing", choices=FACINGS, default="S")
    p.add_argument("--level", action="store_true", help="level the ground under it to the height at its door")
    p.set_defaults(fn=cmd_put)
    sub.add_parser("parts", help="every word a spec may use").set_defaults(fn=cmd_parts)
    a = ap.parse_args(argv)
    from buildgen.stock import ClientError
    try:
        return a.fn(a)
    except (Problem, specs.SpecError, ClientError) as e:
        print(f"[buildings] {e}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
