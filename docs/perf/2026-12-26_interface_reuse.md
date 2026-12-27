# Showing the interface's last picture again

Layer: L0 renderer seam with marked port deviations. The picture is meant to be
unchanged. The idea is from ModernUO Client's `GameControllerUiCache`; the code is
GUO's own.

## Change

The interface is drawn into its own viewport, which Godot renders in every frame. With
`GUO_CACHE_UI_PASS` (on by default, `=0` turns it off) the interface has a batcher of its
own that keeps its canvas commands. A frame that sends nothing new leaves the viewport
switched off, and its last picture is shown again.

This first took no effect at all: 0 of 9,055 standing frames. Two things counted as a
change in every frame, because the chat line always clips:

- A pooled canvas item lost its clip and custom rect when it was taken into use, and got
  the same ones back at once.
- Items without commands were cleared in every frame. A clip's own item never holds any.

A leftover clip, custom rect or screen copy now comes off when the item is finished and
was not given it again (`UltimaBatcher2D.SettleItem`). An item that is known to be empty
is not cleared. Godot's own clear takes the clip off as well, so every clear is noted.

## What makes the interface draw again

| Change | How it is seen |
|---|---|
| Any command, order, clip, transform, material or filter | the retained stream and `LocalNativeMutations` |
| A sprite or glyph added to an atlas page, the minimap | their upload counters |
| Hue tables, clear colour, a new render target | their epochs, or the target itself |
| A viewport or a raw triangle list in the interface | always counts as changed |
| The screen saver, which may play a video | always drawn |
| A change recorded while Godot draws no frame (minimised window) | stays pending until a frame is drawn |
| A frame that failed after the interface was recorded | the next frame always draws |

The dual-screen, embedded, multimesh and batched-world modes do not use the reuse.

## Validation

- `BatcherProbe.UiReuse.cs` draws 240 random interfaces with nested clips, transforms,
  blends and rotated sprites, repeats and aborts some, leaves unchanged ones switched off
  as the client does, and compares every picture with a batcher that clears everything.
- `GUO_CACHE_UI_PASS_VERIFY=N` draws every Nth reused interface anyway, in the client, and
  compares it with the picture that was kept.

In a release export, reused interfaces were drawn again and compared: 3,639 at ten
places, 587 while running, 1,331 on a route that teleports every two seconds and 9,119 in
two scripted sessions (login, walking, the backpack, skills, the journal, the options, the
maps, a window that changes its size). None differed. Ten places also look the same with
every change of the branch on and off in the same exe: 0 of 921,600 pixels differ in each
picture.

## Measurement

Release export, 1280x720, Vulkan, a private shard, the same exe with and without the
switch, two runs each in turn. Other programs used 55 to 95% of the processor.

| Median frame ms | `GUO_CACHE_UI_PASS=0` | On | Interface reused |
|---|---:|---:|---:|
| Standing at the bank | 0.595, 0.604 | 0.481, 0.473 | 100% of frames |
| Running on the road | 0.643, 0.628 | 0.522, 0.501 | 99.9% |
| Running across a field | 0.635, 0.630 | 0.520, 0.503 | 99.9% |

About 0.12 ms, a fifth of the frame, and 2 draw calls instead of 75. Of the 37 walking
frames that drew it again, 36 had sent a new sprite to an atlas page. A busy interface,
with text that scrolls or bars that move, gains less.

## The mouse

On Windows the cursor is drawn as part of the interface, so a frame in which the mouse
moved draws the interface again. The runs above had a resting mouse. With one that moves
about 60 times a second, two runs each in turn:

| Median frame ms | `GUO_CACHE_UI_PASS=0` | On | Interface reused |
|---|---:|---:|---:|
| Standing at the bank | 0.601, 0.602 | 0.470, 0.473 | 97%, 95% of frames |
| Running across a field | 0.632, 0.629 | 0.504, 0.509 | 91%, 97% |

These runs drew 690 to 1,950 frames a second. At 60 frames a second every frame sees a
moved mouse, and nothing is reused for as long as it moves. That costs nothing extra:
with a mouse that moved in every single frame the reuse was 0% and the medians were 2.51
and 2.52 ms on against 2.60 and 2.78 ms off at the bank, 2.58 and 2.51 against 2.62 and
2.91 across the field. (4,000 posted movements a second are what makes these frames long.)

Other programs used 91 to 95% of the processor. In one of the field runs with the reuse
on, 173 frames took longer than 10 ms; its repeat had one. Such stretches hit runs with
and without the changes of the branch alike on that day. During one of them another
program was seen using up to 76% of the graphics card.
