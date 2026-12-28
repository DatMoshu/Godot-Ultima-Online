#!/usr/bin/env python3
"""Build godot/GUO/THIRD-PARTY-NOTICES.txt: the licence texts that travel with every GUO build.

    python tools/notices/run.py            write it again (reads Godot's and .NET's own notices, needs the network once)
    python tools/notices/run.py --check    is it complete and up to date? No network; the tool's test runs this too

Run it after changing a licence text, adding code, art or a library by someone else, or moving to another Godot or
.NET version.
"""

from __future__ import annotations

import argparse
import hashlib
import re
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
from guo.notices import NAME  # noqa: E402

OUT = ROOT / "godot" / "GUO" / NAME
SUMS = Path(__file__).with_name("engine.sha256")  # written with OUT: the fetched texts, so a cut or edited one shows
UPSTREAM = ROOT / "docs" / "upstream"
ASSETS = ROOT / "godot" / "GUO" / "src" / "Resources" / "embedded"
RULE = "=" * 78
# the projects whose packages and DLL references end up in a build
PROJECTS = ("godot/GUO/GUO.csproj", "godot/GUO.ModApi/GUO.ModApi.csproj", "tools/plugin_host/GUO.PluginHost.csproj")
# The runtime each export brings along (GUO.csproj: net8.0 on the desktop, net9.0 on Android and the web). The key is
# the release tag of dotnet/runtime whose texts are used; they rarely change within one .NET version.
DOTNET = {
    "8.0.34": "The runtime for GUO's code in the Windows and Steam Deck builds, and the libraries inside it.",
    "9.0.23": "The runtime in the Android build; the web build has 9.0.20, with the same texts. With its libraries.",
}

# title, what it is in GUO, the files that hold its licence text
PARTS = [
    ("GUO and ClassicUO", "GUO is a port of ClassicUO to Godot. Both are under the BSD 2-Clause licence. cuoapi.dll, the"
     " plugin interface, is from ClassicUO's repository too.",
     [ROOT / "LICENSE", UPSTREAM / "LICENSE-ClassicUO-BSD-2"]),
    ("UltimateProtocol and UltimateAssets", "The 3D views, and the camera pad, helm and sky images.",
     [UPSTREAM / "LICENSE-UltimateProtocol-BSD-2", UPSTREAM / "LICENSE-UltimateAssets-BSD-2", ASSETS / "uohd" / "License.txt"]),
    ("ModernUO Client", "Reuse of map objects and buffers, a text cache and a request queue.", [UPSTREAM / "LICENSE-ModernUO-Client-BSD-2"]),
    ("SharpGLTF", "Reads 3D models.", [UPSTREAM / "SHARPGLTF-MIT.md"]),
    ("xBR by Hyllian", "The smoothing rule of a shader.", [UPSTREAM / "XBR-HYLLIAN-MIT.md"]),
    ("FNA", "The values of a few small types. FNA derived them from Mono.Xna's.",
     [UPSTREAM / "LICENSE-FNA-MS-PL", UPSTREAM / "LICENSE-Mono.Xna-MIT"]),
    ("listsort by Simon Tatham", "The method for sorting the items in a container.", [UPSTREAM / "LICENSE-listsort-MIT"]),
    ("LibHac by Alex Barney", "A string builder.", [UPSTREAM / "LICENSE-LibHac-MIT"]),
    ("SDL3-CS", "The shape of keyboard and mouse events.", [UPSTREAM / "LICENSE-SDL3-CS-zlib"]),
    ("puff by Mark Adler", "The method of GUO's own unpacker for compressed data, which the web build uses.", [UPSTREAM / "LICENSE-puff-zlib"]),
    ("Input Prompts Pixel by Kenney", "The button pictures.", [ASSETS / "glyphs" / "License.txt"]),
    ("AndroidX, Kotlin and other Java libraries", "Inside the Android build.",
     [UPSTREAM / "ANDROID_LIBRARIES.md", UPSTREAM / "LICENSE-Apache-2.0"]),
    ("LLVM libc++", "The C++ library in the Android build.", [UPSTREAM / "LICENSE-libcxx"]),
    ("System.Buffers, System.Memory, System.Numerics.Vectors and System.Runtime.CompilerServices.Unsafe",
     "Microsoft libraries beside the plugin host in the Windows build.", [UPSTREAM / "LICENSE-dotnet-packages-MIT"]),
    ("Emscripten", "The web build's loader and C runtime, in GUO.js and GUO.wasm.", [UPSTREAM / "LICENSE-Emscripten"]),
    ("Microsoft .NET Library License", "Two files of .NET in the Windows build; the rest of .NET is MIT.",
     [UPSTREAM / "LICENSE-dotnet-library"]),
]


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8-sig").replace("\r\n", "\n").strip("\n")


def godot_version() -> str:
    """The pinned engine: GODOT_VERSION in config.bat, the line a release build reads too."""
    text = (ROOT / "launchers" / "_shared" / "config.bat").read_text(encoding="utf-8")
    return re.search(r'set "GODOT_VERSION=([^"]+)"', text)[1]


def heading(title: str, use: str) -> str:
    return f"{RULE}\n{title}\n{use}\n{RULE}\n"


def own_parts() -> list[tuple[str, str]]:
    """(heading, body) for everything whose licence text is kept in this repository."""
    return [(heading(title, use), "\n\n".join(read(f) for f in files)) for title, use, files in PARTS]


def engine_headings() -> list[str]:
    return [heading(f"Godot Engine {godot_version()}", "The engine GUO runs on, and the libraries inside it."),
            *(heading(f".NET {version}", use) for version, use in DOTNET.items())]


def engine_sections(text: str) -> list[str | None]:
    """Each fetched section, from its heading to the next one or the end; None where the heading is missing."""
    starts = [text.find(head) for head in engine_headings()]
    return [None if start < 0 else text[start:min([s for s in starts if s > start], default=len(text))].rstrip("\n")
            for start in starts]


def digests(text: str) -> dict[str, str]:
    """Title -> SHA-256 of each fetched section in the text."""
    return {head.splitlines()[1]: hashlib.sha256(section.encode("utf-8")).hexdigest()
            for head, section in zip(engine_headings(), engine_sections(text)) if section is not None}


def build() -> str:
    def get(url: str) -> str:
        try:
            with urllib.request.urlopen(url, timeout=30) as answer:
                return answer.read().decode("utf-8-sig").replace("\r\n", "\n").strip("\n")
        except OSError as error:
            sys.exit(f"[notices] cannot fetch {url} ({error}); the file is unchanged")
    godot, *dotnet = engine_headings()
    engine = f"https://raw.githubusercontent.com/godotengine/godot/{godot_version()}/"
    parts = [h + "\n" + body for h, body in own_parts()]
    parts.append(godot + "\n" + get(engine + "LICENSE.txt") + "\n\n" + get(engine + "COPYRIGHT.txt"))
    for head, version in zip(dotnet, DOTNET):
        runtime = f"https://raw.githubusercontent.com/dotnet/runtime/v{version}/"
        parts.append(head + "\n" + get(runtime + "LICENSE.TXT") + "\n\n" + get(runtime + "THIRD-PARTY-NOTICES.TXT"))
    intro = ("GUO contains work by other people. Their licences ask that these texts stay with every copy.\n"
             "GUO contains no Ultima Online files: it reads the ones on your own computer.\n\n"
             "In this file:\n" + "".join(f"- {t}: {u}\n" for t, u, _ in PARTS)
             + f"- Godot Engine {godot_version()} and its libraries\n"
             + "".join(f"- .NET {version} and its libraries\n" for version in DOTNET))
    return intro + "\n" + "\n\n\n".join(parts) + "\n"


def problems(text: str) -> list[str]:
    """What the notices file lacks. Nothing here needs the network."""
    found = []
    for (head, body), (title, _, _) in zip(own_parts(), PARTS):
        if head not in text or body not in text:
            found.append(f"{title}: its licence text is missing or has changed")
    recorded = dict(line.split("  ", 1)[::-1] for line in SUMS.read_text(encoding="utf-8").splitlines()) if SUMS.exists() else {}
    present = digests(text)
    for head in engine_headings():
        title = head.splitlines()[1]
        if title not in present:
            found.append(f"{title}: not in the file")
        elif present[title] != recorded.get(title):
            found.append(f"{title}: its text is not the one fetched with this file")
    project = (ROOT / "godot" / "GUO" / "GUO.csproj").read_text(encoding="utf-8")
    for framework in re.findall(r">net(\d+\.\d+)</TargetFramework>", project):
        if not any(version.startswith(framework + ".") for version in DOTNET):
            found.append(f"GUO.csproj targets .NET {framework}, but the file has no notices for it")
    for path in PROJECTS:
        source = (ROOT / path).read_text(encoding="utf-8")
        for library in re.findall(r'<(?:PackageReference|Reference) Include="([^",]+)', source):
            if library.lower() not in text.lower():
                found.append(f"{library} ships with GUO ({path}), but no licence names it")
    for script in sorted((ROOT / "godot" / "GUO" / "addons").glob("*/*.gd")):  # the Gradle libraries an add-on asks for
        for library in re.findall(r'"([a-z][\w.]*):[\w.-]+:\d', script.read_text(encoding="utf-8")):
            if library not in text:
                found.append(f"Android library {library} ships in the APK, but no licence names it")
    return found


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--check", action="store_true", help="only say what is missing; exit 1 if anything is")
    if not ap.parse_args().check:
        text = build()
        OUT.write_text(text, encoding="utf-8", newline="\n")
        SUMS.write_text("".join(f"{digest}  {title}\n" for title, digest in digests(text).items()), encoding="utf-8", newline="\n")
        print(f"[notices] wrote {OUT.relative_to(ROOT).as_posix()} ({OUT.stat().st_size // 1024} KB)")
    found = problems(read(OUT) + "\n") if OUT.exists() else [f"{NAME} does not exist"]
    for line in found:
        print(f"[notices] {line}")
    print("[notices] " + (f"{len(found)} problem(s): run python tools/notices/run.py" if found else "complete"))
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main())
