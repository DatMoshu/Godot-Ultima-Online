import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).parent))
import run  # noqa: E402

REPORT = {
    "schema": run.SCHEMA, "category": "art", "notes": "roof edge flickers\nsecond line", "status": "new",
    "created_utc": "2026-12-15T06:07:16.075Z", "screenshot": "screenshot.png",
    "build": {"commit": "abc12345", "branch": "int", "godot": "4.7.2-stable", "renderer": "vulkan"},
    "player": {"map": 0, "x": 1, "y": 2, "z": 3, "heading_name": "Down",
               "ship": {"serial": 0x40001234}},
    "view": {"zoom": 0.7}, "lighting": {"speed_mode": False}, "nearby": {"entities_total": 2, "radius": 6},
    "open_gumps": ["PaperDollGump"], "log_tail": [],
}


def write(root: Path, name: str, report: dict, shot=True):
    folder = root / name
    folder.mkdir(parents=True)
    (folder / "report.json").write_text(json.dumps(report), encoding="utf-8")
    if shot:
        (folder / "screenshot.png").write_bytes(b"png")
    return folder


def test_finding_uses_first_note_line_and_category(tmp_path):
    f = run.finding(REPORT)
    assert f["group"] == "Art" and f["title"] == "roof edge flickers"
    assert "aboard ship 0x40001234" in f["detail"] and "map 0 at 1,2,3" in f["detail"]


def test_load_skips_partial_foreign_and_broken(tmp_path):
    write(tmp_path, "a_art", REPORT)
    write(tmp_path, "b_bug.partial", REPORT)
    write(tmp_path, "c_other", {"schema": "other"})
    (tmp_path / "d_broken").mkdir()
    (tmp_path / "d_broken" / "report.json").write_text("{", encoding="utf-8")
    assert [f.name for f, _ in run.load_reports(tmp_path)] == ["a_art"]


def test_triage_marks_report_and_fills_review(tmp_path):
    reports = tmp_path / "reports"
    folder = write(reports, "20261215-060716_art", REPORT)
    tool = tmp_path / "fake_review.py"
    tool.write_text(
        "import sys, json, pathlib\n"
        "if sys.argv[1] == 'new':\n"
        "    out = pathlib.Path(sys.argv[sys.argv.index('--out') + 1]); out.mkdir(parents=True)\n"
        "    (out / 'review.json').write_text(json.dumps({'title': sys.argv[sys.argv.index('--title') + 1], 'findings': []}))\n"
        "    print(out)\n", encoding="utf-8")
    assert run.main(["triage", "--dir", str(reports), "--review-tool", str(tool), "--out-root", str(tmp_path / "rv")]) == 0
    report = json.loads((folder / "report.json").read_text(encoding="utf-8"))
    assert report["status"] == "triaged"
    review = json.loads((Path(report["review_dir"]) / "review.json").read_text(encoding="utf-8"))
    assert review["findings"][0]["group"] == "Art" and "abc12345" in review["build"]
    # A second triage leaves triaged reports alone.
    assert run.main(["triage", "--dir", str(reports), "--review-tool", str(tool), "--out-root", str(tmp_path / "rv2")]) == 0
    assert not (tmp_path / "rv2").exists()
