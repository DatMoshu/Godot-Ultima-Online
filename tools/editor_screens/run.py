"""Capture GUO editor screens and build an offline review page."""
from __future__ import annotations

import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from guo.config import load_config
from guo.process import build_child_env, no_activate
from review_page import write_page
from validation import INTERACTIVE_CLASSES, merge_capture

ROOT = Path(__file__).resolve().parents[2]
MANIFEST = Path(__file__).with_name("screens.json")


def external_folder(path, root):
    folder = path.resolve()
    if folder.is_relative_to(root.resolve()):
        raise ValueError("Use --out or UO_BUILD_DIR to select a directory outside the checkout.")
    return folder


def capture(config, folder, build):
    project = config.godot_project
    console = config.godot_console_exe
    if not console.is_file():
        raise ValueError("Pinned Godot console editor is missing. Run launchers/pipeline/00_bootstrap.")
    folder.mkdir(parents=True, exist_ok=True)
    if any(folder.iterdir()):
        raise ValueError("Capture needs an empty --out directory. Use --merge-only to reuse a capture.")
    if build:
        subprocess.run(["dotnet", "build", str(project / "GUO.csproj")], cwd=config.root, check=True)

    # Godot drops comments/defaults when it rewrites this file on editor exit.
    project_file = project / "project.godot"
    original = project_file.read_bytes()
    command = [str(console), "--path", str(project), "--editor", "--audio-driver", "Dummy",
               "--", "--guo-editor-screens", str(folder)]
    log = folder / "editor.log"
    print(f"Capturing with the windowed editor. Log: {log}", flush=True)
    try:
        with log.open("wb") as output:
            subprocess.run(command, cwd=config.root, check=True, timeout=1200,
                           stdout=output, stderr=subprocess.STDOUT)
    except subprocess.CalledProcessError as error:
        raise ValueError(f"Godot exited {error.returncode}. See {log}") from error
    except subprocess.TimeoutExpired as error:
        raise ValueError(f"Godot exceeded the 20-minute timeout. See {log}") from error
    finally:
        if project_file.read_bytes() != original:
            project_file.write_bytes(original)


def ai_environment(folder, scale, url):
    """An editor with its own settings folder, so neither the display scale nor the AI choices are the user's."""
    home = folder / "appdata"
    (home / "Godot").mkdir(parents=True)
    choice = {0.75: 1, 1.0: 2, 1.25: 3, 1.5: 4, 1.75: 5, 2.0: 6}.get(scale, 7)
    (home / "Godot" / "editor_settings-4.7.tres").write_text(
        '[gd_resource type="EditorSettings" format=3]\n\n[resource]\n'
        f"interface/editor/appearance/display_scale = {choice}\n"
        f"interface/editor/appearance/custom_display_scale = {scale}\n"
        "interface/editor/display/single_window_mode = true\n", encoding="utf-8")
    env = build_child_env()
    env.update(APPDATA=str(home), OLLAMA_HOST=url, GUO_EDITOR_SCRIPTED="1")
    return env


def capture_ai(config, folder, scale, size):
    """The AI panel in every state, against prepared answers (tools/ai_hub/stub_ollama.py): no model runs."""
    folder.mkdir(parents=True, exist_ok=True)
    if any(folder.iterdir()):
        raise ValueError("Capture needs an empty --out directory.")
    stub = subprocess.Popen([sys.executable, str(ROOT / "tools/ai_hub/stub_ollama.py")], stdout=subprocess.PIPE, text=True)
    project_file = config.godot_project / "project.godot"
    original = project_file.read_bytes()
    try:
        url = stub.stdout.readline().split()[-1]
        command = [str(config.godot_console_exe), "--path", str(config.godot_project), "--editor", "--audio-driver", "Dummy",
                   "--", "--guo-editor-screens", str(folder), "--guo-editor-screens-only", "ai", "--guo-editor-tour-size", size]
        with (folder / "editor.log").open("wb") as output:
            subprocess.run(command, cwd=config.root, check=True, timeout=400, stdout=output, stderr=subprocess.STDOUT,
                           env=ai_environment(folder, scale, url), **no_activate())
    except subprocess.CalledProcessError as error:
        raise ValueError(f"Godot exited {error.returncode}. See {folder / 'editor.log'}") from error
    except subprocess.TimeoutExpired as error:
        raise ValueError(f"Godot exceeded its timeout. See {folder / 'editor.log'}") from error
    finally:
        stub.kill()
        if project_file.read_bytes() != original:
            project_file.write_bytes(original)
    shots = sorted(folder.glob("*.png"))
    print(f"{len(shots)} AI panel screens (prepared answers, no model) in {folder}")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    output = parser.add_mutually_exclusive_group()
    output.add_argument("--out", type=Path, help="empty external capture directory")
    output.add_argument("--merge-only", type=Path, metavar="DIR", help="reuse an external capture")
    parser.add_argument("--no-build", action="store_true", help="use the existing Debug build")
    parser.add_argument("--only", choices=["ai"], help="photograph just the AI panel in every state, with prepared answers; no review page")
    parser.add_argument("--scale", type=float, default=1.0, help="editor display scale for --only (default 1)")
    parser.add_argument("--size", default="1600x1000", help="editor window size for --only")
    args = parser.parse_args(argv)

    try:
        if args.only:
            config = load_config(ROOT)
            stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
            capture_ai(config, external_folder(args.out or config.build / "editor_screens" / f"ai_{stamp}", ROOT), args.scale, args.size)
            return
        if args.merge_only:
            folder = external_folder(args.merge_only, ROOT)
        else:
            config = load_config(ROOT)
            stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
            folder = external_folder(args.out or config.build / "editor_screens" / stamp, ROOT)
            capture(config, folder, build=not args.no_build)

        screens, skipped = merge_capture(folder, MANIFEST, ROOT)
        for screen in screens:
            path = folder / (screen["name"] + ".json")
            path.write_text(json.dumps(screen, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        write_page(folder, screens, skipped)
    except (ValueError, OSError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"editor screens: {error}\n")

    controls = [control for screen in screens for control in screen["controls"]]
    interactive = [control for control in controls if control["class"] in INTERACTIVE_CLASSES]
    missing_interactive = sum(control["purpose"] is None for control in interactive)
    missing_noninteractive = sum(control["purpose"] is None for control in controls
                                 if control["class"] not in INTERACTIVE_CLASSES)
    missing_reach = sum(not screen["reach"] for screen in screens)
    print(f"{len(screens)} screens, {len(skipped)} skipped, {missing_reach} captured screens without reach")
    print(f"{missing_interactive}/{len(interactive)} interactive controls with purpose: null")
    print(f"{missing_noninteractive}/{len(controls) - len(interactive)} non-interactive controls with purpose: null")
    print(folder / "index.html")


if __name__ == "__main__":
    main()
