# 3D view

**Experimental, and off until you turn it on.** The 3D view draws the same world with a camera you can turn. Walls,
roofs and floors stand up as solid shapes made from your own Ultima Online art. The shard, your character and the
rules don't change, and other players can't tell which view you use.

## Turn it on

1. Open **Options > 3D view**.
2. Pick a **View** and click **Apply**. There is nothing to download and no restart.

| View | What you see |
|---|---|
| **Original** | The normal game. This is the default |
| **Classic** | UO's own angle, but you can turn it |
| **Isometric** | A lower, flatter angle |
| **Perspective** | A camera behind your character that you can turn and tilt |

The world appears at once. Shapes for new buildings are made in the background as you get near them, so a wall can be
a flat picture for a moment. Choose **Original** to go back, which also frees the memory the 3D view used.

The page has a few switches. They matter only while a 3D view is on.

| Switch | Starts | What it does |
|---|---|---|
| **Walls and roofs in 3D** | On | Solid buildings, floors and stairs. Off draws them as flat pictures |
| **Light and shadow in 3D** | On | Night, lamps and shadows. Off draws everything fully lit |
| **Smooth art** | Off | Blends UO's pixels for a softer look. A view takes longer to open with it on |
| **Turn the view with my character** | Off | Swings the camera round when you turn |
| **Arrow keys steer the player** | On | In Perspective, or when the view turns with you: left and right turn, up walks forward |

## The camera

| Do this | To |
|---|---|
| Alt + mouse wheel | Turn the camera |
| Alt + Shift + mouse wheel | Tilt it (Perspective) |
| Ctrl + mouse wheel | Zoom, as always |
| Alt + Home | Go back to the usual angle |
| **Camera** button in the options | Open a pad with a compass, the three views and the same controls |
| Click the lit view on that pad | Flip to the original view. Click it again to come back |

Clear **Arrow keys steer the player** if you'd rather walk by screen direction in every view.

## Scenery models

Without extra files, GUO works out the shape of buildings from your UO art. A **model pack** replaces that with models
people made by hand: furniture, whole ships, stairs and roofs look right from every side. The pack holds shapes only.
GUO paints them with the art from your own UO files, so it is small and holds none of UO's pictures.

1. Get a pack. There is no public one yet. When there is, the page gets a **Get models** button.
2. Open **Options > 3D view > Downloaded models**, click **Install** and pick the file.

The page names the pack, its size, who made the models and their licence. Clear **Use downloaded models** to compare,
or click **Remove** to delete the installed copy. GUO never downloads anything by itself.

Some objects keep their old shape: things that move, such as flames and water, and anything your UO files draw at
another size than the pack expects. The far side of an object is a guess, because UO painted only the near one.

## Characters, creatures and equipment

1. Open **GUO Settings > Client**. Enable **Foo's 3D** and choose **Perspective**.
2. Choose **Import 3D ZIP** and select a compatible character pack. You can also
   enter a direct HTTPS ZIP address and choose Download. GUO checks the files
   before it activates the pack. There is no bundled or default download.
3. Click **Apply**. In game, keep **Options > 3D view > Characters in 3D** on.
   A missing body, action or piece of equipment can make a character use sprites.

Use **Remove characters** to return to loose models or sprites. The scenery
pack and your UO files stay in place. A custom `UOHD_MODELS_DIRECTORY` takes
priority. Clear that override before importing a managed pack.

## What is different from the original view

- People and animals without compatible models, trees and small things use flat pictures. Buildings, stairs, tables and shop
  counters are solid.
- Turn the view and a ship or a bed comes apart, unless you installed downloaded models (below). UO never painted their far side. Sloping supports, such as those on
  Trinsic's wall, look like thin spikes from behind.
- There is no circle of transparency and no aura under people's feet. Things under the mouse are highlighted, but the
  ground isn't.
- Glass, energy fields and other things you can partly see through are solid.
- GUO's water styles, lighting modes, HD art packs, drifting leaves and fog apply to the original view only.

Choose **Original** when you need one of these.

Everything else works as you know it: names with Ctrl+Shift, looting, targeting, placing a house, and the brightness of
night, lamps and dungeons. Rain, snow, the drag-select box and a ghost's grey world look the same too.

## Which computers

The 3D view is offered on Windows. It is not offered on Linux, macOS, Steam Deck, Android or the web client until it
has been tested there. It costs more than the original view. If it feels slow, zoom in, pick **Classic** or
**Isometric** instead of **Perspective**, or turn off **Light and shadow in 3D**.

## Something looks wrong

| You see | Try this |
|---|---|
| No **3D view** page in Options | It is not offered on this kind of device yet |
| Walls are flat pictures that turn with the camera | Turn on **Walls and roofs in 3D**. If it is on, wait a moment |
| A wall end sticks out of a roof, or an arch looks thin | A known limit of shapes made from flat art. Tell us where |
| Everything is slow | Choose **Original**, and tell us your graphics card |
| "The installed models cannot be used" | The file is damaged or made for another GUO version. Install it again |
| One object looks wrong with downloaded models | Tell us which one. We can set it to another shape in the pack |
| The original view comes back with a message about an error | The 3D view failed and GUO switched it off. Send a feedback report |

Report a problem with the feedback report. It adds a screenshot, the place and your GUO version.

## For testers and shard owners

- `GUO_UOHD_WORLD=1` adds the unfinished extras: 3D models for furniture and characters, a world clock with sun and
  moons, and room-by-room roof cutaways. Each needs extra files. `GUO_UOHD_WORLD=0` takes the 3D view out.
- A shard that speaks the UOHD protocol can also offer fine steps, jumping, beds and ships. Those options appear when
  you play there.
- The technical guide is [uohd_views.md](../uohd_views.md).

## Thanks

The 3D view, its camera and its roofs come from **fooladder**'s UOHD project. GUO makes the shapes from your art and
fits the view into the client. The downloaded models are by fooladder and the UltimateAssets contributors.
