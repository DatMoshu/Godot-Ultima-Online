"""The Linux readings and the Deck driver's own checks, on fake /proc and /sys folders: no Deck, no editor."""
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
sys.path.insert(0, str(HERE))

import linux_load  # noqa: E402


def load(name: str):
    spec = importlib.util.spec_from_file_location(f"map_editor_bench_{name}", HERE / f"{name}.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


deck = load("deck")
run = load("run")


def write(root: Path, rel: str, text: str) -> None:
    path = root / rel
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def stat_line(pid: int, name: str, parent: int, times=(10, 5, 0, 0)) -> str:
    # pid (name) state ppid pgrp session tty tpgid flags minflt cminflt majflt cmajflt utime stime cutime cstime
    return f"{pid} ({name}) S {parent} 1 1 0 -1 0 0 0 0 0 " + " ".join(str(t) for t in times) + " 20 0\n"


class Readings(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.proc, self.sys = Path(temp.name) / "proc", Path(temp.name) / "sys"
        write(self.proc, "stat", "cpu  100 0 50 800 50 0 0 0 30 0\ncpu0 1 0 0 0\n")
        write(self.proc, "10/stat", stat_line(10, "python3", 1, (4, 1, 0, 0)))
        write(self.proc, "11/stat", stat_line(11, "Godot (editor)", 10, (20, 5, 2, 1)))
        write(self.proc, "12/stat", stat_line(12, "steam", 1, (50, 9, 0, 0)))
        write(self.proc, "13/stat", stat_line(13, "CentrED", 1, (7, 0, 0, 0)))

    def test_processor_time_and_the_run_s_own_tree(self):
        self.assertEqual(linux_load.cpu_jiffies(self.proc), (150, 1000))  # idle and iowait are not busy; guest is inside user
        table = linux_load.processes(self.proc)
        self.assertEqual(table[11], ("Godot (editor)", 10, 28))
        self.assertEqual(linux_load.tree(table, 10), {10, 11})
        seen = linux_load.snapshot(10, self.proc)
        self.assertEqual((seen["own"], seen["engines"]), (33, ["centred"]))  # this run's editor is not another engine

    def test_other_load_leaves_out_this_run(self):
        before = {"busy": 100, "total": 1000, "own": 20}
        after = {"busy": 500, "total": 2000, "own": 320}
        self.assertEqual(linux_load.other_percent(before, after), 10.0)
        self.assertIsNone(linux_load.other_percent(before, before))

    def deck_sys(self):
        write(self.sys, "class/power_supply/ACAD/type", "Mains\n")
        write(self.sys, "class/power_supply/ACAD/online", "1\n")
        write(self.sys, "class/power_supply/BAT1/type", "Battery\n")
        write(self.sys, "class/power_supply/BAT1/capacity", "91\n")
        write(self.sys, "class/power_supply/BAT1/status", "Not charging\n")
        for folder, name, value in (("hwmon0", "amdgpu", 46000), ("hwmon1", "acpitz", 47000), ("hwmon2", "nvme", 70000)):
            write(self.sys, f"class/hwmon/{folder}/name", name)
            write(self.sys, f"class/hwmon/{folder}/temp1_input", str(value))
        write(self.sys, "devices/system/cpu/cpu0/cpufreq/scaling_governor", "powersave\n")
        write(self.sys, "class/drm/card0/device/gpu_busy_percent", "3\n")

    def test_state_of_a_handheld(self):
        self.deck_sys()
        now = linux_load.state(self.sys)
        self.assertEqual((now["mains"], now["battery_percent"], now["battery_status"], now["governor"], now["gpu_busy_percent"]),
                         (True, 91.0, "Not charging", "powersave", 3.0))
        self.assertEqual((now["cpu_temp_c"], now["temp_sensors"]), (47.0, ["amdgpu", "acpitz"]))  # the disk's sensor does not count
        write(self.sys, "class/hwmon/hwmon3/name", "k10temp")
        write(self.sys, "class/hwmon/hwmon3/temp1_input", "55000")
        self.assertEqual(linux_load.temperature(self.sys), (55.0, ["k10temp"]))

    def test_a_run_waits_for_quiet_then_says_what_it_started_without(self):
        self.deck_sys()
        clock = [0.0]

        def sleep(seconds):
            clock[0] += seconds
            first = linux_load.cpu_jiffies(self.proc)
            busy, total = first[0] + 200, first[1] + 400
            write(self.proc, "stat", f"cpu  {busy} 0 0 {total - busy} 0 0 0 0 0 0\n")

        seen = linux_load.wait_quiet(max_wait=10, window=3, proc=self.proc, sys_root=self.sys, sleep=sleep, clock=lambda: clock[0])
        self.assertEqual((seen["cpu_before"], seen["waited_s"], seen["started_without"]), (50.0, 12.0, ["other load 50.0%"]))
        write(self.sys, "class/power_supply/ACAD/online", "0\n")
        self.assertIn("on battery", linux_load.not_met(linux_load.state(self.sys), 1.0))
        self.assertEqual(linux_load.not_met({"mains": None, "cpu_temp_c": None}, None), [])


class Driver(unittest.TestCase):
    def test_the_deck_course_is_the_pc_course_with_a_smaller_view(self):
        pc = json.loads((HERE / "course.json").read_text(encoding="utf-8"))
        handheld = json.loads((HERE / "course-deck.json").read_text(encoding="utf-8"))
        self.assertEqual((handheld["view"]["width"], handheld["view"]["height"]), (1280, 720))
        for key in ("view", "machine"):
            pc.pop(key, None), handheld.pop(key, None)
        self.assertEqual(pc, handheld)

    def test_a_folder_on_the_deck_keeps_its_home(self):
        self.assertEqual(deck.shell_path("~/UO"), '"$HOME"/UO')
        self.assertEqual(deck.shell_path("~"), '"$HOME"')
        self.assertEqual(deck.shell_path("/a b"), "'/a b'")

    def test_the_run_script_sets_the_session_and_the_settings(self):
        script = deck.run_script("/b", "/b/builds/x", "t", {"UO_CLIENT_DATA": '"$HOME"/UO'}, ["--zoom", "1.0"], "export DISPLAY=:0; ")
        for expected in (". /b/env.sh", "export DISPLAY=:0", "unset WAYLAND_DISPLAY", 'export UO_CLIENT_DATA="$HOME"/UO',
                         "cd /b/builds/x", "python3 tools/map_editor_bench/run.py --zoom 1.0", "BENCH-EXIT"):
            self.assertIn(expected, script)

    def test_a_build_is_new_when_the_commit_the_arm_or_the_instrument_changes(self):
        files = {"tools/map_editor_bench/run.py": b"one"}
        key = deck.build_key("abc", "shipped", files)
        self.assertEqual(key, deck.build_key("abc", "shipped", dict(files)))
        others = {deck.build_key("abd", "shipped", files), deck.build_key("abc", "optimised", files),
                  deck.build_key("abc", "shipped", {"tools/map_editor_bench/run.py": b"two"})}
        self.assertNotIn(key, others)
        self.assertEqual(len(others), 3)

    def test_a_judged_run_without_its_world_is_not_complete(self):
        with tempfile.TemporaryDirectory() as temp:
            out = Path(temp)
            (out / "guo_map-editor-bench_shipped-shipped-z1.0-r1_result_1.json").write_text('{"map": {}}', encoding="utf-8")
            args = argparse.Namespace(judge=HERE / "run.py", phases="edits")
            cfg = argparse.Namespace(client_data=out)
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(deck.finish_result(cfg, args, out), 1)
            saved = json.loads((out / "guo_map-editor-bench_shipped-shipped-z1.0-r1_result_1.json").read_text(encoding="utf-8"))
            self.assertIn("world project", saved["correctness"]["why"])


class Alone(unittest.TestCase):
    def test_the_lock_is_taken_before_the_build_and_returned_once(self):
        calls = []
        args = argparse.Namespace(rev="HEAD", out=None, remote_dir="bench", no_overlay=True, before_run="take", after_run="give", wait=5)
        steamdeck = mock.Mock()
        with mock.patch.multiple(deck, parse=lambda argv: args, load_config=mock.Mock(), Remote=mock.Mock(),
                                 load_module=lambda *_: steamdeck, git=lambda *_, **__: deck.HOOK_TEXT,
                                 local_command=lambda command, wait: calls.append(command)), \
                mock.patch.object(deck, "ensure_build", side_effect=lambda *_: calls.append("build") or (_ for _ in ()).throw(SystemExit(2))), \
                mock.patch.object(deck.subprocess, "run", lambda command, **_: calls.append(command)):
            with self.assertRaises(SystemExit):
                deck.main([])
        self.assertEqual(calls, ["take", "build", "give"])

    def test_a_run_beside_a_build_does_not_count(self):
        self.assertEqual(run.disturbance({"cpu_during_max": 18.5}), [])
        self.assertEqual(run.disturbance({}), [])
        self.assertIn("88.8%", run.disturbance({"cpu_during_max": 88.8})[0])


if __name__ == "__main__":
    unittest.main()
