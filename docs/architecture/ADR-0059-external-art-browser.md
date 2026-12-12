# ADR-0059: External art browser in the GUO editor

## Status

Proposed, 2026-12-10. Layer L3 (editor package, `#if TOOLS`, never in an export). Decision by the owner before any
code. The database schema was agreed with the UO-Maps art database work on 2026-12-10 (below).

## Problem and scope

Authors want to find art made outside the UO client (their own, a team's, or community art under an open licence),
see who made it and under what licence, and use it in their world in one or two clicks. Today they unpack PNGs by
hand into a pack folder and keep credits themselves, if at all.

In scope: an editor tab that browses an art database (search; filters by origin, licence, artist, type, tags) and
pulls an item into a local content pack that the editor mounts at once. Out of scope: shipping any art collection,
hosting a database, writing into the client data, and anything in the exported client.

## Decision

1. **No art collection ships.** GUO ships only a small example database with three to six example items, so the tab
   shows something on first open. Every example item is original to GUO or clearly free to redistribute, with its
   licence and creator recorded in `docs/upstream/` like other shipped media. No EA art and no art derived from the
   client data, in the example or anywhere in the repository.
2. **The tab says so.** On first open, and whenever the example is the active source, the tab states that this is an
   example, that players source their own art, and how to point the browser at their own database (one Editor
   Setting).
3. **Pull is a pack, not a new write path.** A pulled item becomes a typed component of a local content pack in the
   existing Store format (ADR-0019, `docs/data_formats.md` section 12: static, land, gump, animation, hd-art and the
   other component kinds), written by the existing Store pack writer and mounted through the content lock, so the
   Art, Gumps and World tabs see it immediately. Nothing writes into the client install.
4. **Credit travels with the art.** The pack manifest carries `licence` and `author` as today; each pulled component
   also gets a credit record: origin, artist, licence (SPDX id or the database's licence text id), source item id,
   database revision.
5. **Not-publishable flag.** An item whose licence forbids redistribution can be pulled for local use, but its pack is
   marked `publishable: false` and the Store publish path refuses that pack, naming the item and licence.
6. **Read-only database client.** The editor reads the database; it never edits it. Until the owner picks otherwise,
   the source is a local file the user points the Editor Setting at (see open question 1).
7. **AiFeatures does not apply** unless a later slice adds an AI feature to the tab; if it does, that feature uses the
   `AiFeatures` gate.
8. **Readiness.** The tab stays on its branch until search, pull, use-in-World, remove, the example state and the
   own-database state all pass an editor smoke check (`docs/review/contract.md`).

## Minimum fields needed from the database schema

Per item: stable id, title, type (maps to a Store component kind), image file(s) and their pixel size, origin,
artist, licence id, redistributable yes/no, tags, revision. Per database: name, revision, schema version.

Agreed 2026-12-10 with the UO-Maps external art database (`uo-maps-external-art`, schema_version 1, its
`docs/data_formats.md`): `items.id`, `items.title`, `items.kind` (land, static, gump, animation, hd-art, multi, map,
other), image path with `blobs.width`/`height`, `items.origin`, `artists.name`, `licences.id` (family mapped to SPDX),
`items.ship_allowed` as redistributable, `items.tags`; item revision is the database `revision`. Rows indexing retail
art carry `ship_allowed = 0`: the browser may show and pull them for local use only (never publishable), and the
example database never contains them. GUO's example is 3 to 6 CC0 community rows in that schema.

## Slices after acceptance

(a) read-only database client and its `data_formats.md` section; (b) the example database with provenance;
(c) the tab: list, search, filters, detail with licence and artist, the example text; (d) pull into a local pack
with credit records and immediate mount; (e) editor smoke check and a wiki page.

## Open questions for the owner

1. How do players get a real database: a local file they point the editor at, or a hosted read-only service?
2. Who makes the example items: new original pixel art made for it, or existing CC0 items?

## Consequences

The Store pack format gains a per-component credit record and a `publishable` flag (both additive; older packs read
as publishable with no credits). No change to the client, the exported game or ported code.
