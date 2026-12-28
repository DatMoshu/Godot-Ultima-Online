# Godot Ultima Online

**Play Classic Ultima Online and build worlds for your shard in Godot.** GUO
brings ClassicUO's C# gameplay, networking, and data readers into Godot .NET.
The playable client and the Godot editor tools use the same game data, so you
can see how your map edits look with UO's own artwork and rendering rules.

![Castle British gardens rendered in the GUO client on a local ModernUO shard](docs/images/castle-british.png)

**Pre-release.** Windows play on the local ModernUO shard has been verified.
See [server compatibility](docs/wiki/Server-Compatibility.md),
[platform support](docs/wiki/Platform-Support.md), and
[known issues](docs/wiki/Known-Issues.md) for current scope. Bring your own
legally obtained Classic UO installation. GUO reads it in place.

## Play Ultima Online

- **Classic gameplay on Godot.** Connect to a shard, play with classic pixel
  art and gumps, and use the Depth World renderer on supported hardware. A
  canvas renderer is available for compatibility.
  [Gameplay](docs/wiki/Gameplay-and-Settings.md) · [Rendering](docs/wiki/Renderer-and-Performance.md)
- **Make the client yours.** Set world zoom and gump scale, use grid containers,
  or play with a controller. Touch and dual-screen layouts have their own
  setup guides.
  [Controller](docs/wiki/Controller.md) · [Touch](docs/wiki/Mobile-UI.md) · [Dual screen](docs/wiki/Dual-Screen.md)
- **Choose your look and sound.** Opt into styled water, lighting, screen
  effects, HD art, or regional audio. Some options need a compatible renderer
  or a content pack.
  [Water](docs/wiki/Water.md) · [Screen effects](docs/wiki/Screen-Effects.md) · [Content packs](docs/wiki/Content-Packs.md)

## Build worlds and run a shard

![GUO World tab showing Britain with its map, brush library, and tile inspector](docs/images/guides/world-tools.png)

- **Edit the actual UO map in Godot.** Browse facets, inspect stacked tiles,
  paint terrain, raise and lower land, stamp or erase statics, and preview your
  edits alongside the original map. Undo changes and save in a separate world
  project. Export patched map files when you're ready.
  [World editing](docs/wiki/World-Editing.md)
- **Create buildings, assets, and interfaces.** Assemble buildings as multis,
  generate map layouts, browse art and animations, edit hues and localized
  strings, and design classic UO gumps in Gump Studio.
  [Building multis](docs/wiki/Building-Multis.md) · [Assets and Fiddler](docs/wiki/Assets-and-Fiddler.md) · [Editor and Gump Studio](docs/wiki/Editor.md)
- **Work with your own shard.** Start and manage a local ModernUO server from
  the editor. Use separate server and client profiles, manage accounts and
  backups, and preview live edits on a supported server with the bridge set up.
  [Dev shard](docs/wiki/Dev-Shard.md) · [Profiles](docs/wiki/Servers-and-Accounts.md) · [Shard administration](docs/wiki/Admin-Tab.md)

The authoring tools run in the Godot editor. Optional AI and MCP features
have their own editor setting. [AI and MCP](docs/wiki/AI-and-MCP.md)

## Build on Windows

Requirements: Godot **4.7.2 .NET** (bootstrap fetches the pin), **.NET SDK 10**
with desktop .NET 8 runtime, **Python 3.12+**, Git and your own Classic UO data.
See the target guide for Android/web .NET 9 and platform-specific dependencies.

```bat
launchers\pipeline\00_bootstrap.bat
copy launchers\_shared\config.local.bat.example launchers\_shared\config.local.bat
notepad launchers\_shared\config.local.bat
REM Set UO_CLIENT_DATA, an external UO_BUILD_DIR, and your shard host/port.
launchers\pipeline\01_verify_client_data.bat
dotnet build godot\GUO\GUO.csproj
launchers\dev\smoke.bat
launchers\game\play.bat
```

The default server address is loopback port 2593; run a
[local ModernUO shard](docs/wiki/Dev-Shard.md) or configure your own server.
Machine settings stay in gitignored local configuration. Generated output,
caches and profiles belong outside the checkout.

To open the authoring tools, run `launchers\editor\open_project.bat` and select
**World** in Godot. See [Getting started](docs/wiki/Getting-Started.md) for the
full setup and the [GitHub Wiki](https://github.com/DatMoshu/Godot-Ultima-Online/wiki)
for more guides.

## Platforms and documentation

[Windows](docs/wiki/Windows-Build.md) · [Linux](docs/wiki/Linux.md) · [macOS](docs/wiki/macOS.md) ·
[Android ARM64](docs/wiki/Android-Build.md) · [Steam Deck](docs/wiki/Steam-Deck.md) ·
[Web community-engine target](docs/wiki/Web-Client.md)

[Feature coverage](docs/wiki/Feature-Coverage.md) · [Screenshots](docs/wiki/Visual-Guide.md) ·
[Scripted runs and probes](docs/wiki/Scripted-Runs-and-Probes.md) · [Modding](docs/wiki/Modding.md)

## Contribute

Read [CONTRIBUTING](CONTRIBUTING.md), [AGENTS](AGENTS.md) and the
[architecture guide](docs/wiki/Architecture.md). Compare GUO with ClassicUO at
the same location, camera and settings when reporting rendering issues.
Include the build/commit and reproducible steps; remove private account,
chat, token and machine details from logs and screenshots.

GUO is BSD 2-Clause; see [LICENSE](LICENSE) and [upstream notices](docs/upstream/). Every build carries
[the licence texts of everything in it](godot/GUO/THIRD-PARTY-NOTICES.txt).
Ultima Online is a trademark of Electronic Arts. This unofficial fan project
is unaffiliated with Electronic Arts or Broadsword Online Games.
