# Agent runs

A run an agent or a script starts should not splash, make noise, take your
keyboard or need a click. One flag does that:

```bat
launchers\game\play.bat --agent "lighting-worker: capture the bank at night" --account agent01
```

The text says who is running and what for. Without it, or with only one half,
the client refuses to start and shows how to write it.

## What `--agent` turns on

| Setting | In an agent run | Turn it back with |
|---|---|---|
| Boot splash | none | `--splash` |
| Sound and login music | off | `--sound` |
| Keyboard focus | never taken | `--focus` |
| Profile | a fresh scratch one | `--own-profile` |
| Login | straight into the world when `--account` is given (not in probes that test the login screen) | `--no-autologin` |
| Saved autologin | off when no `--account` is given, so a run never logs in as whoever last saved one | `--saved-login` |
| "Reduce FPS when inactive" | ignored: full speed behind other windows | `--reduce-fps` |
| Frame limit | the saved one (60 unless changed) | `--fps N` (12 to 250), taken in a scratch profile only |
| Window title | `AGENT \| who: what for \| account \| branch@commit` | `--normal-title` |

The order of the flags does not matter. An agent run also prints how many frames
a second the client draws, every five seconds in the world.

A player's start from a checkout is titled
`PLAYER BUILD | note | branch@commit`. Give the note with `--note "..."` or set
`UO_BUILD_NOTE`; without one the title says `no note given`. Released packages
keep the normal title.

`--modern` turns on every entry of the modern-features registry
(`Configuration/ModernRegistry.cs`). The list is empty for now.

## Tools start clients the same way

`tools/guo/client.py` builds the command for every tool and launcher: `--agent`,
the dummy audio driver and a display mode. `tools/guo/test_client.py` fails when
a tool starts the client another way.

| Display | What you get | Use it for |
|---|---|---|
| `hidden` (default) | real renderer and graphics card on a separate Windows desktop: nothing on screen or taskbar | screenshots, probes, recordings, playtests |
| `logic` | Godot `--headless`: no picture at all | checks that read no pixels |
| `visible` | an ordinary window that never takes focus | measuring performance, comparing windows side by side, watching |

On Windows a `visible` client is given a place in the middle of the primary
monitor: 1920x1080, or smaller if that does not fit. It takes that size when it
enters the world, even if the profile saved another one; the login screen keeps
its classic small window, at the top left of that place. When several are
visible, give each its place with `--slot 0 --count 2` (or `slot` and `count` in
Python) and they sit side by side; from four on they take two rows. A
`--window-size` or `--window-position` among the client's own arguments wins.
`--input-probe` moves its window itself and is left alone.

For a run nobody looks at, use `logic`, which draws nothing. If it needs a
renderer, add `--light`: a 640x480 window that draws 12 frames a second. With
`--own-profile` the window is small but the frame limit stays the profile's,
which would otherwise keep the 12. Do not use `--light` for pictures you will
judge or for measuring speed.

```bat
python tools\guo\client.py --what "watch the bank" --display visible -- --play --account agent01
python tools\guo\client.py --what "keep a character online" --light -- --play --account agent02
```

Set `UO_AGENT_DISPLAY=visible` to watch a run that would be hidden. On Linux
and macOS there is no hidden mode; it falls back to `visible`.

What `hidden` cannot do:

- Its window cannot be found or captured from your desktop. Take pictures
  through the client (screenshots, its automation), not with screen capture.
- Nothing else competes for focus there, so the client counts itself as the
  focused window. To test what happens in the background, another window has to
  hold that desktop's focus.
- The desktop is never composited, so frame times measured there are not what a
  player gets. The performance tools use `visible`.
- Mouse and keyboard come from GUO's own automation. Windows delivers no real
  input there, so it says nothing about the operating system's input path.

The speakers stay quiet because of the dummy audio driver; a recording still has
its sound track. A test of the audio output itself asks for `speakers`.

Android, Steam Deck and web runs happen on a device or in a browser and are not
covered: they keep their own flags (`--silent` by default).

## A world that is ready

`launchers\shard\dev_world.bat` keeps a private, populated world with accounts
and characters ready to play, restores it in seconds, and hands out accounts so
two agents never share one:

```bat
launchers\shard\dev_world.bat make
launchers\shard\dev_world.bat start
launchers\shard\dev_world.bat run "walk to the bank and look around"
launchers\shard\dev_world.bat reset
```

See [dev_world](../../tools/dev_world/README.md).
