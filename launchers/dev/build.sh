#!/usr/bin/env bash
# Builds the Godot project's C# assemblies headless, without opening the editor, and prints the compiler output.
set -euo pipefail
. "$(dirname "$0")/../_shared/common.sh" || exit 1
echo "[build] Building C# assemblies for $UO_GODOT_PROJECT"
guard=("$UO_PYTHON" "$UO_TOOLS/guo/build_guard.py" --timeout "$UO_BUILD_TIMEOUT" --)
if [ "$(uname -s)" = Darwin ]; then
    # Godot 4.7.2 can crash when --build-solutions also does the first import on macOS.
    UseSharedCompilation=false MSBUILDDISABLENODEREUSE=1 \
        "${guard[@]}" dotnet build "$UO_GODOT_PROJECT/GUO.csproj"
    echo "[build] Importing project resources"
    exec "${guard[@]}" "$GODOT_CONSOLE" --headless --path "$UO_GODOT_PROJECT" --import
fi
exec "${guard[@]}" "$GODOT_CONSOLE" --headless --path "$UO_GODOT_PROJECT" --build-solutions --quit
