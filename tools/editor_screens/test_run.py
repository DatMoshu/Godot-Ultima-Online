"""Exercise the review pipeline with a PNG drawn entirely in the fixture."""
import json
import struct
import zlib

import pytest

import run
from review_page import inline_json
from validation import MEASURED, MERGED, merge_capture


def write_json(path, data):
    path.write_text(json.dumps(data), encoding="utf-8")


def make_png(width, height):
    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))

    header = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    pixels = (b"\x00" + b"\xff\xcc\x99" * width) * height
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
            + chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b""))


@pytest.fixture
def capture(tmp_path):
    folder = tmp_path / "capture"
    folder.mkdir()
    (folder / "art.png").write_bytes(make_png(16, 12))
    skipped = [{"name": "ai", "reason": "AI is disabled."}]
    index = {"schema": MEASURED, "not_captured": skipped,
             "screens": [{"name": "art", "png": "art.png", "measured": "art.measured.json"}]}
    rect = {"x": 2, "y": 1, "w": 10, "h": 8}
    root = {"region": "assets", "path": ".", "key": "assets/.", "class": "PanelContainer",
            "text": "", "tooltip": "", "rect": rect, "state": {"visible": True}}
    button = dict(root, path="@Button@42", key="assets/Button[0]", text="Open", **{"class": "Button"})
    layout = {"region": "assets", "path": ".", "key": "assets/.", "type": "PanelContainer",
              "separation": None, "alignment": None, "margins": {}, "size_flags": {"horizontal": "Fill",
              "vertical": "Fill"}, "custom_minimum_size": [0, 0]}
    measured = {"schema": MEASURED, "name": "art", "window_size": [16, 12],
                "captured_utc": "2026-01-01T00:00:00Z", "godot_version": "4.7.2",
                "regions": [{"name": "assets", "rect": rect, "role": "main_screen"}],
                "controls": [root, button], "layout": [layout], "colours": [], "fonts": [],
                "not_captured": skipped}
    write_json(folder / "screens.measured.index.json", index)
    write_json(folder / "art.measured.json", measured)
    manifest = tmp_path / "screens.json"
    write_json(manifest, {"art": {"reach": "Open Assets.", "purpose": {"assets/Button[0]": "Open selected art."},
                                  "known_problems": ["Waiting for review."], "states_shown": ["Loaded"]}})
    return folder, manifest, measured, index


def test_merge_only_writes_review(capture, monkeypatch, capsys):
    folder, manifest, _, _ = capture
    def merge_fixture(folder, manifest, root):
        return merge_capture(folder, manifest, root, required={"art", "ai"})

    monkeypatch.setattr(run, "merge_capture", merge_fixture)
    monkeypatch.setattr(run, "MANIFEST", manifest)
    run.main(["--merge-only", str(folder)])
    merged = json.loads((folder / "art.json").read_text(encoding="utf-8"))
    assert merged["schema"] == MERGED
    assert merged["controls"][0]["purpose"] is None
    assert merged["controls"][1]["purpose"] == "Open selected art."
    assert merged["controls"][1]["path"] == "@Button@42"
    assert merged["layout"][0]["key"] == merged["controls"][0]["key"]
    assert merged["reach"] == "Open Assets."
    assert merged["states_shown"] == ["Loaded"]
    assert merged["known_problems"] == ["Waiting for review."]
    assert "1 controls with purpose: null, 0 captured screens without reach" in capsys.readouterr().out
    page = (folder / "index.html").read_text(encoding="utf-8")
    assert '"Assets panels":["art"]' in page
    assert '"reason":"AI is disabled."' in page
    assert 'id="data-art"' in page
    assert "pointerenter" in page
    assert "http://" not in page and "https://" not in page


@pytest.mark.parametrize("problem,message", [
    ("outside", "rectangle outside"),
    ("duplicate_key", "duplicate control paths or keys"),
    ("missing_key", "key is missing"),
    ("bad_layout", "invalid or duplicate control reference"),
    ("drive", "contains a local path"),
    ("profile", "contains a local path"),
    ("account", "contains a user profile or configured account name"),
    ("duplicate_name", "duplicate screen names"),
    ("bad_filename", "incorrect PNG filename"),
    ("bad_png", "missing a PNG header"),
    ("no_reason", "needs a reason"),
    ("missing_screen", "missing required screens"),
])
def test_reject_invalid_capture(capture, monkeypatch, problem, message):
    folder, manifest, measured, index = capture
    monkeypatch.setenv("UO_SHARD_GM_ACCOUNT", "fixture-private-lane")
    required = {"art", "ai"}
    if problem == "outside":
        measured["controls"][0]["rect"]["w"] = 17
    elif problem == "duplicate_key":
        measured["controls"][1]["key"] = "assets/."
    elif problem == "missing_key":
        del measured["controls"][0]["key"]
    elif problem == "bad_layout":
        measured["layout"][0]["key"] = "assets/Unknown"
    elif problem == "drive":
        measured["controls"][0]["text"] = r"D:\private\notes"
    elif problem == "profile":
        measured["controls"][0]["text"] = "/home/private"
    elif problem == "account":
        measured["controls"][0]["text"] = "Fixture-Private-Lane"
    elif problem == "duplicate_name":
        index["screens"].append(index["screens"][0])
    elif problem == "bad_filename":
        index["screens"][0]["png"] = "../art.png"
    elif problem == "bad_png":
        (folder / "art.png").write_bytes(b"broken")
    elif problem == "no_reason":
        index["not_captured"][0]["reason"] = ""
    elif problem == "missing_screen":
        required.add("world")
    write_json(folder / "screens.measured.index.json", index)
    write_json(folder / "art.measured.json", measured)
    with pytest.raises(ValueError, match=message):
        merge_capture(folder, manifest, folder.parent, required=required)


def test_embedded_text_cannot_close_script_or_embed_a_url():
    text = "</script><script>alert(1)</script>\nhttps://example.test/"
    encoded = inline_json({"text": text})
    assert "</script>" not in encoded
    assert "https://" not in encoded
    assert json.loads(encoded)["text"] == text


def test_output_inside_checkout_is_rejected(tmp_path):
    root = tmp_path / "checkout"
    with pytest.raises(ValueError, match="outside the checkout"):
        run.external_folder(root / "build", root)
    assert run.external_folder(tmp_path / "capture", root) == tmp_path / "capture"
