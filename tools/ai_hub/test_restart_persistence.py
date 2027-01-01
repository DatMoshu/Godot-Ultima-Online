#!/usr/bin/env python3
"""3-launch cold Godot editor persistence test for ACP agent/model selection and billing override refusal."""
from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from guo import load_config  # noqa: E402
from guo.process import build_child_env, no_activate  # noqa: E402


def run_phase(cfg, out_dir: Path, bin_dir: Path, appdata_dir: Path, phase: str, extra_env: dict[str, str]) -> dict:
    out_json = out_dir / f"phase_{phase}.json"
    log_path = out_dir / f"phase_{phase}.log"
    env = build_child_env()
    env["PATH"] = str(bin_dir) + os.pathsep + env.get("PATH", "")
    env["APPDATA"] = str(appdata_dir / "roaming")
    env["LOCALAPPDATA"] = str(appdata_dir / "local")
    env["HOME"] = str(appdata_dir / "home")
    env["XDG_CONFIG_HOME"] = str(appdata_dir / "xdg_config")
    env["XDG_DATA_HOME"] = str(appdata_dir / "xdg_data")
    env["MSBUILDDISABLENODEREUSE"] = "1"
    env.pop("OPENAI_API_KEY", None)
    env.update(extra_env)

    cmd = [
        str(cfg.godot_console_exe),
        "--headless",
        "--audio-driver",
        "Dummy",
        "--editor",
        "--path",
        str(cfg.godot_project),
        "--",
        "--guo-ai-restart-probe",
        str(out_json),
        "--guo-ai-restart-phase",
        phase,
    ]
    with log_path.open("w", encoding="utf-8", errors="replace") as log:
        proc = subprocess.run(cmd, stdout=log, stderr=subprocess.STDOUT, env=env, timeout=180, **no_activate())
    if proc.returncode != 0 or not out_json.is_file():
        raise RuntimeError(f"Phase {phase} failed (rc={proc.returncode}); see {log_path}")
    data = json.loads(out_json.read_text(encoding="utf-8"))
    if not data.get("ok"):
        raise RuntimeError(f"Phase {phase} reported ok=false: {data}")
    return data


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--out", type=Path, required=True)
    args = ap.parse_args()

    cfg = load_config()
    out_dir = args.out.resolve()
    if out_dir.exists():
        shutil.rmtree(out_dir)
    out_dir.mkdir(parents=True)

    fake = Path(__file__).resolve().parent / "fake_acp_agent.py"
    bin_dir = out_dir / "bin"
    bin_dir.mkdir()
    (bin_dir / "codex-acp.cmd").write_text(f'@echo off\r\n"{sys.executable}" "{fake}" --models %*\r\n', encoding="utf-8")
    (bin_dir / "codex-acp").write_text(f'#!/bin/sh\nexec "{sys.executable}" "{fake}" --models "$@"\n', encoding="utf-8")

    appdata = out_dir / "appdata"
    for sub in ("roaming", "local", "home", "xdg_config", "xdg_data"):
        (appdata / sub).mkdir(parents=True)

    proj_meta = cfg.godot_project / ".godot" / "editor" / "project_metadata.cfg"
    meta_backup = proj_meta.read_bytes() if proj_meta.is_file() else None
    project_godot = cfg.godot_project / "project.godot"
    pg_backup = project_godot.read_bytes()

    try:
        r1 = run_phase(cfg, out_dir, bin_dir, appdata, "save", {})
        print("[restart_persistence] phase 1 save   :", r1["detail"])
        r2 = run_phase(cfg, out_dir, bin_dir, appdata, "recall", {})
        print("[restart_persistence] phase 2 recall :", r2["detail"])
        marker = out_dir / "override_never_spawned.marker"
        r3 = run_phase(
            cfg,
            out_dir,
            bin_dir,
            appdata,
            "override-refuse",
            {"OPENAI_API_KEY": "synthetic-override", "FAKE_ACP_MARKER": str(marker)},
        )
        if marker.exists():
            raise RuntimeError("fake_acp_agent.py spawned under OPENAI_API_KEY override!")
        print("[restart_persistence] phase 3 refuse :", r3["detail"])
        print("[restart_persistence] OK")
        return 0
    finally:
        if meta_backup is not None:
            proj_meta.write_bytes(meta_backup)
        elif proj_meta.exists():
            proj_meta.unlink()
        if project_godot.read_bytes() != pg_backup:
            project_godot.write_bytes(pg_backup)


if __name__ == "__main__":
    sys.exit(main())
