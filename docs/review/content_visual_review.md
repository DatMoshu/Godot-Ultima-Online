# Content visual review: the standard

Everything GUO adds that a player sees should look like it came with Ultima
Online. This page says what a reviewer checks and what counts as proof. The
tool that captures and tracks it is
[tools/content_review](../../tools/content_review/README.md); the look of GUO's
own Godot UI is in [uo_godot_style.md](../ui/uo_godot_style.md).

A review is a person or an agent looking at a capture beside stock comparisons
and writing down a verdict. The automated checks help and can fail a case.
They cannot pass a look.

Captures that create shard content use a
[disposable review shard](../../tools/content_review/README.md#disposable-shard-for-mutation-cases).
For those cases, the result includes the fixture server's cleanup acknowledgement.
A case with refused or unconfirmed cleanup is blocked even if it produced a picture.

## Scope

In scope: GUO-only gumps and overlays, ported gumps GUO visibly changed, shard
gumps and content the ModernUO patches add, new item and static art, land
textures, multis, creature and equipment animation, and authored effects.
Stock client and stock ModernUO content is comparison material. Editor panels
are inventoried and counted apart.

## Assets and rights

1. Prefer art ids already in the player's own install. Name the ids.
2. New art is an original repaint or kitbash from authorized project inputs.
   Record the source components and who may use them.
3. Never package extracted client data, recreate a specific existing game's
   asset, or publish a private reference capture. Evidence stays local.
4. A wholly original asset needs a named reviewer and at least three in-game
   analogues, or a sentence saying why fewer exist.

## What a capture must hold

| | |
|---|---|
| Scene | The real client, in the world, at the size a player sees it |
| Pins | Source commit, client data version, viewport, profile (scratch), account |
| 1x crop | The surface cut out at one art pixel per screen pixel |
| References | The closest stock surfaces or art ids, captured the same way |
| Sizes | Desktop, plus Steam Deck (1280x800) and small (1024x600) for anything a player opens there |
| States | Each state that changes the layout: sections, pages, empty and full lists, on and off |

## Gumps and overlays

Compare with the nearest stock gump and answer each:

- **Frame.** Is it a client frame (stone, parchment, dark stone, a stock
  background), tiled not stretched? A bare black rectangle is not a frame.
- **Controls.** Buttons, check boxes, sliders and scroll bars are client art
  in their stock states.
- **Type.** The client's font, whole-pixel sizes, readable against its ground.
  Read the words in the capture: no clipped, overlapping or cut-off text.
- **Pixels.** Nearest-neighbour, whole-number scale, no smoothing, no rounded
  corners, soft shadows or gradients.
- **Palette.** Stone, parchment and ink; colour only for state.
- **Layout.** Inside the screen at every size, clear of the top bar, nothing
  outside its frame, spacing consistent with stock gumps.
- **Words.** Short, sentence case, the client's own terms.

## Static and item art, multis

Show the object on contrasting ground, beside the character and comparable
stock objects, and in each rotation or placement variant.

- Native anchor and alignment to the tile; bounds; clean alpha edge.
- Projection and height match stock objects of the same kind.
- Light from the stock direction; shadow where stock has one; material and
  texture grain at stock pixel scale.
- Hue applies the way it does to stock art.
- Footprint, depth sorting and occlusion with a character walking around it.

## Land and terrain

Show a repeated patch, same-type and mixed borders, slopes and corners, and
shore or water transitions where they apply, at native zoom.

- No seams in the repeat; neighbours blend as stock transitions do.
- Atlas sampling is clean (no bleeding from the next tile).
- `land:X,Y` records graphic, height, texmap and UVs for the tile in question.

## Mobiles, equipment and animation

Show the body beside stock analogues and the character. Capture the facings
and actions the body provides (idle, walk, run, attack, death) as a contact
sheet, and a short sequence when a still hides a timing problem.

- Frame order and timing; no missing frames.
- Foot contact and anchor steady across frames; scale against a human.
- Silhouette readable at 1x; palette and value range in the stock band.
- Mounting, equipment layers and hue; shadow; sorting against other bodies.

## Effects

Show the effect in a representative place, at its start, peak and end.

- Reads clearly against light and dark ground; does not hide what matters.
- Not clipped by the view or by tiles; ends when it should.
- Cost stated when it is not trivial.

## Verdicts

| Verdict | Means |
|---|---|
| `pass` | Meets this page, compared with the named references |
| `issue` | Does not; the note says what, where in the capture, and the fix |
| `reference` | Stock or unchanged; kept as comparison material |

Record it with `content_review approve`. The verdict is tied to the entry's
source hash: change the source and the entry is `stale` until a new capture
is reviewed. Approving an intended change is how the baseline moves.

An entry that was never captured cannot be `pass`. Count it as not captured
and say why.
