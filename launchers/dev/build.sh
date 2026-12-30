#!/usr/bin/env bash
# Builds the Godot project's C# assemblies headless, without opening the editor, and prints the compiler output.
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
if ! command -v dotnet >/dev/null 2>&1; then
    echo "[build] FATAL: dotnet SDK not found on PATH (or ~/.dotnet)." >&2
    echo "[build] GUO requires the .NET 10.0 SDK and .NET 8.0 runtime (see docs/wiki/Linux.md):" >&2
    echo "  curl -sSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh" >&2
    echo "  bash dotnet-install.sh --channel 10.0 --install-dir ~/.dotnet" >&2
    echo "  bash dotnet-install.sh --channel 8.0 --runtime dotnet --install-dir ~/.dotnet" >&2
    echo "  export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:\$PATH" >&2
    exit 1
fi
echo "[build] Building C# assemblies for $UO_GODOT_PROJECT"
guard=("$UO_PYTHON" "$UO_TOOLS/guo/build_guard.py" --timeout "$UO_BUILD_TIMEOUT" --)
if [ "$(uname -s)" = Darwin ] || [ ! -d "$UO_GODOT_PROJECT/.godot" ]; then
    # Godot 4.7.2 can crash when --build-solutions also does the first import.
    UseSharedCompilation=false MSBUILDDISABLENODEREUSE=1 \
        "${guard[@]}" dotnet build "$UO_GODOT_PROJECT/GUO.csproj"
    echo "[build] Importing project resources"
    exec "${guard[@]}" "$GODOT_CONSOLE" --headless --path "$UO_GODOT_PROJECT" --import
fi
exec "${guard[@]}" "$GODOT_CONSOLE" --headless --path "$UO_GODOT_PROJECT" --build-solutions --quit
