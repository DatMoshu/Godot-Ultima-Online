"""Tests of the building generator: specs, turning and the command line without client data; building, stock
tiles, multis and World projects with it (skipped when UO_CLIENT_DATA is not a client).

    python -m pytest tools/buildings
"""
from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE))

from buildgen import build as B, output, programs, shapes, spec as specs, stock, terrace, market, turn  # noqa: E402

FACINGS = "SENW"
NO_MULTI = {"keep", "stables", "terrace", "warehouse_row"}     # too wide for one multi


def has_client() -> bool:
    try:
        stock.client_data()
        return True
    except stock.ClientError:
        return False


def run(*args, **env):
    return subprocess.run([sys.executable, str(HERE / "run.py"), *args], capture_output=True, text=True, encoding="utf-8",
                          env={**os.environ, **env})


class Specs(unittest.TestCase):
    def test_every_spec_reads_and_names_a_program(self):
        paths = specs.all_specs()
        self.assertEqual(len(paths), 58)
        known = set(programs.PROGRAMS) | set(shapes.SHAPE_PROGRAMS) | {"terrace", "stalls"}
        for path in paths:
            s = specs.load(path)
            self.assertIn(s.get("kind") or s.get("shape"), known, path.name)

    def test_what_is_refused(self):
        good = {"format": specs.SPEC_FORMAT, "kind": "tavern", "name": "t"}
        specs.check(dict(good), "x")
        for change in ({"format": "other/1"}, {"kind": None}, {"name": "a/b"}, {"facing": "Q"}, {"size": [0, 4]},
                       {"size": 12}, {"seed": "7"}, {"storeys": 1.5}):
            with self.assertRaises(specs.SpecError, msg=str(change)):
                specs.check({**good, **change}, "x")


class Turning(unittest.TestCase):
    def test_four_facings_of_a_box(self):
        for f in FACINGS:
            t = turn.Turner(10, 6, f)
            w, h = t.size()
            self.assertEqual((w, h), (10, 6) if f in "SN" else (6, 10))
            self.assertEqual(t.box([0, 0, 10, 6]), [0, 0, w, h], f)
            self.assertEqual(t.side("S"), f)

    def test_every_layout_turns_its_front_door_to_the_facing(self):
        for path in specs.all_specs():
            s = specs.load(path)
            if s.get("kind") in ("terrace", "stalls"):
                continue
            s = programs.expand_spec(s)
            for f in FACINGS:
                one = {**s, "facing": f}
                lay = (shapes.layout_shape(one) if one.get("shape") or one.get("kind") in shapes.SHAPE_PROGRAMS
                       else programs.layout(one))
                t = turn.Turner(lay["W"], lay["H"], f)
                desc = turn.turn_desc(lay["desc"], t)
                door = t.pt(lay["marks"]["front"]["door"])
                ground = [o["at"] for o in desc["storeys"][0]["openings"] if o["kind"] == "door"]
                if not lay["marks"]["front"].get("open"):
                    self.assertIn(door, ground, f"{path.stem} {f}")


class CommandLine(unittest.TestCase):
    def one_sentence(self, done, *words):
        self.assertEqual(done.returncode, 2, done.stderr)
        self.assertNotIn("Traceback", done.stderr)
        self.assertEqual(len(done.stderr.strip().splitlines()), 1, done.stderr)
        for w in words:
            self.assertIn(w, done.stderr)

    def test_list_needs_no_client(self):
        done = run("list", UO_CLIENT_DATA="no-such-folder")
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertEqual(len(done.stdout.strip().splitlines()), 58)

    def test_bad_specs_and_a_missing_client(self):
        with tempfile.TemporaryDirectory() as tmp:
            bad = Path(tmp) / "bad.json"
            self.one_sentence(run("build", "no_such_spec", "--out", tmp), "no spec")
            bad.write_text("{not json", encoding="utf-8")
            self.one_sentence(run("build", str(bad), "--out", tmp), "not JSON")
            bad.write_text('{"format": "x"}', encoding="utf-8")
            self.one_sentence(run("build", str(bad), "--out", tmp), "format")
            self.one_sentence(run("build", "tavern", "--out", tmp, UO_CLIENT_DATA=str(Path(tmp) / "none")), "UO_CLIENT_DATA")
            self.one_sentence(run("sheet", "--out", tmp, UO_CLIENT_DATA=tmp), "not a UO client")


@unittest.skipUnless(has_client(), "no UO client data (UO_CLIENT_DATA)")
class WithClient(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        kit = B.Kit()
        cls.built = {(p.stem, f): B.build({**specs.load(p), "facing": f}, kit) for p in specs.all_specs() for f in FACINGS}

    def test_every_spec_passes_its_checks_in_every_facing(self):
        failed = {k: [p["name"] for p in r["probes"] if not p["pass"]] for k, r in self.built.items() if not r["pass"]}
        self.assertEqual(failed, {})

    def test_building_twice_gives_the_same_bytes(self):
        for (name, f), first in self.built.items():
            again = B.build({**specs.load(specs.find(name)), "facing": f})      # a kit of its own
            self.assertEqual(json.dumps(output.piece(again)), json.dumps(output.piece(first)), f"{name} {f}")

    def test_every_tile_is_in_the_client_and_in_range(self):
        from guo.uoread import Art
        art = Art(stock.client_data())
        objects, ground = set(), set()
        for r in self.built.values():
            objects |= {s[3] for s in r["statics"]} | {d["item"] for d in r["doors"]}
            ground |= set(r["land"].values())
        self.assertTrue(all(0 < i <= 0x3FFF for i in objects | ground))
        self.assertEqual([hex(i) for i in sorted(objects) if not art.get_static(i)], [])
        self.assertEqual([hex(i) for i in sorted(ground) if not art.get_land(i)], [])

    def test_multis_read_back_and_validate(self):
        from multifile import decode_mul, decode_uop, encode_mul, encode_uop
        unfit = set()
        for (name, f), r in self.built.items():
            comps, side, why = output.multi(r, f"{name}_{f}")          # runs tools/multi's validator
            if comps is None:
                unfit.add(name)
                continue
            self.assertEqual(why, [])
            self.assertTrue(side["valid"])
            self.assertEqual(decode_uop(encode_uop(0x3F00, comps)), comps, name)
            self.assertEqual(decode_mul(encode_mul(comps), 16), comps, name)
        self.assertEqual(unfit, NO_MULTI)

    def test_a_value_the_generator_does_not_know(self):
        with tempfile.TemporaryDirectory() as tmp:
            bad = Path(tmp) / "bad.json"
            for field in ('"walls": "gold"', '"roof": 5', '"size": [4, 4]', '"area_theme": "mars"'):
                bad.write_text('{"format": "%s", "kind": "tavern", "name": "x", %s}' % (specs.SPEC_FORMAT, field), encoding="utf-8")
                done = run("build", str(bad), "--out", tmp)
                self.assertEqual(done.returncode, 2, field)
                self.assertNotIn("Traceback", done.stderr)
                self.assertEqual(len(done.stderr.strip().splitlines()), 1, done.stderr)

    def test_a_row_of_market_stalls(self):
        res = B.build({"format": specs.SPEC_FORMAT, "kind": "stalls", "name": "s", "size": [32, 6], "seed": 3})
        self.assertTrue(res["pass"], [p["name"] for p in res["probes"] if not p["pass"]])

    def test_written_files_and_a_world_project(self):
        from buildgen import put
        res = self.built[("tavern", "S")]
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp) / "tavern"
            doc = output.write_building(res, out, "tavern_S")
            self.assertEqual(json.loads((out / "piece.json").read_text(encoding="utf-8")), doc)
            self.assertIn("DarkWoodDoor", (out / "doors.cfg").read_text(encoding="utf-8"))
            self.assertTrue((out / "picture.png").is_file())
            self.assertTrue((out / "multi" / "components.json").is_file())
            project = Path(tmp) / "project"
            done = put.put(doc, project, (1600, 1600), level=True)
            placed = []
            for path in (project / "blocks" / "0").glob("*.json"):
                block = json.loads(path.read_text(encoding="utf-8"))
                placed += [(block["block"][0] * 8 + s["x"], block["block"][1] * 8 + s["y"], s["z"], int(s["id"], 16))
                           for s in block["statics"]]
            x0, y0 = doc["bounds"][:2]
            for s in doc["statics"]:
                self.assertIn((s["x"] - x0 + 1600, s["y"] - y0 + 1600, s["z"] + done["ground_z"], int(s["id"], 16)), placed)
            self.assertTrue((project / "project.json").is_file())
            self.assertTrue(Path(done["doors_cfg"]).is_file())


if __name__ == "__main__":
    unittest.main()
