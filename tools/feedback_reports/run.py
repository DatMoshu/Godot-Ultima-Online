"""List in-game feedback reports and hand new ones to a visual-review tool (ADR-0061, data_formats section 61)."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess
import sys

SCHEMA = "guo/feedback-report@1"
GROUPS = {"bug": "Bug", "art": "Art", "idea": "Idea"}


def reports_dir(arg: str | None) -> Path:
    value = arg or os.environ.get("GUO_FEEDBACK_DIR")
    if not value:
        raise SystemExit("feedback_reports: no folder. Pass --dir, or set GUO_FEEDBACK_DIR to where the client saves reports "
                         "(default: <client>/Data/Client/Reports).")
    return Path(value)


def load_reports(root: Path) -> list[tuple[Path, dict]]:
    found = []
    if not root.is_dir():
        return found
    for folder in sorted(p for p in root.iterdir() if p.is_dir() and not p.name.endswith(".partial")):
        path = folder / "report.json"
        if not path.is_file():
            continue
        try:
            report = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as e:
            print(f"feedback_reports: skipping {folder.name}: {e}", file=sys.stderr)
            continue
        if report.get("schema") == SCHEMA:
            found.append((folder, report))
    return found


def where(report: dict) -> str:
    p = report.get("player") or {}
    if "x" not in p:
        return "position unknown"
    text = f"map {p.get('map')} at {p.get('x')},{p.get('y')},{p.get('z')} facing {p.get('heading_name', p.get('heading'))}"
    ship = p.get("ship")
    if ship:
        text += f", aboard ship 0x{int(ship.get('serial', 0)):08X}"
    return text


def build_text(report: dict) -> str:
    b = report.get("build") or {}
    return f"GUO {b.get('commit', 'unknown')} ({b.get('branch', '?')}), Godot {b.get('godot', '?')}, {b.get('renderer', '?')}"


def finding(report: dict) -> dict:
    """The player's note is the one finding; the auto-captured state is its evidence."""
    notes = (report.get("notes") or "").strip()
    view = report.get("view") or {}
    light = report.get("lighting") or {}
    nearby = report.get("nearby") or {}
    first_line = notes.splitlines()[0] if notes else "(no note)"
    detail = [notes or "The player left no note.",
              f"Where: {where(report)}.",
              f"View: zoom {view.get('zoom')}, window {view.get('window')}, game window {view.get('game_window')}.",
              f"Lighting: speed mode {light.get('speed_mode')}, water {light.get('water_style')}, "
              f"light {light.get('overall')}/{light.get('personal')}, season {light.get('season')}.",
              f"Nearby: {nearby.get('entities_total', 0)} objects within {nearby.get('radius')} tiles; "
              f"open gumps: {', '.join(report.get('open_gumps') or []) or 'none'}."]
    return {"id": "f01", "group": GROUPS.get(report.get("category"), "Bug"),
            "title": first_line[:120], "detail": " ".join(detail)}


def cmd_list(args) -> int:
    rows = load_reports(reports_dir(args.dir))
    for folder, r in rows:
        if args.new and r.get("status", "new") != "new":
            continue
        print(f"{folder.name}  {r.get('status', 'new'):8} {r.get('category', '?'):5} {where(r)}  "
              f"{(r.get('notes') or '').strip().splitlines()[0][:60] if (r.get('notes') or '').strip() else ''}")
    print(f"{len(rows)} report(s) in {reports_dir(args.dir)}")
    return 0


def cmd_triage(args) -> int:
    tool = args.review_tool or os.environ.get("GUO_VISUAL_REVIEW_TOOL")
    if not tool or not Path(tool).is_file():
        raise SystemExit("feedback_reports: triage needs a visual-review tool (run.py with new/build commands). "
                         "Pass --review-tool or set GUO_VISUAL_REVIEW_TOOL. 'list' works without it.")
    done = 0
    for folder, report in load_reports(reports_dir(args.dir)):
        if report.get("status", "new") != "new" or (args.only and folder.name not in args.only):
            continue
        shot = folder / (report.get("screenshot") or "screenshot.png")
        if not shot.is_file():
            print(f"feedback_reports: {folder.name} has no screenshot; left as new", file=sys.stderr)
            continue
        f = finding(report)
        title = f"{f['group']} report: {f['title']}"[:100]
        command = [sys.executable, tool, "new", args.project, str(shot), "--title", title]
        if args.out_root:
            command += ["--out", str(Path(args.out_root) / f"feedback-{folder.name}")]
        result = subprocess.run(command, capture_output=True, text=True)
        if result.returncode != 0:
            print(result.stdout + result.stderr, file=sys.stderr)
            return result.returncode
        review_dir = Path(result.stdout.strip().splitlines()[-1].strip())
        review_path = review_dir / "review.json"
        review = json.loads(review_path.read_text(encoding="utf-8"))
        review["build"] = build_text(report)
        review["subtitle"] = f"In-game {report.get('category', 'bug')} report, {report.get('created_utc', '')}, {where(report)}."
        review["findings"] = [f]
        review["source_report"] = str(folder)
        review_path.write_text(json.dumps(review, indent=1), encoding="utf-8")
        subprocess.run([sys.executable, tool, "build", str(review_dir)], check=True, capture_output=True)
        report["status"] = "triaged"
        report["review_dir"] = str(review_dir)
        (folder / "report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
        print(f"{folder.name} -> {review_dir}")
        done += 1
    print(f"{done} report(s) sent to visual review")
    return 0


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    p = sub.add_parser("list", help="list reports")
    p.add_argument("--dir")
    p.add_argument("--new", action="store_true", help="only reports not yet triaged")
    p.set_defaults(run=cmd_list)
    p = sub.add_parser("triage", help="make a visual-review folder for each new report")
    p.add_argument("--dir")
    p.add_argument("--review-tool")
    p.add_argument("--project", default="guo")
    p.add_argument("--out-root", help="parent folder for review folders (default: the review tool's)")
    p.add_argument("--only", nargs="*", help="report folder names")
    p.set_defaults(run=cmd_triage)
    args = parser.parse_args(argv)
    return args.run(args)


if __name__ == "__main__":
    sys.exit(main())
