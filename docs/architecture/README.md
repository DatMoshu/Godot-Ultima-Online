# Architecture Decision Records

Binding decisions. Template: `.claude/docs/templates/architecture-decision-record.md`.

**Numbers are assigned before an ADR is written, here, so parallel branches
do not collide.** Take the next free number and add its line in the same
commit as the ADR; if a number is already listed for another branch's work,
it is taken even if its file has not landed yet.

| # | Title | Branch / status |
|---|---|---|
| 0001 | Render presenter seam | main |
| 0002 | Batcher on Godot canvas | main |
| 0003 | Blend states by hand | main |
| 0004 | World mesh on canvas meshes | main |
| 0005 | Audio on Godot streams | main |
| 0006 | GameController as a Godot node | main |
| 0007 | Sorted world in batched meshes | proposed; B2 measured 2026-09-27, recommend reject |
| 0008 | Web | work/android |
| 0009 | Second display | work/dual-screen |
| 0010 | Editor addon shape | work/editor |
| 0011 | World project overlay | work/editor |
| 0012 | Live editing transport | work/editor |
| 0013 | Asset overlay | retired: written as 0020 |
| 0014 | Shard world objects and backends | work/editor-p6 (accepted) |
| 0015 | Editor world view | work/editor |
| 0016 | Canvas background | work/background |
| 0017 | Android (was 0007 in UO_Port) | work/ui |
| 0018 | Steam Deck target | work/steamdeck (accepted 2026-09-27) |
| 0019 | Asset Store | work/codex-store |
| 0020 | Asset overlay (editor phase 5) | work/editor-p5 |
| 0021 | Client data sources | work/editor-datasources (accepted 2026-09-27) |
| 0022 | Authoring UO data files | work/editor-uodata |
| 0023 | Post-processing and shader framework | work/render-postfx |
| 0024 | Modern gumps (Godot views of client gumps for touch) | work/ui-fullheight (proposed) |
| 0025 | The gamepad on by default; the input mode follows the last input | work/pad-default-guo2 |
| 0026 | Federated catalogues | main |
| 0027 | World render modes | main |
| 0028 | Editor AI hub | main |
| 0029 | Art pipeline: Pixelorama | main |
| 0030 | World generation in the editor | main |
| 0031 | Multi editor | main |
| 0032 | Client profiles and workspace | main |
| 0033 | SpriteMotion fit lab in a native editor host | main |
| 0034 | Extracted art sets (atlas pages of the user's own install) | work/art-ax0 |
| 0035 | The admin channel: token, access levels, audit log | work/AD0 (proposed) |
| 0036 | Recorded audio packs | main |
| 0037 | Water render modes | work/water-20261018 (proposed) |
| 0038 | Packet mods and the mod ABI | work/modding-mod02-20261018 (proposed) |
| 0039 | [Realtime Lights, a tile-grid light field for the 2D world](ADR-0039-realtime-lights.md) | Drawing path retired 2026-11-14 (owner decision); shared light core kept for ADR-0048. Was Proposed, 2026-10-19 |
| 0040 | One Input page for keyboard and mouse, controller and touch | work/input-05-20261018 (proposed) |
| 0042 | [UO+ ambient biome particles](ADR-0042-ambient-particles.md) | Proposed for owner review, 2026-10-20; merging remains an owner decision |
| 0043 | [ordered RenderingDevice world prototype](ADR-0043-ordered-rendering-device-lab.md) | owner-authorized L4 experiment, off by default (2026-10-23 document status) |
| 0044 | Depth World: the world drawn with ClassicUO's depth rules on RenderingDevice | docs/adr-0044-cuo-depth-world-20261026 (accepted 2026-10-26) |
| 0045 | [Bounded local overview and whole-facet zoom](ADR-0045-wide-zoom-overview.md) | Accepted by Moshu, 2026-10-27 (document status) |
| 0046 | [Map paging in Labs: stable page facets, bounded residency](ADR-0046-map-paging-lab.md) | Proposed; L4 Labs experiment, off by default |
| 0047 | Bounded item-art capacity with explicit content profiles | work/art-capacity-20261028 (proposed; offline contract only) |
| 0048 | Lighting speed mode with a native surface buffer | work/guo-lighting-next-20261031 (opt-in; qualification ongoing) |
| 0049 | Physical structure and native receivers for enhanced lighting | work/guo-lighting-next-20261031 (Britain implementation authorized 2026-10-31) |
| 0050 | Legacy Comfy generation export containment | work/release-review-20261112 (release qualification; validation pending) |
| 0051 | Retire legacy runtime voice synthesis | work/release-review-20261112 (release qualification; validation pending) |
| 0052 | [Property-backed source objects for native layout furnishings](ADR-0052-source-object-furnishings.md) | Accepted by the owner, 2026-11-23 (tools layer) |
| 0053 | [Read both window spellings on Project Zomboid wall edges](ADR-0053-zomboid-window-edge-vocabulary.md) | Accepted for local implementation, 2026-11-15 (tool correction) |
| 0054 | [Detect shard map data layouts from the files themselves](ADR-0054-shard-map-data-detection.md) | Proposed, 2026-11-21 (tasks 2393, 2394) |
| 0055 | [Bounded neighboring-cell reads for authored PZ buildings](ADR-0055-bounded-source-cell-windows.md) | Accepted by the owner, 2026-11-23 (tools layer) |
| 0056 | [Native MUL animation frame decoder](ADR-0056-native-mul-animation-decoder.md) | Rejected by the owner, 2026-11-24 (not adopted) |
| 0057 | [Boat presentation seam (BoatMovingManager port deviation)](ADR-0057-boat-presentation-seam.md) | Proposed, 2026-12-06 |
| 0059 | [External art browser in the GUO editor](ADR-0059-external-art-browser.md) | Proposed, 2026-12-10 |
| 0060 | [Opt-in walking on UOHD shards](ADR-0060-uohd-walking.md) | Proposed |
| 0061 | [In-game feedback reports](ADR-0061-feedback-reports.md) | Accepted |
| 0062 | [UOHD world geometry in the Godot client](ADR-0062-uohd-world.md) | Experimental L1, accepted 2026-12-25: off by default |
| 0063 | [Interface size follows Windows](ADR-0063-interface-size.md) | Accepted |
| 0064 | [Desktop layout follows the drawable area](ADR-0064-desktop-client-area.md) | Proposed L0 correction |

Next free: 0065 (0058 is terrain paint, on the shared work-in-progress branch).
