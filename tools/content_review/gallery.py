"""REVIEW.html, the coverage manifest and the contact sheets for one result folder."""

from __future__ import annotations

import html
import json
from pathlib import Path

from PIL import Image, ImageDraw

_CSS = """
body{font:14px/1.45 system-ui,sans-serif;margin:0;background:#16130f;color:#e8e2d4}
main{max-width:1500px;margin:0 auto;padding:18px}
h1{font-size:22px}h2{font-size:18px;margin-top:32px;border-bottom:1px solid #5c554a;padding-bottom:4px}
a{color:#e0b050}table{border-collapse:collapse}td,th{padding:3px 10px;text-align:right;border-bottom:1px solid #332d25}
td:first-child,th:first-child{text-align:left}
.tldr{background:#231e17;border-left:4px solid #e0b050;padding:10px 16px;font-size:16px}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(340px,1fr));gap:12px}
.card{background:#231e17;border:1px solid #3d362c;padding:8px;overflow:hidden}
.card img{max-width:100%;image-rendering:pixelated;display:block;margin:6px 0;background:#000}
.id{font:12px ui-monospace,monospace;word-break:break-all}
.pill{display:inline-block;padding:0 7px;border-radius:9px;font-size:12px;margin-right:4px;color:#16130f}
.pass,.ok,.captured,.reference{background:#7fbf6a}.issue,.bad,.blocked{background:#e2604f}
.unreviewed,.stale,.pending{background:#d8b24a}.excluded{background:#8a8172}
.note{color:#bdb39f;font-size:13px;white-space:pre-wrap}.small{font-size:12px;color:#9c927f}
"""


def _pill(text: str, cls: str | None = None) -> str:
    return f'<span class="pill {cls or text}">{html.escape(text)}</span>'


def contact_sheets(record: dict, out: Path, cell: tuple[int, int] = (320, 260), columns: int = 6, rows: int = 4) -> list[str]:
    """Labelled sheets of the crops, so many cases can be looked at in one picture."""
    made = []
    by_kind: dict[str, list[dict]] = {}
    for case in record["cases"]:
        if case.get("crop") or case.get("shot"):
            by_kind.setdefault(f"{case['kind']}_{case['viewport']}", []).append(case)
    (out / "sheets").mkdir(exist_ok=True)
    for key, cases in sorted(by_kind.items()):
        cases.sort(key=lambda c: c["id"])
        per = columns * rows
        for page in range(0, len(cases), per):
            sheet = Image.new("RGB", (columns * cell[0], rows * (cell[1] + 16)), (22, 19, 15))
            draw = ImageDraw.Draw(sheet)
            for n, case in enumerate(cases[page:page + per]):
                picture = Image.open(out / (case.get("crop") or case["shot"])).convert("RGB")
                picture.thumbnail(cell, Image.NEAREST if picture.width <= cell[0] * 2 else Image.BILINEAR)
                x, y = (n % columns) * cell[0], (n // columns) * (cell[1] + 16)
                sheet.paste(picture, (x + (cell[0] - picture.width) // 2, y + 16))
                draw.text((x + 3, y + 2), case["id"].split(".", 2)[-1][:50], fill=(224, 176, 80))
            name = f"sheets/{key}_{page // per + 1:02d}.jpg"
            sheet.save(out / name, quality=85)
            made.append(name)
    return made


def write(book, record: dict, out: Path) -> None:
    rows = book.rows()
    by_id = {r["id"]: r for r in rows}
    by_case: dict[str, list[dict]] = {}
    for r in rows:
        for case_id in r.get("cases", []):
            by_case.setdefault(case_id, []).append(r)
    captured: dict[str, list[dict]] = {}
    for case in record["cases"]:
        captured.setdefault(case["id"], []).append(case)
    for r in rows:
        shots = [s for case_id in (r.get("cases") or [r["id"]]) for s in captured.get(case_id, [])]
        r["capture"] = ("captured" if any(s["status"] == "captured" for s in shots) else
                        "blocked" if shots else ("no-fixture" if r.get("fixture") == "none" else "not-run"))
        if shots and r["capture"] == "blocked":
            r["capture_reason"] = shots[0].get("reason", "")
    coverage = {"pins": record.get("pins", {}), "entries": rows}
    (out / "coverage.json").write_text(json.dumps(coverage, indent=1), encoding="utf-8")
    sheets = contact_sheets(record, out)

    groups = sorted({(r["kind"], r["scope"]) for r in rows})
    cols = ["captured", "blocked", "no-fixture", "not-run"]
    verdicts = ["pass", "reference", "issue", "stale", "unreviewed", "excluded"]
    table = ["<table><tr><th>kind / scope</th><th>entries</th>" + "".join(f"<th>{c}</th>" for c in cols)
             + "".join(f"<th>{v}</th>" for v in verdicts) + "</tr>"]
    for kind, scope in groups:
        mine = [r for r in rows if r["kind"] == kind and r["scope"] == scope]
        table.append(f"<tr><td>{kind} / {scope}</td><td>{len(mine)}</td>"
                     + "".join(f"<td>{sum(1 for r in mine if r['capture'] == c and r['status'] != 'excluded')}</td>" for c in cols)
                     + "".join(f"<td>{sum(1 for r in mine if r['status'] == v)}</td>" for v in verdicts) + "</tr>")
    table.append("</table>")

    intro = (out / "TLDR.html").read_text(encoding="utf-8") if (out / "TLDR.html").is_file() else (
        "<p>No summary written yet for this run (TLDR.html in this folder).</p>")
    pins = record.get("pins", {})
    parts = [f"<!doctype html><meta charset='utf-8'><title>GUO content review</title><style>{_CSS}</style><main>",
             "<h1>GUO content review</h1>", f"<div class='tldr'>{intro}</div>",
             (out / "ISSUES.html").read_text(encoding="utf-8") if (out / "ISSUES.html").is_file() else "",
             "<h2>Coverage</h2>", "\n".join(table),
             f"<p class='small'>Source {html.escape(pins.get('commit', '?')[:12])} on {html.escape(pins.get('branch', '?'))}"
             f"{' (uncommitted changes)' if pins.get('dirty') else ''}, client data {html.escape(pins.get('client_version', '?'))}, "
             f"captured {html.escape(pins.get('when', '?'))}. Sessions: "
             + ", ".join(f"{s['adapter']} {s['viewport']}: {s['cases']} cases in {s['secs']} s" for s in record.get("sessions", []))
             + ". Automated: capture, size, art, bounds and placement checks. Looks are judged by a reviewer; verdicts below name who.</p>"]
    if sheets:
        parts.append("<p>Contact sheets: " + " ".join(f"<a href='{s}'>{Path(s).stem}</a>" for s in sheets) + "</p>")
    for kind in sorted({c["kind"] for c in record["cases"]}):
        parts.append(f"<h2 id='{kind}'>{kind}</h2><div class='grid'>")
        for case in sorted((c for c in record["cases"] if c["kind"] == kind), key=lambda c: (c["id"], c["viewport"])):
            entries = by_case.get(case["id"]) or ([by_id[case["id"]]] if case["id"] in by_id else [])
            bad = [k for k in case["checks"] if not k["ok"]]
            parts.append("<div class='card'>" + _pill(case["status"]) + _pill(case["viewport"], "excluded")
                         + (_pill("expected to fail", "excluded") if case.get("expected") else "")
                         + "".join(_pill(e["status"]) for e in entries[:1])
                         + f"<div class='id'>{html.escape(case['id'])}</div><div>{html.escape(case.get('title', ''))}</div>")
            picture = case.get("crop") or case.get("shot")
            if picture:
                parts.append(f"<a href='{case.get('shot', picture)}'><img loading='lazy' src='{picture}'></a>")
            if case["status"] == "blocked":
                parts.append(f"<div class='note'>Blocked: {html.escape(case.get('reason', ''))}</div>")
            for k in bad:
                parts.append(f"<div class='note'>{_pill(k['name'], 'bad')} {html.escape(k['detail'])}</div>")
            for e in entries:
                review = e.get("review")
                if review:
                    parts.append(f"<div class='note'>{_pill(e['status'])}{html.escape(e['name'])}: {html.escape(review.get('note', ''))} "
                                 f"<span class='small'>({html.escape(review.get('by', ''))}, {html.escape(review.get('date', ''))})</span></div>")
            for obj in case.get("objects", [])[:4]:
                parts.append(f"<div class='small'>{obj['kind']} 0x{obj['graphic']:04X} hue {obj['hue']} {html.escape(obj.get('name') or '')}</div>")
            sources = sorted({s for e in entries for s in e["sources"]})
            if sources:
                parts.append("<div class='small'>" + "<br>".join(html.escape(s) for s in sources[:4]) + "</div>")
            parts.append("</div>")
        parts.append("</div>")
    missing = [r for r in rows if r["capture"] in ("no-fixture", "blocked") and r["status"] != "excluded"]
    if missing:
        parts.append("<h2 id='uncaptured'>Not captured</h2><table><tr><th>entry</th><th>scope</th><th>why</th></tr>")
        for r in missing:
            parts.append(f"<tr><td class='id'>{html.escape(r['id'])}</td><td>{r['scope']}</td>"
                         f"<td style='text-align:left'>{html.escape(r.get('capture_reason') or r.get('why', ''))}</td></tr>")
        parts.append("</table>")
    excluded = [r for r in rows if r["status"] == "excluded"]
    if excluded:
        parts.append("<h2>Not surfaces</h2><table>" + "".join(
            f"<tr><td class='id'>{html.escape(r['id'])}</td><td style='text-align:left'>{html.escape(r['why'])}</td></tr>" for r in excluded)
            + "</table>")
    parts.append("</main>")
    (out / "REVIEW.html").write_text("\n".join(parts), encoding="utf-8")
