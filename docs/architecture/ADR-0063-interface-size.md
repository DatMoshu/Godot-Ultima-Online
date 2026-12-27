# ADR-0063: Interface size follows Windows, with separate sizes for windows and text

Status: proposed, 27 December 2026. Layer L1 (client options), with two marked changes to ported files.

## Context

ClassicUO draws everything at `SDL_GetWindowDisplayScale(window) * ScreenScale`, so on a Windows monitor set to 150% the whole
picture, world included, is 1.5 times larger. GUO has the same line, but Godot 4.7.2 answers 1.0 on Windows. GUO therefore
ignores the Windows setting.

## Decision

### 1. Follow the Windows display scale, on by default

The project owner decided this: it matches ClassicUO, so the default for an existing player changes once. This is an
exception to "client options are off by default".

- One function, `DisplayScale`, reads a monitor's scale: DPI / 96 on Windows, `ScreenGetScale` elsewhere.
- Global setting `follow_display_scale` (default true), one switch beside Screen zoom. Off draws exactly what GUO drew before.
- Outside Windows the two readings are the same, so phones, the web and the Steam Deck do not change. Touch start-up sizing
  divides the same number out, so nothing is multiplied twice.

### 2. Saved window positions

Positions are saved in client units, which shrink when the scale grows. The profile records `layout_display_scale`, the factor
over the engine's own answer at the time of saving (old profiles: 1). On load, and when the window moves to a monitor with
another scale, each window's position is multiplied by old / new, so it stays in the same place on the screen. Snapped groups
move as one. No window is resized and nothing changes while a button is held.

### 3. Larger windows and text, off by default

- `UiScale` is the only place that decides a size. Kinds: windows, containers, bars and buttons, tooltips, text over the world.
  Each is Automatic (0) or a percentage.
- Automatic is 100% up to 1080p, 125% at 1440p and 200% at 4K, counting what the display scale already applies, so the two
  never multiply.
- It uses the existing per-window scaling (`GumpPresentation`), so drawing and clicking use the same numbers. A size the
  player gave one window wins over its kind.
- The world's zoom, the packets and the coordinates a shard sends or receives do not change. Sampling stays nearest-neighbour.

### 4. Ask once

On a screen of 1440p or more, the first desktop start asks "Larger windows and text?" with a live preview. After an answer it
never asks again. It never asks in scripted or agent runs, or on touch devices.

## Consequences

- A player on a scaled monitor sees a larger picture after updating, and can turn that off in Options.
- At 125% and 150% some pixels are wider than others. Whole steps look best.
- A later Godot that reports the Windows scale itself changes nothing with the switch on. With it off the picture would grow,
  so a check fails when the engine's answer stops being 1.0 on Windows.

## ADR Dependencies

ADR-0017 (touch scale) and ADR-0006 (input) stay as they are.

## Engine Compatibility

Godot 4.7.2 mono. `ScreenGetScale` answers 1.0 on Windows there; `ScreenGetDpi` is right.

## GDD Requirements Addressed

None; a player option requested by the project owner.
