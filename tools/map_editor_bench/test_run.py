"""The benchmark tool's own checks: what counts as a complete result, and the tables. No editor, no client data."""
import argparse
import contextlib
import importlib.util
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))


def load(name: str):
    spec = importlib.util.spec_from_file_location(f"map_editor_bench_{name}", HERE / f"{name}.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


run = load("run")
analyze = load("analyze")
COURSE = json.loads((HERE / "course.json").read_text(encoding="utf-8"))


def route(name="pan-britain", number=1, frames=4, samples=100):
    lists = {key: [1.0] * frames for key in run.FRAME_LISTS}
    return {"name": name, "pass": number, "t": list(range(frames)), "latency": [8.0] * samples, **lists}


def result(args, **changes):
    want = run.expected_counts(COURSE, args)
    value = {
        "schema": run.SCHEMA, "program": "guo", "arm": "shipped", "pace": "open", "zoom": 1.0, "round": 1,
        "complete": True, "problems": [], "notes": [],
        "routes": [route(r["name"], n) for n in (1, 2) for r in COURSE["routes"]][:want["routes"]],
        "jumps": [{"to": [1, 1], "pass": 1 + i // 10, "first": 5.0, "visible": 9.0, "complete": 9.0, "cpu": 7.0}
                  for i in range(want["jumps"])],
        "edits": [{"name": name, "op": op, "visible": 3.0, "done": 2.0, "saved": 2.0, "cpu": 2.0, "changed": True}
                  for name in want["edits"] for op in ("do", "undo", "redo")],
    }
    value.update(changes)
    return value


def arguments(**changes):
    args = argparse.Namespace(phases=",".join(run.PHASES), routes="", passes=2)
    for key, value in changes.items():
        setattr(args, key, value)
    return args


class Completeness(unittest.TestCase):
    def setUp(self):
        self.args = arguments()
        self.want = run.expected_counts(COURSE, self.args)
        self.pictures = [Path(f"{i}.png") for i in range(3)]

    def test_course_copy_counts(self):
        self.assertEqual((self.want["routes"], self.want["jumps"], len(self.want["edits"]), self.want["pictures"]), (10, 20, 5, 3))

    def test_a_full_result_is_complete(self):
        self.assertEqual(run.completeness(result(self.args), self.want, self.pictures), [])

    def test_each_gap_is_named(self):
        short = result(self.args, complete=False, problems=["failed: the map area is (10, 10)"])
        short["routes"][0]["latency"] = [8.0] * 99
        short["routes"][1]["cpu"] = short["routes"][1]["cpu"][:-1]
        short["jumps"] = short["jumps"][:-1]
        short["jumps"][0]["visible"] = None
        short["edits"][3]["changed"] = False
        problems = "\n".join(run.completeness(short, self.want, self.pictures[:2]))
        for expected in ("map area", "99 latency", "uneven", "19 jumps", "1 jumps without", "edit stroke-32: do", "2 pictures"):
            self.assertIn(expected, problems)

    def test_an_unfinished_driver_is_never_complete(self):
        self.assertIn("did not finish", " ".join(run.completeness(result(self.args, complete=False), self.want, self.pictures)))

    def test_routes_and_phases_narrow_the_expectation(self):
        want = run.expected_counts(COURSE, arguments(routes="pan-fast", passes=1, phases="routes"))
        self.assertEqual((want["routes"], want["jumps"], want["edits"], want["pictures"]), (1, 0, [], 0))


class Project(unittest.TestCase):
    def test_a_run_gets_a_new_marked_folder_and_nothing_else(self):
        with tempfile.TemporaryDirectory() as folder:
            world, token = run.fresh_project(Path(folder))
            self.assertEqual([p.name for p in world.iterdir()], [run.MARKER])
            self.assertEqual((world / run.MARKER).read_text(encoding="utf-8"), token)
            self.assertGreaterEqual(len(token), 32)

    def test_an_existing_project_is_never_taken(self):
        with tempfile.TemporaryDirectory() as folder:
            mine = Path(folder) / "world"
            mine.mkdir()
            (mine / "project.json").write_text("{}", encoding="utf-8")
            with self.assertRaises(FileExistsError):
                run.fresh_project(Path(folder))
            self.assertEqual([p.name for p in mine.iterdir()], ["project.json"])

    def test_the_driver_and_the_launcher_use_one_marker_name(self):
        source = HERE.parent.parent / "godot" / "GUO" / "addons" / "guo_editor" / "MapBench" / "BenchSafety.cs"
        self.assertIn(f'"{run.MARKER}"', source.read_text(encoding="utf-8"))


def old_route(name, warm=False, frames=4):
    return {"name": name, "warm": warm, "t": list(range(frames)), "work": [2.0] * (frames - 1) + [120.0],
            "interval": [3.0] * (frames - 1) + [121.0], "cpu": [1.0] * frames, "gpu": [0.5] * frames,
            "process": [1.0] * frames, "render": [1.0] * frames, "land": [100] * frames, "statics": [50] * frames,
            "x": [1] * frames, "y": [1] * frames, "latency": [8.0] * 100, "gc": [1, 0, 0], "ws_mb": [900.0, 910.0]}


def old_result():
    return {"schema": analyze.SCHEMA, "program": "guo", "arm": "shipped", "pace": "open", "zoom": 1.0, "round": 1,
            "complete": True, "notes": [], "latency_check": [],
            "routes": [old_route(r["name"], warm) for warm in (False, True) for r in COURSE["routes"]],
            "jumps": [{"to": [1, 1], "pass": 1 + i // 10, "first_frame": 5.0, "complete": 9.0, "cpu": 7.0} for i in range(20)],
            "edits": [{"name": e["name"], "op": op, "ms": 3.0, "cpu": 2.0, "changed": True}
                      for e in COURSE["edits"] for op in ("do", "undo", "redo")]}


class Tables(unittest.TestCase):
    def test_percentiles(self):
        self.assertEqual(analyze.pct([1, 2, 3, 4], 50), 2.5)
        self.assertEqual(analyze.pct([1, 2, 3, 4], 100), 4)
        self.assertIsNone(analyze.pct([None], 50))
        self.assertEqual(analyze.stalls([10, 40, 150], 33), (2, 190))

    def test_report_has_runs_spread_and_stages(self):
        first, second = old_result(), dict(old_result(), round=2)
        second["routes"] = [dict(r, work=[w * 1.5 for w in r["work"]]) for r in second["routes"]]
        staged = old_result()
        staged["routes"] = [dict(old_route("pan-fast"), stages={"Gather": [1.0, 1.0, 1.0, 9.0], "view_process": [2.0] * 4,
                                                            "alloc_kb": [10.0] * 4})]
        text = analyze.report([("a.json", first), ("b.json", second), ("c.json", staged)])
        for expected in ("## Runs", "## Spread between equal runs", "(2 runs)", "| median |", "Gather 9.0", "1 / 121",
                         "5.0 / 9.0 / 7.0", "3.0 / 3.0 / 3.0 (2.0 / 2.0 / 2.0)", "cpu median"):
            self.assertIn(expected, text)

    def test_other_schema_is_refused(self):
        with self.assertRaises(ValueError):
            analyze.report([("a.json", {"schema": "other"})])


class Screen(unittest.TestCase):
    def test_windows_needs_leave_to_cover_the_screen(self):
        with tempfile.TemporaryDirectory() as out, mock.patch.object(run, "LINUX", False), \
                mock.patch.object(run, "build_client") as build, contextlib.redirect_stderr(io.StringIO()) as said:
            with self.assertRaises(SystemExit) as stop:
                run.main(["--arm", "shipped", "--out", out])
            self.assertEqual(stop.exception.code, 2)
            self.assertIn("--cover-screen", said.getvalue())
            build.assert_not_called()
            self.assertEqual(list(Path(out).iterdir()), [])


class Load(unittest.TestCase):
    def test_top_others_leaves_out_this_run(self):
        before = {1: ("busy.exe", 10.0), 2: ("own.exe", 1.0)}
        after = {1: ("busy.exe", 30.0), 2: ("own.exe", 90.0), 3: ("new.exe", 5.0)}
        top = run.top_others(before, after, {2}, seconds=10)
        self.assertTrue(top[0].startswith("busy.exe"))
        self.assertFalse(any("own" in t for t in top))


if __name__ == "__main__":
    unittest.main()
