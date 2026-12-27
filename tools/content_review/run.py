#!/usr/bin/env python3
"""Content review: capture every GUO-only surface and content type, check it, and track its review.

    python tools/content_review/run.py check [--changed REF] [--report]
    python tools/content_review/run.py list [--kind gump] [--status unreviewed]
    python tools/content_review/run.py case ID --account NAME [--viewport desktop] [--out DIR]
    python tools/content_review/run.py batch --account NAME [--kind K ...] [--viewport V ...] [--out DIR]
    python tools/content_review/run.py approve ID --verdict pass|issue|reference --by NAME --note TEXT
    python tools/content_review/run.py gallery --out DIR

See README.md. Exit 0 = everything asked for passed, 1 = a case or a check failed, 2 = bad arguments.
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import re
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
sys.path.insert(0, str(HERE))
from guo import client  # noqa: E402

import checks  # noqa: E402
import discover  # noqa: E402
import gallery  # noqa: E402

MANIFEST = HERE / "manifest.json"
REVIEWS = HERE / "reviews.json"
VERDICTS = ("pass", "issue", "reference")
KINDS = ("gump", "static", "multi", "mobile", "land", "effect")


def safe(case_id: str) -> str:
    return re.sub(r"[^A-Za-z0-9]+", "_", case_id).strip("_")


def load_json(path: Path, default):
    return json.loads(path.read_text(encoding="utf-8")) if path.is_file() else default


class Book:
    """The manifest, the reviews and the inventory, reconciled."""

    def __init__(self, root: Path, upstream: Path | None, manifest: Path = MANIFEST, reviews: Path = REVIEWS):
        self.root = root
        self.manifest = load_json(manifest, {})
        self.reviews_path = reviews
        self.reviews = load_json(reviews, {})
        self.found = {f.id: f for f in discover.inventory(root, upstream)}
        self.cases: dict[str, dict] = {}
        self.covered: dict[str, str] = {}
        self.covering: dict[str, list[str]] = {}
        for case in self.manifest.get("cases", []):
            self.cases[case["id"]] = case
            for name in case.get("covers", []):
                self.covered.setdefault(name, case["id"])
                self.covering.setdefault(name, []).append(case["id"])
        templates = self.manifest.get("templates", {})
        names = {f.name: f for f in self.found.values() if f.origin == "shard"}
        for f in self.found.values():
            if f.origin != "shard" or f.id in self.cases:
                continue
            what = f.name
            if f.kind == "gump":
                opener = names.get(f.opened_by)
                if opener is None or not opener.constructible:
                    continue
                what = opener.name
            elif not f.constructible:
                continue
            template = templates.get(f"{f.kind}.shard")
            if f.kind == "gump":
                template = templates.get("gump.shard.mobile" if names[what].kind == "mobile" else "gump.shard.item")
            if template:
                self.cases[f.id] = {
                    "id": f.id, "kind": f.kind, "adapter": "shotdump", "auto": True,
                    "title": f"{f.name} ({f.base})" + (f", opened by {what}" if f.kind == "gump" else ""),
                    "steps": [s.replace("{type}", what) for s in template],
                    "world": f.kind != "gump",
                }

    def fingerprint(self, case_id: str) -> str:
        if case_id in self.found:
            return self.found[case_id].fingerprint
        case = self.cases.get(case_id, {})
        parts = [self.found[f"gump.client.{n}"].fingerprint for n in case.get("covers", []) if f"gump.client.{n}" in self.found]
        return discover.file_fingerprint(self.root, case.get("source", [])) if not parts else "+".join(sorted(parts))

    def rows(self) -> list[dict]:
        """One row per thing to review: every found surface, and every manifest case that stands alone."""
        not_surfaces = self.manifest.get("not_surfaces", {})
        gaps = self.manifest.get("gaps", {})
        rows = []
        for f in self.found.values():
            case_id = f.id if f.id in self.cases else ("" if f.origin == "shard" else self.covered.get(f.name, ""))
            row = {"id": f.id, "cases": [f.id] if f.id in self.cases else ([] if f.origin == "shard" else self.covering.get(f.name, [])), "kind": f.kind, "scope": f.scope, "origin": f.origin, "name": f.name, "sources": f.sources,
                   "case": case_id, "fingerprint": f.fingerprint, "base": f.base}
            if f.name in not_surfaces and f.origin == "client":
                row["status"], row["why"] = "excluded", not_surfaces[f.name]
            else:
                self._review(row, f.id, f.fingerprint)
                if not case_id:
                    row["fixture"] = "none"
                    row["why"] = gaps.get(f.id) or gaps.get(f.name) or (
                        "no parameterless [Constructible] way to make it" if f.origin == "shard" else "no fixture in manifest.json")
            rows.append(row)
        for case in self.manifest.get("cases", []):
            if case["id"] in self.found or case.get("covers"):
                continue
            row = {"id": case["id"], "cases": [case["id"]], "kind": case["kind"], "scope": case.get("scope", "player"), "origin": "manifest",
                   "name": case.get("title", case["id"]), "sources": case.get("source", []), "case": case["id"],
                   "fingerprint": self.fingerprint(case["id"]), "base": ""}
            self._review(row, case["id"], row["fingerprint"])
            rows.append(row)
        return sorted(rows, key=lambda r: r["id"])

    def _review(self, row: dict, key: str, fingerprint: str) -> None:
        review = self.reviews.get(key)
        if review is None:
            row["status"] = "unreviewed"
        elif review.get("fingerprint") != fingerprint:
            row["status"], row["review"] = "stale", review
        else:
            row["status"], row["review"] = review["verdict"], review


def changed_files(root: Path, ref: str) -> set[str]:
    out = subprocess.run(["git", "-C", str(root), "diff", "--name-only", ref, "--"], capture_output=True, text=True, check=True).stdout
    untracked = subprocess.run(["git", "-C", str(root), "ls-files", "--others", "--exclude-standard"],
                               capture_output=True, text=True, check=True).stdout
    return {line.strip() for line in (out + untracked).splitlines() if line.strip()}


def cmd_check(book: Book, args) -> int:
    rows = book.rows()
    if args.changed:
        touched = changed_files(book.root, args.changed)
        rows = [r for r in rows if any(s.split("#")[0] in touched for s in r["sources"]) and r["status"] != "pass"
                and r["status"] != "reference"]
    counts: dict[tuple[str, str], int] = {}
    for r in rows:
        counts[(r["kind"] + "/" + r["scope"], r["status"])] = counts.get((r["kind"] + "/" + r["scope"], r["status"]), 0) + 1
    statuses = ["pass", "reference", "issue", "stale", "unreviewed", "excluded"]
    print(f"{'kind/scope':<16}" + "".join(f"{s:>11}" for s in statuses) + f"{'no fixture':>12}")
    for group in sorted({k for k, _ in counts}):
        nofix = sum(1 for r in rows if r["kind"] + "/" + r["scope"] == group and r.get("fixture") == "none")
        print(f"{group:<16}" + "".join(f"{counts.get((group, s), 0):>11}" for s in statuses) + f"{nofix:>12}")
    failing = [r for r in rows if r["scope"] == "player" and (r["status"] in ("unreviewed", "stale", "issue") or r.get("fixture") == "none")]
    for r in failing[: None if args.verbose or args.changed else 0]:
        print(f"  {r['status']:<10} {r['id']}" + (f"  (no fixture: {r['why']})" if r.get("fixture") == "none" else ""))
    scope = f"changed since {args.changed}" if args.changed else "all"
    print(f"content review ({scope}): {len(rows)} entries, {len(failing)} player-facing entries not passed")
    return 0 if args.report or not failing else 1


def cmd_list(book: Book, args) -> int:
    for r in book.rows():
        if (args.kind and r["kind"] not in args.kind) or (args.status and r["status"] not in args.status):
            continue
        fixture = "-" if r.get("fixture") == "none" else book.cases.get(r["case"], {}).get("adapter", "?")
        print(f"{r['status']:<10} {r['scope']:<7} {fixture:<9} {r['id']}")
    return 0


def cmd_approve(book: Book, args) -> int:
    known = {r["id"]: r for r in book.rows()}
    bad = [i for i in args.id if i not in known]
    if bad:
        print(f"unknown id(s): {', '.join(bad)} (run.py list)", file=sys.stderr)
        return 2
    for case_id in args.id:
        book.reviews[case_id] = {"verdict": args.verdict, "by": args.by, "date": dt.date.today().isoformat(), "note": args.note,
                                 "fingerprint": known[case_id]["fingerprint"], **({"evidence": args.evidence} if args.evidence else {})}
    book.reviews_path.write_text(json.dumps(dict(sorted(book.reviews.items())), indent=1) + "\n", encoding="utf-8")
    print(f"recorded {args.verdict} for {len(args.id)} entr{'y' if len(args.id) == 1 else 'ies'}")
    return 0


# ----------------------------------------------------------------------------------------------- capture


def client_env(cfg) -> dict:
    inherited = {key: value for key, value in os.environ.items()
                 if key not in {"GUO_REVIEW_FIXTURE", "GUO_SHOT_DUMP"}}
    return {**inherited, "UO_CLIENT_DATA": str(cfg.client_data), "UO_CACHE_DIR": str(cfg.cache_dir),
            "UO_CLIENT_VERSION": cfg.client_version, "UO_SHARD_HOST": cfg.shard_host, "UO_SHARD_PORT": str(cfg.shard_port),
            "UO_SHARD_GM_ACCOUNTS": ",".join(cfg.shard_gm_accounts), "UO_SHARD_GM_PASSWORD": cfg.shard_gm_password}


def client_command(cfg, size: tuple[int, int], account: str, extra: list[str], login: bool = True) -> list[str]:
    password = cfg.shard_gm_password if account in cfg.shard_gm_accounts else account
    args = ["--silent", "--no-focus", "--no-splash",
            "--scratch-profile", "--window-size", f"{size[0]},{size[1]}", "--account", account]
    args += (["--autologin", "--password", password] if login else []) + extra
    return client.command(cfg, f"content_review: capture as {account}", args)


def run_client(cmd: list[str], env: dict, log: Path, done, timeout: float) -> tuple[bool, float]:
    """Run until done() says so or the client exits; never leave it running."""
    start = time.monotonic()
    with log.open("w", encoding="utf-8", errors="replace") as out:
        proc = subprocess.Popen(cmd, stdout=out, stderr=subprocess.STDOUT, env=env)
        finished = False
        while time.monotonic() - start < timeout and proc.poll() is None:
            if done():
                finished = True
                time.sleep(1.5)
                break
            time.sleep(0.5)
        finished = finished or done()
        if proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=8)
            except subprocess.TimeoutExpired:
                proc.kill()
    return finished, time.monotonic() - start


def mutates(case: dict) -> bool:
    return case.get("adapter") == "shotdump" and any(s.startswith(("place:", "give:")) for s in case["steps"])


def validate_steps(steps: list[str], *, placement: bool = False) -> None:
    allowed = {"surface", "wait", "land", "set", "goto", "walk", "anim", "sun", "cmd", "say"}
    if placement:
        allowed.update(("place", "give", "use"))
    for step in steps:
        verb, _, arg = step.partition(":")
        if (verb not in allowed or any(char in step for char in "|;\r\n")
                or (verb == "say" and not re.fullmatch(r"\[go -?\d+ -?\d+(?: -?\d+)?", arg))):
            raise SystemExit(f"unsupported content-review step: {step}")


def case_steps(case: dict, name: str) -> list[str]:
    validate_steps(case["steps"], placement=True)
    validate_steps(case.get("after", []))
    places = mutates(case)
    moves = any(s.startswith(("goto:", "walk:", "say:")) for s in case["steps"])
    if places and moves:
        raise SystemExit(f"{case['id']}: a fixture case must stay at its marked position through cleanup")
    mark = "mark:fixture" if places else "mark"
    steps = [f"note:case {case['id']}", "surface:clear", mark, *case["steps"], "wait:500", f"surfaces:{name}", f"shot:{name}"]
    if places:
        steps.append("sweep")
    return steps + ["surface:close", *case.get("after", [])]


def shotdump_session(cfg, book: Book, cases: list[dict], viewport: str, account: str, work: Path,
                     fixture: str | None = None) -> dict:
    has_mutation = any(map(mutates, cases))
    if has_mutation:
        require_fixture(cfg, fixture)
    size = tuple(book.manifest["viewports"][viewport])
    pad = book.manifest["pad"]
    label = f"shotdump_{viewport}"
    session = work / label
    session.mkdir(parents=True, exist_ok=True)
    (session / "guo.done").unlink(missing_ok=True)
    steps = list(book.manifest.get("session_steps", []))
    validate_steps(steps)
    for case in cases:
        name = safe(case["id"])
        (session / f"guo_{name}.png").unlink(missing_ok=True)
        (session / f"guo_{name}.surfaces.json").unlink(missing_ok=True)
        steps += case_steps(case, name)
    spec = f"{work};{label};{pad[0]};{pad[1]};{pad[2]};{book.manifest.get('zoom', 1.0)};" + "|".join(steps)
    if len(spec) > 30000:
        raise SystemExit(f"session too long for one environment variable ({len(spec)} characters): batch fewer cases")
    env = {**client_env(cfg), "GUO_SHOT_DUMP": spec, "GUO_SHOT_VARIANT": "guo"}
    if has_mutation:
        env["GUO_REVIEW_FIXTURE"] = fixture
    cmd = client_command(cfg, size, account, ["--play", "--postfx", "off"])
    budget = 90 + sum(8 + 2 * len(c["steps"]) for c in cases)
    ok, secs = run_client(cmd, env, session / "client.log", (session / "guo.done").exists, budget)
    notes = (session / "guo.done").read_text(encoding="utf-8", errors="replace").splitlines() if ok else []
    per_case: dict[str, list[str]] = {}
    current = None
    for line in notes:
        if line.startswith("case "):
            current = line[5:].strip()
            per_case[current] = []
        elif current:
            per_case[current].append(line)
    results = {}
    for case in cases:
        name = safe(case["id"])
        shot = session / f"guo_{name}.png"
        surfaces = session / f"guo_{name}.surfaces.json"
        log = per_case.get(case["id"], [])
        if mutates(case) and not any(line.startswith("sweep: ok ") for line in log):
            log = [*log, "sweep: FAIL cleanup was not confirmed; discard the scratch fixture"]
        results[case["id"]] = {
            "shot": shot if shot.is_file() else None, "surfaces": load_json(surfaces, None), "log": log,
            "blocked": None if shot.is_file() else ("the session ended before this case" if ok or notes else
                                                    f"the client never finished the session (see {session / 'client.log'})"),
        }
    return {"results": results, "secs": secs, "ok": ok, "cases": len(cases), "label": label}


def probe_session(cfg, book: Book, probe: str, cases: list[dict], viewport: str, account: str, work: Path) -> dict:
    spec = book.manifest["probes"][probe]
    size = tuple(book.manifest["viewports"][viewport])
    label = f"probe_{safe(probe)}_{viewport}"
    session = work / label
    session.mkdir(parents=True, exist_ok=True)
    for old in session.glob("*.png"):
        old.unlink()
    cmd = client_command(cfg, size, account, [*spec["args"], "--screenshot-dir", str(session), "--screenshot-name", "r"],
                         login=spec.get("login", True))
    env = client_env(cfg)
    for key, value in spec.get("env", {}).items():
        env[key] = value.replace("{out}", str(session))
    ok, secs = run_client(cmd, env, session / "client.log", lambda: False, spec.get("timeout", 300))
    results = {}
    for case in cases:
        shot = session / f"r_{case['shot']}.png"
        if not shot.is_file():  # some probes number their pictures instead of taking the tag
            shot = next(iter(sorted(session.glob(f"*_{case['shot']}.png"))), shot)
        results[case["id"]] = {"shot": shot if shot.is_file() else None, "surfaces": None, "log": [],
                               "blocked": None if shot.is_file() else f"probe {probe} wrote no '{case['shot']}' picture (see {session / 'client.log'})"}
    return {"results": results, "secs": secs, "ok": True, "cases": len(cases), "label": label}


def require_fixture(cfg, fixture: str | None) -> None:
    if (not fixture or not re.fullmatch(r"review-[0-9a-f]{20}", fixture)
            or cfg.shard_host != "127.0.0.1" or not 1024 <= cfg.shard_port <= 65535 or cfg.shard_port == 2593):
        raise SystemExit("mutation cases require --fixture NAME and a disposable review shard on an alternate loopback port")


def capture(cfg, book: Book, wanted: list[dict], viewports: list[str], account: str, out: Path, work: Path,
            fixture: str | None = None) -> dict:
    """Run the fewest client sessions that cover the wanted cases, then check and file every picture."""
    record = {"cases": [], "sessions": []}
    if any(map(mutates, wanted)):
        require_fixture(cfg, fixture)
    for viewport in viewports:
        cases = [c for c in wanted if viewport in c.get("viewports", ["desktop"]) or len(viewports) == 1 and c.get("auto")]
        groups: dict[str, list[dict]] = {}
        for case in cases:
            key = "shotdump" if case["adapter"] == "shotdump" else "probe:" + case["probe"]
            groups.setdefault(key, []).append(case)
        for key, group in groups.items():
            chunks = [group]
            if key == "shotdump":
                chunks, size = [[]], 0
                for case in group:
                    cost = sum(len(s) + 1 for s in case_steps(case, safe(case["id"])))
                    if size + cost > 24000:
                        chunks.append([])
                        size = 0
                    chunks[-1].append(case)
                    size += cost
            for n, chunk in enumerate(chunks):
                if key == "shotdump":
                    session = shotdump_session(cfg, book, chunk, viewport, account, work / f"part{n}", fixture)
                else:
                    session = probe_session(cfg, book, key[6:], chunk, viewport, account, work)
                record["sessions"].append({"adapter": key, "viewport": viewport, "cases": session["cases"],
                                           "secs": round(session["secs"], 1)})
                size = tuple(book.manifest["viewports"][viewport])
                for case in chunk:
                    record["cases"].append(checks.file_case(case, viewport, size, session["results"][case["id"]], out))
    return record


def pins(cfg, root: Path) -> dict:
    def git(*a: str) -> str:
        return subprocess.run(["git", "-C", str(root), *a], capture_output=True, text=True).stdout.strip()

    return {"commit": git("rev-parse", "HEAD"), "branch": git("branch", "--show-current"),
            "dirty": bool(git("status", "--porcelain", "--", "godot", "tools/content_review", "tools/modernuo/patches")),
            "client_version": cfg.client_version, "shard": f"{cfg.shard_host}:{cfg.shard_port}",
            "when": dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%MZ"),
            "automated": "capture, bounds, art, viewport and placement checks", "reviewed": "verdicts in reviews.json are a reviewer's"}


def cmd_capture(book: Book, args, single: bool) -> int:
    from guo.config import load_config

    cfg = load_config(book.root)
    if single:
        wanted = [book.cases[i] for i in args.id if i in book.cases]
        missing = [i for i in args.id if i not in book.cases]
        if missing:
            rows = {r["id"]: r for r in book.rows()}
            for i in missing:
                why = rows[i].get("why", "no fixture") if i in rows else "no such entry (run.py list)"
                print(f"FAIL {i}: no capture: {why}")
            return 1
    else:
        wanted = [c for c in book.cases.values() if (not args.kind or c["kind"] in args.kind)
                  and (not args.only or any(re.search(p, c["id"]) for p in args.only))
                  and (args.auto or not c.get("auto"))]
    viewports = args.viewport or ["desktop"]
    out = Path(args.out).resolve() if args.out else (cfg.build_dir or book.root / "build") / "content_review" / "latest"
    out.mkdir(parents=True, exist_ok=True)
    work = out / "_session"
    started = time.monotonic()
    record = capture(cfg, book, wanted, viewports, args.account, out, work, args.fixture)
    record["pins"] = pins(cfg, book.root)
    record["secs"] = round(time.monotonic() - started, 1)
    previous = load_json(out / "results.json", {"cases": []}) if args.merge else {"cases": []}
    seen = {(c["id"], c["viewport"]) for c in record["cases"]}
    record["cases"] += [c for c in previous["cases"] if (c["id"], c["viewport"]) not in seen]
    record["sessions"] = previous.get("sessions", []) + record["sessions"] if args.merge else record["sessions"]
    (out / "results.json").write_text(json.dumps(record, indent=1), encoding="utf-8")
    if not args.keep:
        for junk in work.rglob("guo_*.png"):
            junk.unlink()
        for junk in work.rglob("probe_*/*.png"):
            junk.unlink()
    gallery.write(book, record, out)
    failed = 0
    for c in record["cases"]:
        if (c["id"], c["viewport"]) not in seen:
            continue
        bad = [k["name"] for k in c["checks"] if not k["ok"]]
        state = "BLOCKED" if c["status"] == "blocked" else ("FAIL" if bad else "ok")
        case = book.cases.get(c["id"], {})
        cleanup_confirmed = not mutates(case) or any(line.startswith("sweep: ok ") for line in c["log"])
        expect = case.get("expect") if cleanup_confirmed else None
        if expect:  # a case kept to prove the checks catch a broken input
            state = "ok" if state.lower() == expect else f"FAIL (expected {expect}, got {state.lower()})"
            c["expected"] = expect
        failed += state != "ok"
        if single or state != "ok":
            print(f"{state:<8}{c['id']} [{c['viewport']}] {c.get('shot') or c.get('reason')}" + (f"  failed: {', '.join(bad)}" if bad else ""))
    print(f"{len(seen)} case(s), {failed} not ok, {record['secs']} s; gallery: {out / 'REVIEW.html'}")
    return 1 if failed else 0


def cmd_gallery(book: Book, args) -> int:
    out = Path(args.out).resolve()
    record = load_json(out / "results.json", None)
    if record is None:
        print(f"no results.json in {out}", file=sys.stderr)
        return 2
    gallery.write(book, record, out)
    print(out / "REVIEW.html")
    return 0


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("--root", type=Path, help="the checkout (default: this one)")
    p.add_argument("--upstream", type=Path, help="the folder holding ClassicUO (default: UO_UPSTREAM_DIR, else sources/)")
    sub = p.add_subparsers(dest="cmd", required=True)
    c = sub.add_parser("check", help="reconcile the inventory with the manifest and the reviews")
    c.add_argument("--changed", metavar="REF", help="only entries whose files differ from this git ref")
    c.add_argument("--report", action="store_true", help="print the table and exit 0")
    c.add_argument("--verbose", action="store_true")
    c = sub.add_parser("list")
    c.add_argument("--kind", action="append", choices=KINDS)
    c.add_argument("--status", action="append")
    c = sub.add_parser("approve", help="record a reviewer's verdict against the entry's current source hash")
    c.add_argument("id", nargs="+")
    c.add_argument("--verdict", required=True, choices=VERDICTS)
    c.add_argument("--by", required=True)
    c.add_argument("--note", required=True)
    c.add_argument("--evidence", help="run folder or picture the verdict was made from")
    for name in ("case", "batch"):
        c = sub.add_parser(name)
        if name == "case":
            c.add_argument("id", nargs="+")
        else:
            c.add_argument("--kind", action="append", choices=KINDS)
            c.add_argument("--only", action="append", metavar="REGEX", help="case ids to run")
            c.add_argument("--auto", action="store_true", help="include the cases generated from the shard patches")
        c.add_argument("--account", required=True, help="the shard account this run plays (lease one; never the owner's)")
        c.add_argument("--fixture", metavar="NAME", help="name of the disposable review shard for mutation cases")
        c.add_argument("--viewport", action="append")
        c.add_argument("--out", help="result folder (default: <build>/content_review/latest)")
        c.add_argument("--merge", action="store_true", help="add to the results already in --out")
        c.add_argument("--keep", action="store_true", help="keep the raw session frames")
    c = sub.add_parser("gallery", help="rebuild REVIEW.html from a result folder")
    c.add_argument("--out", required=True)
    args = p.parse_args(argv)
    root = (args.root or HERE.parent.parent).resolve()
    upstream = args.upstream
    if upstream is None:
        try:
            from guo.config import load_config

            upstream = load_config(root).sources
        except Exception:
            upstream = root / "sources"
    book = Book(root, upstream if upstream and (upstream / "ClassicUO").is_dir() else None)
    if args.cmd == "check":
        return cmd_check(book, args)
    if args.cmd == "list":
        return cmd_list(book, args)
    if args.cmd == "approve":
        return cmd_approve(book, args)
    if args.cmd == "gallery":
        return cmd_gallery(book, args)
    return cmd_capture(book, args, single=args.cmd == "case")


if __name__ == "__main__":
    raise SystemExit(main())
