#!/usr/bin/env python3
"""GUO's older towns: one generated town, and the shard proof for maps built with towns before.

    python tools/mapgen_districts/run.py town --out DIR [--preset market_town] [--seed 1]
    python tools/mapgen_districts/run.py stage --out DIR
    python tools/mapgen_districts/run.py prove --out DIR [--min-free-gb 12]

town: one GUO town (town.py, presets in towns.json): DIR/plan.json, the district folder and preview.png.
tools/world import lays it on a map.

stage and prove need a folder an earlier `build` made: stage writes DIR/stage (tools/world export of the map plus the
districts' multis, read back); prove walks it on the private shard (tools/editor_shard), town by town, and writes
report.json and walk.mp4 to DIR/proof. `build` placed towns on maps of the old map generator and left with it.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE))

from guo import load_config  # noqa: E402

import compose  # noqa: E402


def cmd_build(cfg, a) -> int:
    print("[mapgen_districts] build placed towns on maps of the old map generator, which is gone. The new one "
          "(tools/mapgen) will place its own towns. 'town' still makes a single town.", file=sys.stderr)
    return 2


def cmd_town(cfg, a) -> int:
    import town
    out = a.out.resolve()
    plan = town.plan(a.preset, a.seed)
    record = town.build(plan, out, cfg)
    png = town.preview(cfg, out, out / "preview.png")
    print(json.dumps({"town": record["name"], "status": record["status"], "houses": record["houses"],
                      "problems": record["problems"], "notes": plan["notes"], "preview": str(png)}, indent=1))
    return 0 if record["status"] == "native-valid" else 1


def cmd_stage(cfg, a) -> int:
    from layout_import import deploy
    out = a.out.resolve()
    return deploy.district_stage(cfg, out / "built", out / "stage")


def cmd_prove(cfg, a) -> int:
    sys.path.insert(0, str(cfg.tools / "multi"))
    import hashlib
    import os
    import shutil
    import prove
    out = a.out.resolve()
    built, stage, proof = out / "built", out / "stage", out / "proof"
    district = json.loads((built / "district.json").read_text(encoding="utf-8"))
    scene_built = json.loads((built / "scene.json").read_text(encoding="utf-8"))
    staged = json.loads((stage / "scenes.json").read_text(encoding="utf-8"))[district["name"]]
    parts = [(district["name"] + "." + p["name"], p["id"], p["centre"][0], p["centre"][1], p.get("doors", []))
             for p in staged["parts"]]
    # the recorder stops at 15 minutes: each town walks its arrival and the first --town-stops of its tour
    stops, kept = [], {}
    for t in scene_built["tour"]:
        town = t["name"].split("_", 1)[0]
        kept[town] = kept.get(town, 0) + 1
        if not a.town_stops or kept[town] <= a.town_stops + 3:
            stops.append((t["name"], t["x"], t["y"], t["z"]))
    jumps = scene_built.get("jumps", {})
    h = hashlib.sha256()
    for path in sorted(stage.glob("*.mul")) + sorted(stage.glob("*.uop")):
        h.update(path.name.encode())
        h.update(path.read_bytes())
    shard_name = "GUO-Towns-" + h.hexdigest()[:12]
    cache_root = Path(os.environ.get("ProgramData") or Path.home()).resolve()
    cache = cache_root / shard_name
    made = not cache.exists()
    proof.mkdir(parents=True, exist_ok=True)
    try:
        rc = prove.session(cfg, stage, proof, parts, (*district["origin"], 0), stops, proof / "walk.mp4",
                           a.min_free_gb, "GUO: a generated map with " + ("GUO's own towns" if all(t.get("generator") == "guo-town" for t in district["towns"]) else "towns from imported layouts"),
                           {"towns": [{k: t[k] for k in ("town", "source", "world_corner")} for t in district["towns"]]},
                           shard_env={"GUO_BRIDGE_SHARD": shard_name},
                           profile={"use_custom_light_level": True, "light_level": 0, "light_level_type": 0},
                           jumps=jumps)
    finally:
        if made and cache.parent == cache_root and cache.name == shard_name:
            shutil.rmtree(cache, ignore_errors=True)
    return rc


def main(argv=None) -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest="cmd", required=True)
    sub.add_parser("build").add_argument("rest", nargs=argparse.REMAINDER)
    t = sub.add_parser("town")
    t.add_argument("--out", type=Path, required=True)
    t.add_argument("--preset", default="market_town")
    t.add_argument("--seed", type=int, default=1)
    for name in ("stage", "prove"):
        s = sub.add_parser(name)
        s.add_argument("--out", type=Path, required=True)
        if name == "prove":
            s.add_argument("--min-free-gb", type=float, default=12)
            s.add_argument("--town-stops", type=int, default=55, help="district tour stops per town (0: all)")
    a = p.parse_args(argv)
    cfg = load_config()
    if a.cmd == "build" and (a.origin[0] % 8 or a.origin[1] % 8):
        p.error("--origin must be on the 8x8 block grid")
    return {"build": cmd_build, "town": cmd_town, "stage": cmd_stage, "prove": cmd_prove}[a.cmd](cfg, a)


if __name__ == "__main__":
    raise SystemExit(main())
