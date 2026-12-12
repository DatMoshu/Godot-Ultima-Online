"""Completion receipts must not terminate a sustained sample early."""
import importlib.util
import json
from pathlib import Path
import sys

spec = importlib.util.spec_from_file_location("perf_dump_wait_tests", Path(__file__).with_name("run.py"))
runner = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = runner
spec.loader.exec_module(runner)


class Running:
    def poll(self):
        return None


def test_one_shot_receipt_remains_compatible(tmp_path):
    path = tmp_path / "guo.json"
    path.write_text('{"client":"guo"}')
    assert runner.wait_for(path, Running(), 1)


def test_sustained_receipt_waits_until_complete(tmp_path, monkeypatch):
    path = tmp_path / "guo.json"
    path.write_text('{"sample_complete":false}')
    waits = []

    def finish(_):
        waits.append(1)
        path.write_text(json.dumps({"sample_complete": True}))

    monkeypatch.setattr(runner.time, "sleep", finish)
    assert runner.wait_for(path, Running(), 1)
    assert waits == [1]


def test_partial_write_is_retried(tmp_path, monkeypatch):
    path = tmp_path / "guo.json"
    path.write_text('{"sample_')
    monkeypatch.setattr(runner.time, "sleep", lambda _: path.write_text('{"sample_complete":true}'))
    assert runner.wait_for(path, Running(), 1)


def test_exit_with_incomplete_receipt_is_not_success(tmp_path):
    path = tmp_path / "guo.json"
    path.write_text('{"sample_complete":false}')

    class Exited:
        def poll(self):
            return 0

    assert not runner.wait_for(path, Exited(), 1)


def test_run_guo_drives_the_login_itself(tmp_path, monkeypatch):
    """--stay makes the run a person's; the login may not depend on window state."""
    seen = {}

    class FakeProc:
        def poll(self):
            return None

        def terminate(self):
            pass

        def wait(self, timeout=None):
            return 0

    def fake_popen(argv, **kwargs):
        seen["argv"] = argv
        return FakeProc()

    monkeypatch.setattr(runner.subprocess, "Popen", fake_popen)

    class Cfg:
        godot_console_exe = "godot"
        godot_project = "project"
        client_data = "data"
        cache_dir = "cache"
        client_version = "7.0.107.76"
        shard_host = "127.0.0.1"
        shard_port = 2593
        shard_owner = "owner"
        shard_owner_password = "secret"

    argv = runner.run_guo(
        Cfg(), tmp_path, ("ascene", 1, 2, None), "2560,1440", "spec", 1
    )
    assert argv is False  # the fake client exits at once; the argv is the point
    client = seen["argv"]
    assert "--stay" in client
    # The boot splash and a focusable foreground window eat the probe's
    # typed login; autologin and a no-focus window depend on neither.
    assert "--autologin" in client
    assert "--no-focus" in client
    assert client.index("--autologin") > client.index("--")
    assert client.index("--no-focus") > client.index("--")
