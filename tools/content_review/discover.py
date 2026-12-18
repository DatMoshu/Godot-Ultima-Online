"""Find every GUO-only surface and content type in the checkout, without a client.

Three sources, each a rule a new file trips by itself:

* client gumps: files under ``src/Game/UI`` that upstream ClassicUO does not have,
  Modern views, and Gump subclasses outside the ported folder;
* client Godot UI: files outside the ported controls that hold a Godot control class or use the UoTheme kit;
* shard content: classes the ModernUO patches add (gumps, creatures, items, addons, multis).

The result is an inventory of ``Found`` records. ``run.py check`` reconciles it with
``manifest.json`` and ``reviews.json``.
"""

from __future__ import annotations

import hashlib
import re
from dataclasses import dataclass, field
from pathlib import Path

CLIENT = "godot/GUO/src"
UI_PORTED = "godot/GUO/src/Game/UI"
UPSTREAM_UI = "ClassicUO/src/ClassicUO.Client/Game/UI"
PATCHES = "tools/modernuo/patches"

_GUMP_BASE = re.compile(r"class\s+(\w+)\s*:\s*(Gump|AnchorableGump|ResizableGump|TextContainerGump|ModernGump)\b")
_GODOT_UI = re.compile(
    r"class\s+\w+\s*:\s*(CanvasLayer|Window|HBoxContainer|VBoxContainer|ScrollContainer|PanelContainer|Control)\b"
    r"|\bUoTheme\.(Frame|Theme|Button|Font|PixelScale|Plate|Stone|Parchment|Label|Ready)\b")
_PATCH_CLASS = re.compile(
    r"^\+\s*(?:public|internal|private|protected)?\s*(?:sealed |abstract |partial |static )*class\s+(\w+)(?:<[^>]*>)?\s*:\s*([\w<>.]+)")
_ABSTRACT = re.compile(r"^\+\s*(?:public|internal|private|protected)?\s*(?:sealed |partial |static )*abstract\b")

# Which review kind a shard class is, by the base it names. Unlisted bases are data, not content.
_GUMP_BASES = re.compile(r"Gump")
_MOBILE_BASES = re.compile(
    r"^(BaseCreature|BaseMount|BaseVendor|BaseQuester|BaseHealer|BaseGuard|BaseEscortable|Mobile|EtherealMount"
    r"|Base\w*(Creature|Townsman|Caster|Vampire|Chameleon)\w*)$")
_MULTI_BASES = re.compile(r"^(BaseMulti|BaseBoat|BaseHouse|BaseAddon)$")
_ITEM_BASES = re.compile(
    r"^(Item|Bag|BaseContainer|BaseAddonDeed|Base\w*(Deed|Rare|Stone|Tool|Armor|Weapon|Chest|Reagent|Altar|Clothing|Jewel)\w*"
    r"|Dfi\w*(Rare|Deed|Stone)|Runic\w+|\w*Spellbook|\w*Deed|\w*Torch|\w*Stone|Bow|SkillBall|PokerMachine"
    r"|BombermanObstacle)$")

# Probes, tests and the automation overlay are tools, not something a player opens.
_NOT_SURFACES = re.compile(r"(Probe|Proof|Shot|Tests?)(\.\w+)?\.cs$|/Automation/|/Tests/")
_EDITOR = re.compile(r"/Editor/|/addons/")
_LABS = re.compile(r"/Labs/")


@dataclass
class Found:
    id: str
    kind: str  # gump | static | multi | mobile | land | effect
    scope: str  # player | labs | editor
    origin: str  # client | shard
    name: str
    sources: list[str] = field(default_factory=list)
    base: str = ""
    constructible: bool = False
    opened_by: str = ""  # shard gumps: the class that sends it
    fingerprint: str = ""


def _sha(parts: list[bytes]) -> str:
    h = hashlib.sha256()
    for part in parts:
        h.update(part)
        h.update(b"\0")
    return h.hexdigest()[:16]


def file_fingerprint(root: Path, sources: list[str]) -> str:
    """One hash over the files an entry is made of; a missing file changes it."""
    parts = []
    for rel in sorted(sources):
        path = root / rel
        parts.append(rel.encode())
        parts.append(path.read_bytes().replace(b"\r\n", b"\n") if path.is_file() else b"<missing>")
    return _sha(parts)


def _scope(rel: str) -> str:
    if _EDITOR.search(rel):
        return "editor"
    return "labs" if _LABS.search(rel) else "player"


def client_surfaces(root: Path, upstream: Path | None) -> list[Found]:
    found: dict[str, Found] = {}
    upstream_ui = upstream / UPSTREAM_UI if upstream else None
    for path in sorted((root / CLIENT).rglob("*.cs")):
        rel = path.relative_to(root).as_posix()
        if _NOT_SURFACES.search(rel):
            continue
        text = path.read_text(encoding="utf-8", errors="replace")
        ported = rel.startswith(UI_PORTED + "/")
        guo_only = True
        if ported and upstream_ui is not None:
            guo_only = not (upstream_ui / path.relative_to(root / UI_PORTED)).is_file()
        names = []
        if guo_only or not ported:
            names += [m.group(1) for m in _GUMP_BASE.finditer(text)]
        if not ported and not names and _GODOT_UI.search(text) and path.stem != "UoTheme":
            names = [path.stem]  # drawn with Godot controls or the UoTheme kit: named by its file
        if ported and guo_only and not names and "/Gumps/" in rel:
            names = [path.stem]  # a GUO-only helper in the gumps folder: a partial, a search box
        for name in names:
            entry = found.setdefault(name, Found(f"gump.client.{name}", "gump", _scope(rel), "client", name))
            if rel not in entry.sources:
                entry.sources.append(rel)
    for entry in found.values():
        entry.fingerprint = file_fingerprint(root, entry.sources)
    return list(found.values())


def ported_changes(root: Path, upstream: Path | None) -> list[Found]:
    """Ported gumps that carry a marked GUO deviation: stock windows GUO may have changed the look of."""
    found = []
    if upstream is None:
        return found
    for path in sorted((root / UI_PORTED / "Gumps").rglob("*.cs")):
        if not (upstream / UPSTREAM_UI / "Gumps" / path.relative_to(root / UI_PORTED / "Gumps")).is_file():
            continue
        text = path.read_text(encoding="utf-8", errors="replace")
        marks = text.count("PORT DEVIATION")
        if marks:
            rel = path.relative_to(root).as_posix()
            found.append(Found(f"gump.ported.{path.stem}", "gump", "player", "ported", path.stem, [rel], f"{marks} deviations",
                               fingerprint=file_fingerprint(root, [rel])))
    return found


def editor_surfaces(root: Path) -> list[Found]:
    """The editor add-on's panels: tracked, counted apart, never part of the player-facing audit."""
    found = []
    addon = root / "godot/GUO/addons"
    for path in sorted(addon.rglob("*.cs")) if addon.is_dir() else []:
        rel = path.relative_to(root).as_posix()
        if _NOT_SURFACES.search(rel):
            continue
        if _GODOT_UI.search(path.read_text(encoding="utf-8", errors="replace")):
            found.append(Found(f"gump.editor.{path.stem}", "gump", "editor", "editor", path.stem, [rel],
                               fingerprint=file_fingerprint(root, [rel])))
    unique = {f.id: f for f in found}
    return list(unique.values())


def shard_kind(base: str) -> str | None:
    if _GUMP_BASES.search(base):
        return "gump"
    if _MOBILE_BASES.match(base):
        return "mobile"
    if _MULTI_BASES.match(base):
        return "multi"
    if _ITEM_BASES.match(base):
        return "static"
    return None


def shard_content(root: Path) -> list[Found]:
    """Classes the patches add. A class's hash is its own added lines, so an edit to it re-opens its review."""
    found: list[Found] = []
    bases: dict[str, str] = {}
    senders: dict[str, str] = {}
    blocks: list[tuple[Found | None, str, list[str], bool]] = []
    for patch in sorted((root / PATCHES).glob("*.patch")):
        file = ""
        current: Found | None = None
        current_name = ""
        body: list[str] = []
        abstract = False

        def close() -> None:
            if current_name:
                blocks.append((current, current_name, body.copy(), abstract))

        for line in patch.read_text(encoding="utf-8", errors="replace").splitlines():
            if line.startswith("+++ b/"):
                close()
                file, current, current_name, body = line[6:], None, "", []
                continue
            m = _PATCH_CLASS.match(line)
            if m:
                close()
                current_name, base = m.group(1), m.group(2).split("<")[0]
                bases[current_name] = base
                abstract = bool(_ABSTRACT.match(line))
                body = [line]
                current = Found("", "", "player", "shard", current_name, [f"{PATCHES}/{patch.name}#{file}"], base)
                continue
            if current_name and line.startswith("+"):
                body.append(line)
        close()

    def root_kind(name: str, depth: int = 0) -> str | None:
        base = bases.get(name)
        if base is None or depth > 6:
            return None
        return shard_kind(base) or root_kind(base, depth + 1)

    sends = re.compile(r"(?:new\s+(\w+Gump)\s*\(|(\w+Gump)\.DisplayTo\s*\()")
    for entry, name, body, abstract in blocks:
        text = "\n".join(body)
        for m in sends.finditer(text):
            gump = m.group(1) or m.group(2)
            if gump != name and gump in bases:
                senders.setdefault(gump, name)
        kind = root_kind(name)
        if entry is None or kind is None or abstract:
            continue
        entry.kind = kind
        entry.id = f"{kind}.shard.{name}"
        entry.fingerprint = _sha([text.encode()])
        ctor = re.search(r"\[Constructible[^\]]*\]\s*\n\+\s*public\s+" + re.escape(name) + r"\s*\(([^)]*)\)", text)
        if ctor is not None:
            params = [p for p in ctor.group(1).split(",") if p.strip()]
            entry.constructible = all("=" in p for p in params)
        found.append(entry)
    for entry in found:
        if entry.kind == "gump":
            entry.opened_by = senders.get(entry.name, "")
    by_name = {e.name: e for e in found}
    for entry in found:
        # A gump opened by another gump is reached through whatever opens that one.
        seen = set()
        while entry.kind == "gump" and entry.opened_by in by_name and by_name[entry.opened_by].kind == "gump":
            if entry.opened_by in seen:
                break
            seen.add(entry.opened_by)
            entry.opened_by = by_name[entry.opened_by].opened_by or entry.opened_by
            if entry.opened_by in seen:
                break
    return found


def inventory(root: Path, upstream: Path | None) -> list[Found]:
    return sorted(client_surfaces(root, upstream) + ported_changes(root, upstream) + editor_surfaces(root) + shard_content(root),
                  key=lambda f: f.id)
