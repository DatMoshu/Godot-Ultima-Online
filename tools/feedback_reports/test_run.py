import json
from pathlib import Path
import re
import sys

sys.path.insert(0, str(Path(__file__).parent))
import run  # noqa: E402

# A report the client wrote (--feedback-report-probe), trimmed to one entry per list.
FIXTURE = json.loads((Path(__file__).parent / "fixtures" / "client_report.json").read_text(encoding="utf-8"))


def write(root: Path, name: str, report: dict, shot=True):
    folder = root / name
    folder.mkdir(parents=True)
    (folder / "report.json").write_text(json.dumps(report), encoding="utf-8")
    if shot:
        (folder / "shot.png").write_bytes(b"png")
    return folder


def test_client_report_follows_org_feedback_v1():
    r = FIXTURE
    assert r["schema"] == "org.feedback.v1" and r["project"] == "guo" and r["source"] == "guo-client"
    assert r["category"] in run.GROUPS and r["image"] == "shot.png" and r["status"] == "new"
    assert re.match(r"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}[+-]\d{2}:\d{2}$", r["created"])
    assert r["history"][0] == {"at": r["created"], "by": "guo-client", "status": "new"}
    c = r["context"]
    assert isinstance(c["window_title"], str) and len(c["screen_size"]) == 2
    assert {"build", "commit", "branch"} <= c["client"].keys()
    assert {"map", "x", "y", "z", "heading", "ship_serial", "region"} <= c["world"].keys()
    assert c["world"]["heading"] in {"N", "NE", "E", "SE", "S", "SW", "W", "NW"}
    assert {"zoom", "lighting", "settings_profile"} <= c["view"].keys()
    for entry in c["nearby"]:
        assert re.match(r"^0x[0-9A-F]{8}$", entry["serial"]) and re.match(r"^0x[0-9A-F]{4}$", entry["graphic"])
        assert {"x", "y", "z"} <= entry.keys()
    assert isinstance(c["log_tail"], list)


def test_finding_uses_first_note_line_and_category():
    report = dict(FIXTURE, notes="roof edge flickers\nsecond line")
    report["context"] = dict(FIXTURE["context"], world=dict(FIXTURE["context"]["world"], ship_serial="0x40001234"))
    f = run.finding(report)
    assert f["group"] == "Art" and f["title"] == "roof edge flickers"
    assert "aboard ship 0x40001234" in f["detail"] and "map 0 at 5451,1154,0 facing SE" in f["detail"]


def test_load_skips_partial_foreign_and_broken(tmp_path):
    write(tmp_path, "20261215-003011-a", FIXTURE)
    write(tmp_path, "20261215-003012-b.partial", FIXTURE)
    write(tmp_path, "c_other", {"schema": "other"})
    (tmp_path / "d_broken").mkdir()
    (tmp_path / "d_broken" / "report.json").write_text("{", encoding="utf-8")
    assert [f.name for f, _ in run.load_reports(tmp_path)] == ["20261215-003011-a"]


def test_triage_marks_report_seen_and_fills_review(tmp_path):
    reports = tmp_path / "reports"
    folder = write(reports, "20261215-003011-probe-roof-edge-flickers-here", FIXTURE)
    tool = tmp_path / "fake_review.py"
    tool.write_text(
        "import sys, json, pathlib\n"
        "if sys.argv[1] == 'new':\n"
        "    out = pathlib.Path(sys.argv[sys.argv.index('--out') + 1]); out.mkdir(parents=True)\n"
        "    (out / 'review.json').write_text(json.dumps({'title': sys.argv[sys.argv.index('--title') + 1], 'findings': []}))\n"
        "    print(out)\n", encoding="utf-8")
    assert run.main(["triage", "--dir", str(reports), "--review-tool", str(tool), "--out-root", str(tmp_path / "rv")]) == 0
    report = json.loads((folder / "report.json").read_text(encoding="utf-8"))
    assert report["status"] == "seen" and report["history"][-1]["status"] == "seen"
    review = json.loads((Path(report["review_dir"]) / "review.json").read_text(encoding="utf-8"))
    assert review["findings"][0]["group"] == "Art" and FIXTURE["context"]["client"]["commit"] in review["build"]
    # A second triage leaves reviewed reports alone.
    assert run.main(["triage", "--dir", str(reports), "--review-tool", str(tool), "--out-root", str(tmp_path / "rv2")]) == 0
    assert not (tmp_path / "rv2").exists()
