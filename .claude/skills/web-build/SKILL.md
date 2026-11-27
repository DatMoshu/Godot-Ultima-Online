---
name: web-build
description: "Build GUO for the browser using the pinned web fork and verify the actual browser startup, local file picker and login."
argument-hint: "[--no-export] [--timeout <s>]"
user-invocable: true
allowed-tools: Read, Glob, Grep, Bash
model: sonnet
---

# Web build

Use the isolated community engine and private SDK described in `tools/godot_web/README.md`. Run `launchers/web/doctor.bat` and check the actual engine, templates, browser and workload. The browser client targets .NET 9. Its mod API dependency also needs the .NET 8 WebAssembly workload when the private SDK reports NETSDK1147.

Run `launchers/web/export.bat`. A Godot export can write a page after a failed C# publish. Read the export result and its MSBuild diagnostics. If a browser reports that it cannot find `GodotPlugins.Game.Main`, compare the SHA-256 of the private cache's GodotSharp, Godot.NET.Sdk and Godot.SourceGenerators packages with the same files from the pinned fork. The stock feed uses the same package versions. Restore the fork packages in the private web cache and rebuild.

Run `launchers/web/smoke.bat --no-export` for a local build. For a public deployment, verify HTTPS, cross-origin isolation and an actual browser startup from the public URL. Wait for the first-run screen, select the player's local UO folder, wait for validation and click Continue. Record the furthest screen reached and verify the shard's WebSocket login separately. Publish only the browser runtime assets. Keep the player's install local.
