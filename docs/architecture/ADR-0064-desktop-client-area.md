# ADR-0064 — Desktop layout follows the drawable area

Proposed L0 correction, 2026-12-28.

## Context

The desktop can tile or maximise the client, delay a size request or ignore it.
Classic login assumed a 640 by 480 client at the configured scale. The world
saved logical dimensions and later requested those dimensions in pixels.
At fractional scales the final composite also filtered the bitmap text.

## Decision

Use the root viewport's measured dimensions on desktop. Reconcile the layout
on scene entry, size notification and update. Ignore empty measurements.
Request a new login size on a DPI change only when the window followed the
previous request and is still windowed.

Fit the classic painting uniformly inside the available area and centre its
controls together. Extend the existing tile into spare space unless a chosen
canvas background is visible. Keep this scale local to login. Give the small
labels a dark backing and protect the dark entry text if the field tile is
dark. Keep the original fonts and focus hues.

In the world, respect the profile's full-size choice. A full-size camera fills
the actual drawable area, including the last pixel at fractional DPI. Keep
saved window dimensions in pixels. Use nearest-neighbour sampling for the
final composite and map the pointer back through the same rectangle.

## ADR dependencies

ADR-0001, ADR-0006, ADR-0016 and ADR-0063. Touch, web, Game Mode and the
pad-first login retain their own layout. No new option or network change.

## Engine compatibility

Godot 4.7.2 .NET with the project's unstretched root viewport. The standalone
probe rules test the geometry. The headless classic login probe exercises the
actual gumps and hit tests. A rendered desktop test is needed to verify
sampling, contrast and window manager behaviour.
