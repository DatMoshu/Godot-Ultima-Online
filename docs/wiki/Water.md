# Water

![Water authoring in GUO](../images/guides/water-authoring.png)

Water controls and Britain docks. The left test preview is explicitly synthetic; the right view uses installed art. No shard is needed for the preview. [Capture conditions and limits](Visual-Guide.md#water-authoring).


## Defaults and controls

A new character profile without a saved default template starts with **Lighting**. The factory sets speed to 60, wave height to 60, foam to 25 and glints to 15. Ripples and wakes start on at 65, and shallow shores start on at 20. A new character inherits the saved default template when one exists. Existing profiles keep or migrate their saved choices. The base initializer is Classic for profiles without a stored style.

Type `-water` in game, or open **Options > GUO > World map and water > Water settings**. In the editor, use **World > Layers > Realtime water**. Changes apply live and save on close.

| Style | What it draws |
|---|---|
| **Classic tiles** (classic) | ClassicUO water art |
| **Realtime (UO colours)** (uo) | Moving water based on the native palette |
| **Lighting** (lighting) | Styled water with depth colour and caustics |
| **Installed pack style** (pack:style) | A named look supplied by a water pack |

**Looks** are **Calm**, **Coastal** and **Rough** (all Lighting style, with ripples and wake to match), your saved **Custom** look and **Classic**. The line beside the title says which one you are seeing. A named look leaves ripples and shallow shores switched as you had them. If it replaces your own numbers and you have no Custom look yet, they are kept as Custom.

- **Surface** controls wave speed (0 to 160), wave height and sun glints (0 to 150), wind (0 to 100), **Low motion**, ripples and wakes with their density, **Boat wake** (0 to 150) and, in Labs builds, **Boats ride the swell, harbour floor**.
- **Low motion** slows the water, tames the swell, glints, surf and ripples, and removes the flickering flecks. Classic tiles keep their original animation.
- **Boat wake** sets how strong a sailing boat's wake is, apart from the ripple density around swimmers and falling things.
- **Shore** controls surf and foam and shore waves (0 to 150).
- **Depth and sea floor** shows what the map supplies. It includes depth colour (0 to 160), caustics (0 to 150) and shallow shores with strength, depending on the style.
- **Storm (preview)** previews Lighting's storm look and is never saved.
- **Apply** saves what you see as Custom. **Undo** goes back to how the panel opened, or to your last Apply. **Reset** restores the style's defaults. **Close** saves and closes. Sliders stop at their ends, but the number shows the stored value even when it lies outside them.

A short line under a group says why its controls do nothing right now, for example when the style is Classic tiles or the ripples are off. With a gamepad, left and right step the focused slider or the style list, up and down move row by row, and the focused row is outlined.

## What it does

On stock maps, **Lighting** draws the sea as one surface: turquoise in the
shallows along the coast, deepening smoothly to open-water blue, with the art's
bright shore rim kept. The other styles keep the tiles' own colours, and night
and the seasons look as they did. A slow swell crosses the water, crests catch
the light, surf breaks where it meets the shore, and rain dimples it with small
rings (Lighting). Anything in the
water moves it: a creature or a wading character sends out rings, a boat
under way leaves a bow wave and a wake, and something that lands in the
water splashes. It changes only how
water is coloured: what is drawn, in which order, and what a click picks are
the same as with Classic tiles.

ClassicUO's own **Animated water effect** option still works with Classic
tiles. A water style replaces it while the style is on.

## Maps built for one kind of water

A custom map with a see-through sea and a seabed is built either for a water style or for Classic
tiles, and looks wrong with the other. The stage manifest selects art or shader, and GUO draws that water
while you play it. The Water list then shows one entry, marked "set by this map". Your own choice
is kept and comes back on a stock map.

## More styles from the Store

Four more styles come as Store packs:

- **Pixel water** (`guo-water-pixel`): chunky dithered water with whole-pixel
  surf and glints, like a game from the early nineties.
- **Cel water** (`guo-water-cel`): flat cartoon colour, bold bands of light,
  white surf with a dark outline, ripples drawn as rings.
- **Realistic water** (`guo-water-realistic`): smooth light, deeper colour out
  at sea, a sharp sun highlight with sparkles and soft surf. In the web build
  it is a little plainer (no fine chop or sparkles), to keep it fast.
- **UO+** (`guo-water-classicplus`): the native water art and its fine dither,
  with a quiet shimmer and small shore lap. It keeps the original colours
  instead of adding white foam or broad highlights.

Surf follows a continuous shore contour in all styles, with no surf below
high cliffs.

Install one from the Store, select a deployment that contains it in the
Store's **Configure deployment** window, restart, then pick it under
the **Water** panel. A pack style is only numbers for one of the
looks built into GUO: it carries no code. If its pack is removed, the water
goes back to Classic tiles.

## Shard water policy

A shard content descriptor can supply a default, allowed styles and a lock. The offer is reached through the opt-in [Servers tab](Servers-and-Accounts.md). Water policy has separate consent. Declining it restores your personal choice, and changing the policy invalidates previous consent. Allowed values are Classic, Realtime (UO colours), and qualified pack styles. Lighting is currently unavailable to shard policy.

## For testers

`--water-style uo` turns the style on for one run without saving it. The
scenario `client.render.water` visits the Britain docks and the Trinsic bay,
checks the draw list against ClassicUO's, and takes stills. The perf probe has
`britain-docks` and `trinsic-bay` scenes for frame time with the style off and
on. For the pack styles, `python tools/asset_store/water_packs.py --deploy DIR`
installs all four and prints what to set for the scenario
`client.render.water_pack`, which is run once per style.

`client.render.water_stage` plays a staged map built for a water style (`--var stage=<files_override.txt>`,
`facet`, `x`, `y`, `z`) with `--var style=classic` and again with a style that does not exist; both
must show one moving sea.

The pack scenario also checks a low sandy beach and holds the east docks
shore and bay cameras for motion review. Run it with `--var style=classic` for the native
comparison. The synthetic `res://src/Render/Water/WaterShoreProbe.tscn`
checks 48 synthetic coast cases: axis-aligned and diagonal shores in four
directions, mask windows at positive and negative world coordinates (including
ring-texture seams), falloff, dry-art overlaps, and the beach/cliff cutoff at
8/9 units above three water heights. It also checks Classic byte parity with
all five style models bound and verifies that setting the water bit reaches
the hue core's debug branch. These checks use
rendered pixels; run it using `godot-console --path godot/GUO
--rendering-method forward_plus res://src/Render/Water/WaterShoreProbe.tscn`
and again with `gl_compatibility`. It needs a real renderer, without `--headless`.

At source pin `6e58e2d1`, Windows Classic-mode render-data parity matched ClassicUO at two water sites. Styled water has synthetic contract coverage. A live shard policy check and frame-time measurements are pending.
