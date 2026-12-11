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
    command = [str(console), "--path", str(project), "--editor",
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


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    output = parser.add_mutually_exclusive_group()
    output.add_argument("--out", type=Path, help="empty external capture directory")
    output.add_argument("--merge-only", type=Path, metavar="DIR", help="reuse an external capture")
    parser.add_argument("--no-build", action="store_true", help="use the existing Debug build")
    args = parser.parse_args(argv)

    try:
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
