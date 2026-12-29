"""The judge's and the series' own checks. No Deck, no editor, no client data."""
import contextlib
import importlib.util
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent


def load(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


score = load("map_editor_bench_score", HERE / "judge" / "score.py")
check = score.check
series = load("map_editor_bench_series", HERE / "series.py")
COURSE_FILE = HERE / "course-deck-2.json"
COURSE = json.loads(COURSE_FILE.read_text(encoding="utf-8"))
HASHES = score.course_hashes(COURSE_FILE)


def runs(scale_guo=1.0, scale_centred=2.0, pace="open", rounds=(1, 2)):
    return [(f"{p}{n}", score.sample_run(COURSE, HASHES, p, n, s, pace))
            for p, s in (("guo", scale_guo), ("centred", scale_centred)) for n in rounds]


def table(them):
    return score.table(them, COURSE, HASHES)


class Judge(unittest.TestCase):
    def test_self_test(self):
        self.assertEqual(score.self_test(COURSE_FILE), 0)

    def test_the_course_has_the_second_view_and_first_jump(self):
        self.assertEqual((COURSE["view"]["width"], COURSE["view"]["height"], COURSE["jumps"]["cells"][0]), (1216, 624, [540, 990]))
        self.assertEqual(COURSE["animation_proof"], [1324, 532])

    def test_each_reason_refuses_the_run(self):
        good = score.sample_run(COURSE, HASHES, "guo", 1)
        cases = {
            "another schema": {"schema": "guo-map-editor-bench/1"},
            "not complete": {"complete": False},
            "problems:": {"problems": ["late"]},
            "wrong or unproven tiles": {"correctness": {"ok": True}},
            "other load up to 41": {"other_load": {"deck": {"cpu_during_max": 41}}},
            "other load not recorded": {"other_load": {}},
            "another course": {"course_sha256": "0"},
            "share on screen 0.9": {"view": {"width": 1216, "height": 624, "visible_share": 0.9}},
            "animated": {"animated": False},
            "every frame": {"draws_every_frame": False},
            "routes 9 of 10": {"routes": good["routes"][1:]},
            "99 latency samples": {"routes": [dict(good["routes"][0], latency=[1.0] * 99)] + good["routes"][1:]},
            "jumps 19 of 20": {"jumps": good["jumps"][1:]},
            "edits 14 of 15": {"edits": good["edits"][1:]},
            "rules None": {"rules": None},
            "exit code 1": {"editor_exit": 1},
            "error lines": {"editor_errors": ["ERROR: something broke"], "editor_error_count": 1},
        }
        self.assertEqual(score.refusals(good, COURSE, HASHES), [])
        for words, change in cases.items():
            self.assertIn(words, "; ".join(score.refusals({**good, **change}, COURSE, HASHES)), words)

    def test_the_reviewer_s_tampered_runs_are_refused_each_with_a_reason(self):
        # Top-level flags stay good: one CPU value, one long interval, nothing drawn, no frames, no keys counted.
        for pace in ("open", "shipped"):
            them = runs(pace=pace)
            for name, run in them:
                for route in run["routes"]:
                    route.update(cpu=[0.01], interval=[1000], drawn=[False], late=120, missed=120, x=[], y=[], t=[],
                                 latency=[0] * len(route["latency"]))
            text = table(them)
            self.assertIn("0 runs scored, 4 refused", text)
            self.assertIn("frame lists missing, empty or of different lengths", text)

    def test_each_tampered_number_is_refused_by_itself(self):
        def changed(change) -> str:
            run = score.sample_run(COURSE, HASHES, "guo", 1)
            change(run["routes"][1])  # a moving route
            return "; ".join(score.refusals(run, COURSE, HASHES))

        def nothing_drawn(r):
            r["drawn"] = [False] * len(r["drawn"])

        def zero_latency(r):
            r["latency"] = [0.0] * len(r["latency"])

        def stands_still(r):
            r["x"], r["y"] = [r["x"][0]] * len(r["x"]), [r["y"][0]] * len(r["y"])

        def unmoved_frame(r):
            # One key's movement held back: its frame shows the route's own position.
            f = r["frames"][4]
            r["x"][f], r["y"][f] = check.route_at(COURSE["routes"][1], r["t"][f] / 1000)

        def twice(r):
            r["sample_ids"][1] = r["sample_ids"][0]

        def lost_keys(r):
            for k in ("latency", "sample_ids", "frames", "displacement", "sent_ms"):
                r[k] = r[k][:110]
            r["missed"] = 10

        def short_wall(r):
            r["wall_s"] = 1.0

        def nan(r):
            r["cpu"][3] = float("nan")

        for change, words in ((nothing_drawn, "0 frames drawn"), (zero_latency, "not above zero"), (stands_still, "off the course"),
                              (unmoved_frame, "1 counted keys do not match"), (twice, "not each once"),
                              (lost_keys, "10 of 120 planned keys"), (short_wall, "wall time"), (nan, "not a finite number")):
            self.assertIn(words, changed(change), words)

    def test_runs_that_judged_other_cells_are_not_compared(self):
        them = runs()
        them[0][1]["jumps"][0]["cells_sha256"] = "d" * 64
        self.assertIn("judged different cells", table(them))
        them = runs()
        them[0][1]["edits"][0]["no_draw_land"] = 3
        self.assertIn("judged different cells", table(them))

    def test_the_cells_the_map_files_give_are_required(self):
        run = score.sample_run(COURSE, HASHES, "guo", 1)
        row = {"count": 700, "cells_sha256": "c" * 64}
        expected = {"jumps": [row] * 10, "edits": [row] * 15}
        self.assertEqual(check.problems(run, COURSE, expected), [])
        expected["jumps"] = [{"count": 701, "cells_sha256": "c" * 64}] * 10
        self.assertIn("are not the 701 the map files give", "; ".join(check.problems(run, COURSE, expected)))

    def test_two_revisions_in_one_arm_refuse_the_arm(self):
        them = runs()
        them[1][1]["revision"] = "other"
        text = table(them)
        self.assertIn("2 runs scored, 2 refused", text)
        self.assertIn("two revisions in arm guo:shipped", text)

    def test_map_files_are_compared_one_by_one(self):
        them = runs()
        them[2][1]["map"] = {"map0": "abc", "more": "1"}
        self.assertIn("4 runs scored, 0 refused", table(them))
        them[3][1]["map"] = {"map0": "other"}
        self.assertIn("other map files", table(them))

    def test_a_run_as_the_other_driver_writes_it_is_scored(self):
        them = runs(pace="shipped")
        for _, run in them[2:]:
            run.update(vsync=True, processes=1, seed=20261228, saved_map={"wrong_tiles": 0}, notes=[])
            del run["suppression"]  # only the GUO driver must write it
            run["other_load"] = {"cpu_during_max": 3.0, "deck": {"cpu_during_max": 12.0}}
            for route in run["routes"]:
                route.update(warm=route["pass"] == 2, latency_drag=[], late=0, missed=0, gpu=None)
        self.assertIn("4 runs scored, 0 refused", table(them))

    def test_the_verdict_needs_rounds_margin_and_no_overlap(self):
        self.assertEqual(score.verdict([1.0, 1.1], [2.0, 2.1]), "ahead")
        self.assertEqual(score.verdict([2.0, 2.1], [1.0, 1.1]), "behind")
        self.assertEqual(score.verdict([1.0, 3.0], [2.0, 2.1]), "even")
        self.assertEqual(score.verdict([10.0, 10.0], [10.3, 10.3]), "even")  # 0.3 apart, under 5 %
        self.assertEqual(score.verdict([1.0, 1.0], [1.15, 1.15]), "even")  # over 5 %, under 0.2
        self.assertEqual(score.verdict([1.0], [2.0]), "even (one round)")
        self.assertEqual(score.verdict([], [2.0, 2.0]), "missing: ours")

    def test_rows_follow_the_pace(self):
        open_text, shipped_text = table(runs()), table(runs(pace="shipped"))
        self.assertIn("cpu median, ms", open_text)
        self.assertNotIn("cpu per second", open_text)
        for row in ("cpu per second, ms", "interval p99, ms", "gaps over 33 ms, total ms", "input latency median, ms"):
            self.assertIn(row, shipped_text)
        self.assertEqual(sum(1 for line in open_text.splitlines() if "| edit " in line), 15)
        # 400 frames of 2 ms in 10 s
        self.assertIn("| still-britain pass 1 | cpu per second, ms | 80.00 / 80.00 | 80.00 |", shipped_text)

    def test_a_view_at_rest_owes_no_picture(self):
        them = runs(pace="shipped")
        for name, run in them:
            if name.startswith("guo"):
                for route in run["routes"]:
                    route["interval"] = [100.0 for _ in route["interval"]]
        lines = [line for line in table(them).splitlines() if "| interval p99" in line or "| gaps over" in line]
        still = [line for line in lines if "still-britain" in line]
        self.assertEqual((len(still), len(lines)), (4, 20))
        self.assertTrue(all(line.endswith("| not scored (at rest) |") for line in still))
        self.assertTrue(all(line.endswith("| behind |") for line in lines if line not in still))

    def test_the_old_arm_is_shown_and_not_scored(self):
        old = score.sample_run(COURSE, HASHES, "guo", 1, 9.0, arm="old", animated=False, draws_every_frame=False, revision="past")
        text = table(runs() + [("old", old)])
        self.assertIn("5 runs scored, 0 refused", text)
        self.assertIn("| 18.00 | ahead |", text)  # cpu median: 2 ms times 9 in the baseline column

    def test_folders_are_searched_for_result_files(self):
        with tempfile.TemporaryDirectory() as folder:
            deep = Path(folder) / "guo" / "run"
            deep.mkdir(parents=True)
            (deep / "a_result_1.json").write_text("{}", encoding="utf-8")
            (deep / "judge.json").write_text("{}", encoding="utf-8")
            self.assertEqual([p.name for p in score.result_files([Path(folder)])], ["a_result_1.json"])

    def test_one_percentile_rule(self):
        self.assertAlmostEqual(score.pct([1] * 99 + [101], 99), 2.0)
        self.assertIsNone(score.pct([None], 50))


class Series(unittest.TestCase):
    def args(self, folder, **changes):
        argv = ["--out", folder, "--rev", "new", "--old-rev", "old", "--remote-dir", "bench", "--judge", "judge_map.py",
                "--centred-script", "deck_centred.py", "--before-run", "take", "--after-run", "give"]
        args = series.parse(argv)
        for key, value in changes.items():
            setattr(args, key, value)
        return args

    def test_the_order_is_abba_and_complete(self):
        runs_ = series.plan()
        first = [r.program for r in runs_ if (r.pace, r.zoom) == ("open", 1.0) and r.program != "old"]
        self.assertEqual(first, ["guo", "centred", "centred", "guo"])
        self.assertEqual(len(runs_), 16 + 4 + 6)
        self.assertEqual(len({r.key for r in runs_}), len(runs_))

    def test_commands(self):
        with tempfile.TemporaryDirectory() as folder:
            args = self.args(folder)
            guo = series.command(series.Run("guo", "open", 0.5, 2, "B"), args)
            self.assertIn("--before-run", guo)
            self.assertEqual(guo[guo.index("--rev") + 1], "new")
            old = series.command(series.Run("old", "open", 0.5, 1, "A"), args)
            self.assertEqual((old[old.index("--rev") + 1], old[old.index("--arm") + 1]), ("old", "old"))
            self.assertNotIn("--judge", series.command(series.Run("centred", "open", 0.5, 2, "A"), args))

    def test_a_failure_does_not_stop_it_and_a_second_call_repeats_only_that(self):
        with tempfile.TemporaryDirectory() as folder:
            args, calls = self.args(folder), []
            runs_ = series.plan()[:3]

            def call(cmd):
                calls.append(cmd)
                return 1 if len(calls) == 2 else 0

            good = lambda *_: []  # noqa: E731
            self.assertEqual(series.series(runs_, args, call, good), 1)
            self.assertEqual(len(calls), 3)
            calls.clear()
            self.assertEqual(series.series(runs_, args, lambda cmd: calls.append(cmd) or 0, good), 0)
            self.assertEqual(len(calls), 1)

    def write_pair(self, folder, **changes):
        for run_ in series.plan()[:2]:
            result = score.sample_run(COURSE, HASHES, run_.program, run_.round, pace=run_.pace)
            result.update(changes.get(run_.program, {}))
            out = Path(folder) / run_.program / "one"
            out.mkdir(parents=True, exist_ok=True)
            (out / f"x_{run_.program}_result_1.json").write_text(json.dumps(result), encoding="utf-8")

    def test_an_unusable_first_pair_stops_it_and_runs_again(self):
        for changes, words in (({"centred": {"map": {"map0": "other"}}}, "other map files"),
                               ({"guo": {"view": {"width": 1216, "height": 624, "visible_share": 1.0}}}, "animation proof"),
                               ({"guo": {"problems": ["late"], "complete": False}}, "problems: late"),
                               (None, "no result file")):
            with tempfile.TemporaryDirectory() as folder, contextlib.redirect_stdout(io.StringIO()) as said:
                args, calls = self.args(folder), []
                if changes is not None:
                    self.write_pair(folder, **changes)
                self.assertEqual(series.series(series.plan(), args, lambda cmd: calls.append(cmd) or 0), 1, words)
                self.assertEqual(len(calls), 2, words)
                self.assertIn(words, said.getvalue())
                self.assertEqual([s["exit"] for s in series.load_state(args.out).values()], [1, 1])

    def test_a_good_first_pair_lets_it_go_on(self):
        with tempfile.TemporaryDirectory() as folder, contextlib.redirect_stdout(io.StringIO()):
            args, calls = self.args(folder), []
            self.write_pair(folder)
            self.assertEqual(series.series(series.plan()[:4], args, lambda cmd: calls.append(cmd) or 0), 0)
            self.assertEqual(len(calls), 4)

    def test_a_deck_in_use_stops_the_series(self):
        with tempfile.TemporaryDirectory() as folder:
            calls = []
            self.assertEqual(series.series(series.plan(), self.args(folder), lambda cmd: calls.append(cmd) or 3), 3)
            self.assertEqual(len(calls), 1)


if __name__ == "__main__":
    unittest.main()
