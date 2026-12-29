"""Kill scratch headless editors at save boundaries, then reopen and check both blocks."""
import json
import subprocess
from uuid import uuid4
from pathlib import Path

from run import build_child_env, load_config


def main():
    cfg = load_config()
    cfg.build.mkdir(parents=True, exist_ok=True)
    root = cfg.build / f"save-crash-{uuid4().hex[:12]}"
    root.mkdir()
    print(root, flush=True)
    for step in ("returned", "logged", "block", "cut", "truncated"):
        out = root / step
        out.mkdir()
        env = build_child_env()
        env.update(UO_WORLD_PROJECT=str(out / "scratch"), UO_BUILD_DIR=str(out / "build"))
        command = [str(cfg.godot_console_exe), "--headless", "--audio-driver", "Dummy", "--editor",
                   "--path", str(cfg.godot_project), "--", "--guo-editor-smoke", str(out),
                   "--guo-editor-overlay-only", "--guo-save-crash"]
        with (out / "kill.log").open("wb") as log:
            subprocess.run([*command, step], env=env, stdout=log, stderr=subprocess.STDOUT, timeout=300)
        assert (out / "reached").read_text() == step
        project = out / "crash-project"
        files = list((project / "blocks").glob("*/*.json"))
        assert len(files) == {"returned": 0, "logged": 0, "block": 1, "cut": 2, "truncated": 2}[step]
        journal = project / ".block-edits.log"
        assert bool(journal.stat().st_size) == (step != "truncated")
        if step == "logged":  # a torn next append must not invalidate the previous record
            data = journal.read_bytes()
            with journal.open("ab") as stream:
                stream.write(data[:-7])
        with (out / "verify.log").open("wb") as log:
            subprocess.run([*command, "verify"], env=env, stdout=log, stderr=subprocess.STDOUT, timeout=300, check=True)
        report = json.loads((out / "report.json").read_text(encoding="utf-8"))
        assert report["ok"] and all(report["world"]["edit_apply"][name] for name in
                                    ("crash_block_0", "crash_block_1", "cut_after_recovery")), report["failures"]
        print(step, "OK", flush=True)


if __name__ == "__main__":
    main()
