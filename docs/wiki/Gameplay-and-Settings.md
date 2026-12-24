# Gameplay and settings

![UO+ options in GUO](../images/guides/uoplus-options.png)

1280 × 720 local UI probe: touch mode, experimental zoom, water and ambient toggles. This is a probe fixture, not a player profile recommendation. [Capture conditions and limits](Visual-Guide.md#uoplus-options).


Start with a server you are allowed to use. GUO's local ModernUO validation
does not establish support for every public shard or every server script.
The [compatibility grid](Server-Compatibility.md) records individual cases,
including failures and cases that have never run.

## First session

1. Set `UO_SHARD_HOST`, `UO_SHARD_PORT` and the client version for the shard.
   Launch through `launchers\game\play.bat` and log in normally.
2. Open the paperdoll, backpack, status, skills and journal. Verify the shard
   has sent your character/items before testing interactions.
3. Use the shard's normal movement, targeting, macros and item interactions.
   Dragging an item, equipping it, buying something and trading all need a
   server response; a local cursor or animation alone is not success.
4. Arrange gumps and save your profile. [Gump Size and Screen](Gump-Size-and-Screen.md)
   covers scaling, handles and screen transfer. [Controller](Controller.md)
   and [Mobile UI](Mobile-UI.md) cover other input methods.

The historical playtest exercises walking, gumps, targeting, equipment,
combat, shopping and trade. Its scope is described in
[the port plan](../port_plan.md) and [probes](Scripted-Runs-and-Probes.md).
This documentation audit does not rerun those gameplay cases.

## Settings families

| Area | What to adjust | Guide/source |
|---|---|---|
| Screen and camera | Full-size game area, zoom, saved scale, gump placement | [Gump controls](Gump-Size-and-Screen.md), [profile fields](Profile-Reference.md) |
| Video and presentation | Classic art or optional HD; lights, water and screen effects | [Renderer](Renderer-and-Performance.md), [Water](Water.md), [Screen Effects](Screen-Effects.md) |
| Sound | Music, sound effects, footsteps/combat music; optional regional audio/recorded NPC clips | [Content Packs](Content-Packs.md), [profile source](../../godot/GUO/src/Configuration/Profile.cs) |
| Input | Mousewheel zoom, pathfinding, controller prompts, touch macro row | [Controller](Controller.md), [Mobile UI](Mobile-UI.md) |
| Containers | Classic/large/grid containers, item scale, grid loot and placement | [Grid containers](../ui/grid_container.md), [Profile Reference](Profile-Reference.md) |
| Accessibility and text | Speech/journal settings, interface language and translation | [Localization](../localization-runtime.md), [Profile Reference](Profile-Reference.md) |
| Scripts and extensions | Macros, embedded scripts, desktop mods and assistant plugins | [Scripts and languages](Scripting-and-Languages.md), [Modding](Modding.md) |
| Server/client selection | Separate editor server and client profiles and four run slots per pair | [Servers and Accounts](Servers-and-Accounts.md), [workspace](../../tools/server_manager/README.md) |

The classic Options window and modern options surfaces share profile state.
Their layouts are documented in [Modern Options](../ui/modern/options.md).
The [Profile Reference](Profile-Reference.md) lists scalar property initializers;
the platform migrations can change the effective value. Prefer the UI to
editing JSON while a client is running.

Use **Search** in Options to find a setting by name or keyword, including
settings in GUO panels. [Options search](../ui/options_search.md) describes the index.

## Shortcuts and chat commands

| Entry | Opens or controls |
|---|---|
| **Ctrl+Shift+E** or `-postfx` | Screen effects |
| `-water` | Live Water panel |
| `-speedmode` | Experimental Enhanced lighting |
| `-relayers` | Terrain layer controls |
| `-splat` | Splat status and controls; world activation is unavailable |
| `-voice`, `-audiozones` | Voice and regional audio tools |
| `-musiczone`, `-sfxzone` | Music and sound-effect zone tools |
| `-translate` | Experimental journal translation; requires a local model service |

See [Scripts and Languages](Scripting-and-Languages.md#optional-journal-translation)
for setup and translation limits.

## Optional enhancements and their limits

In **Options → UOHD**, **Current shard** shows whether the
connected shard supports sub-tile walking. New profiles enable **Use sub-tile
walking when allowed**. Click **Apply** to change the next manual step.
Right-click to move in 16 directions at 6/22 of a tile per step, or hold
Alt for 2/22. Pathfinding uses whole tiles. In Perspective or with heading
lock on, Left and Right turn, Up moves forward and Down walks backward
while you keep facing the same way. Walking backward requires shard support.
Clear **Arrow keys steer the player in Perspective or with heading lock**
to move relative to the screen.

On a UOHD ship, choose **Take the till**, then **Raise anchor** if anchored.
Use Up for forward thrust and Down to back up without turning the ship.
If you're moving forward, Down brakes first. Release and press it again
to reverse. Use Left and Right for the rudder or hold the right mouse
button to aim. Release the controls to coast. Use **Stop** to halt
and **Release the till** to walk on deck.

When launched with `GUO_UOHD_WORLD=1`, **Options → UOHD → World view**
offers 3D classic, dimetric and perspective. Choose a view and click **Apply**.
**3D mobiles** uses the installed character, equipment and mount models.
Characters with missing models keep their sprite animations. Clear **3D mobiles**
to keep sprites for everyone while using the 3D camera. **Original** restores
the standard view. See [UOHD settings](../data_formats.md#62-experimental-uohd-world-views) for pack details.

With **3D mobiles** enabled, step onto a chair or face the side or foot of a
bed at close range to sit. On a UOHD shard, double-click the bed to lie down.
Double-click the bed or your reclining character to sit back up. Walk away
to stand. Other players see the sleeping pose after the shard confirms it.

Choose **Lock view to heading** on the camera pad to follow your turns in
any of the three UOHD views. Drag the compass to set your preferred angle.
Hold the right mouse button to move straight ahead. Press near your
character to walk or farther away to run. Drag left or right to turn.
Stop dragging to hold that course. If you reach the edge of the window,
release and press again anywhere in the world to continue turning.
At the helm, the cursor still sets the ship's bearing.

**Dawn and dusk cycle with perspective sky** is on by default in 3D views
with **3D lighting** enabled. The sun casts moving shadows by day and the
brightest visible moon takes over at night. In Perspective, hold Alt+Shift
and scroll down to see the horizon. Alt+Home resets the camera. Clear the
cycle option to use the shard's light level with local lamps and torches.

`EnhancedHD`, `ContentAudioEnabled`, `SpellLighting`, `AmbientFog`,
`AmbientLeaves` and `AmbientDust` start off. Spell lighting requires
experimental **Enhanced lighting**. Fresh profiles without a saved default
template start with **Lighting** water and use the settings described in
[Water](Water.md). Saved profiles can keep or migrate their own tuning.
HD needs matching verified art; regional audio needs installed content.
Enabling a setting does not generate or download missing content.
The original-art path uses nearest sampling. See the
[profile source](../../godot/GUO/src/Configuration/Profile.cs) and
[Feature Layers](Feature-Layers.md) before treating a visual enhancement as parity.

Ambient density starts at 50 percent and its cap at 128; the source comments
define density 0–100 and cap 0–512. Existing styled-water profiles can migrate
to preserve their ripples. Those migrations are distinct from a new profile's defaults.

For a problem report, include the commit/build, platform, actual viewport,
rendering method, changed options, shard/version and reproducible steps.
Redact account names, chat, tokens and personal paths. [Troubleshooting](Troubleshooting.md)
has recovery paths and [Known Issues](Known-Issues.md) keeps dated limitations.
