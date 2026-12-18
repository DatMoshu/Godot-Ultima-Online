# tools/content_review

One runner for looking at everything GUO adds that a player sees: its own gumps
and overlays, the shard gumps its ModernUO patches add, and the patches' items,
addons, creatures and effects. It finds them, captures each in the real client,
runs the checks a machine can be trusted with, and keeps a reviewer's verdict
against the exact source that was looked at. The standards a reviewer applies
are in [docs/review/content_visual_review.md](../../docs/review/content_visual_review.md).

It adds no capture code of its own. Pictures come from the client's existing
routes: `GUO_SHOT_DUMP` steps (`src/Bootstrap/ShotDump.cs`) and the probes that
already save pictures (`--ui-gallery`, `--pregame-probe`, `--pad-wheels-probe`,
`--one-screen-probe`). The only client code is `src/Bootstrap/ReviewFixtures.cs`,
a handful of ShotDump steps that open a named surface and write down what is on
screen. The steps that place or remove things are Debug-only and absent from
`ExportRelease`. ShotDump runs only when `GUO_SHOT_DUMP` is set.

## Run

```
launchers\dev\content_review.bat check                      what exists, what has a fixture, what is reviewed
launchers\dev\content_review.bat check --changed origin/main  only what this branch touched; exit 1 until reviewed
launchers\dev\content_review.bat list --kind gump --status unreviewed
launchers\dev\content_review.bat case gump.water_quick --account NAME
launchers\dev\content_review.bat batch --account NAME --viewport desktop --viewport deck
launchers\dev\content_review.bat batch --account NAME --auto --kind mobile --merge
launchers\dev\content_review.bat approve gump.client.WaterQuickGump --verdict pass --by NAME --note "why"
launchers\dev\content_review.bat gallery --out DIR
```

`check` and `list` need only the checkout. `case` and `batch` need a built
client (`dotnet build godot\GUO\GUO.csproj`), client data and a game master
account from `UO_SHARD_GM_ACCOUNTS`. Use a dedicated account. Its password
comes from the resolved configuration. Cases that place objects or give
items require the disposable shard below. This includes automatic shard
cases and the stock item, mobile and addon comparisons.

### Disposable shard for mutation cases

1. Prepare a separate ModernUO distribution with fresh saves and a seeded GM
   account. Give it one listener on `127.0.0.1` at a free alternate port
   (2593 is reserved). Use the client data in place, with a scratch workspace
   and output directory.
2. Build the fixture assembly against that distribution. Use the same .NET
   target as the shard's runtime config (the default is `net11.0`).

   ```
   dotnet build tools/content_review/fixture/ReviewFixture.csproj -p:FixtureShard=SCRATCH_SHARD -o SCRATCH_OUTPUT
   ```

   Copy `GUO.ReviewFixture.dll` from the output to the scratch shard's
   `Assemblies` and add it to that distribution's `Data/assemblies.json`.
3. Generate a fresh shard name of the form `review-` followed by 20 random
   lowercase hex digits. Use it for `serverListing.serverName` and set
   `GUO_REVIEW_FIXTURE` to that same name in the scratch server's environment.
   Start the scratch shard. Set `UO_SHARD_HOST=127.0.0.1` and
   `UO_SHARD_PORT` to its port for the runner, then pass its name explicitly.

   ```
   launchers\dev\content_review.bat case static.review.dfi_rares --account NAME --fixture REVIEW_SHARD --out DIR
   ```

The Debug client checks the actual shard-list name and the login endpoint.
The scratch server recognizes the fixture command only under the dedicated
name and listener, and acknowledges each operation for its active case.
Stop the scratch server and discard its private saves after the review. If
identity or cleanup is refused or cannot be confirmed, discard those
scratch saves before rerunning mutation cases.

`case` prints one line per case with its picture and result. Both write, under
`--out` (default `<UO_BUILD_DIR>/content_review/latest`):

| File | What |
|---|---|
| `REVIEW.html` | The gallery: coverage table, every case with its picture, failed checks, verdicts, and what was not captured and why |
| `results.json` | Per case: status, checks, pictures, the session's own log lines; the source commit, client version and timings |
| `coverage.json` | Every inventory entry with its fixture, capture and review status |
| `crops/*.png` | The surface at 1x, cut from the frame by the bounds the client reported |
| `shots/*.jpg` | The whole frame, in the player's scene |
| `sheets/*.jpg` | Contact sheets of the crops, per kind |

Put a `TLDR.html` fragment (the short summary) and an `ISSUES.html` fragment (the
findings) in the folder and `gallery` places them at the top.

## What it finds (`discover.py`)

| Rule | Entry |
|---|---|
| A file under `src/Game/UI` that upstream ClassicUO does not have, or a `Gump`/`ModernGump` subclass anywhere else | `gump.client.NAME` |
| A file outside the ported controls that holds a Godot control class or uses the `UoTheme` kit | `gump.client.FILE` |
| A ported gump that carries a `PORT DEVIATION` marker | `gump.ported.NAME` |
| A Godot control in `godot/GUO/addons` | `gump.editor.NAME` (scope `editor`: counted apart, never part of the player audit) |
| A class a `tools/modernuo/patches/*.patch` adds, by its base | `gump.shard.`, `static.shard.`, `multi.shard.`, `mobile.shard.NAME` |

A shard gump is tied to the class that sends it, so its fixture is "make that
item or NPC and double-click it". Code under `src/Labs` is scope `labs`.
Probes, tests and the automation overlay are not surfaces.

## The manifest (`manifest.json`)

- `cases`: hand-written cases. `covers` names the discovered entries a case
  shows; one entry may have several cases (sections, sizes, states).
  `adapter: shotdump` runs `steps` in the shared session; `adapter: probe`
  takes the picture named `shot` from an existing probe. `references` names
  the stock cases to compare with. `expect: fail|blocked` marks a case kept to
  prove the checks catch a broken input.
- `templates`: the steps for content found in the patches; `{type}` is the
  class. Cases are generated for every class with a parameterless
  `[Constructible]` constructor; `batch --auto` runs them.
- `not_surfaces`: discovered names that draw nothing, each with the reason.
- `gaps`: entries with no fixture yet, each with the exact reason. They count
  as not captured.
- `viewports`: `desktop` 1600x900, `deck` 1280x800, `small` 1024x600, `thor`
  1920x1080 with a second screen.

Steps the fixtures add to ShotDump: `mark`, `surface:NAME[:ARG]`,
`surfaces:NAME`, `give:TYPE`, `place:TYPE,X,Y,Z`, `use`, `sweep`, `note:TEXT`.
`surface:art:0x13BE,0x0BB8` lays stock gump art out at 1x as a reference crop.
The runner uses `mark:fixture` for a case that contains `place` or `give`
and appends `sweep`. The server retains the entities that case constructed.
`use` opens an acknowledged fixture object. `sweep` deletes the case's
tracked entities, with refusal if the character has moved, if a fixture
contains an unrelated object, or if there are more than 12 fixture roots.
Movement-only cases use `mark` for capture diagnostics and have no cleanup
step. The runner uses a scratch client profile for every case.

## Results

| Status | Means |
|---|---|
| `captured` | A picture exists and the fixture did what it said |
| `blocked` | The case ran and could not show the thing; `reason` says exactly why |
| `no-fixture` | Nothing can open it yet; the reason is in `gaps` or derived from the class |
| `not-run` | It has a fixture that this run did not include |

Checks on a captured case (`checks.py`): `not_blank`, `viewport_size`,
`opened`, `fits_viewport`, `clear_of_top_bar`, `art_loaded` (every gump art id
a control names is in the client data), `controls_inside`, `labels_apart`,
`placed`. Modern views and overlays are Godot controls: the client reports no
bounds for them, so they get the picture checks only.

These checks never approve a look. A verdict is a reviewer's: `approve` writes
it to `reviews.json` with the entry's source hash. When the source changes the
entry turns `stale` and `check` fails again until someone looks at a new
capture. That is the baseline: an intended change is accepted by reviewing it
and running `approve`.

## New work

Before a change that adds or alters a gump, item, creature or effect merges:

1. `content_review.bat check --changed origin/main` lists what the branch touched.
2. Anything `no fixture` needs a case in `manifest.json` (or a `gaps` line
   saying why not yet). Anything else: `content_review.bat case ID --account NAME`.
3. Look at the crop beside its `references`, apply the standards page, then
   `approve` with a note that says what was compared.
4. `check --changed origin/main` exits 0.

## Tests

```
python -m pytest -q tools/content_review
```

Synthetic: discovery rules on a made-up checkout, each check on made-up
bounds and pictures, the reconcile states (unreviewed, stale, pass, excluded,
no fixture) and the generated shard cases. No client, no game data.
