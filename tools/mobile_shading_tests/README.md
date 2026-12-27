# Mobile shading checks

This .NET 8 console project tests the client's palette and self-shadow code
with synthetic pixels and triangles. It runs without Godot, game data or a
shard.

From the repository root, replace the placeholder with a build directory
outside the checkout and run the following command.

```sh
dotnet run --project tools/mobile_shading_tests/MobileShadingTests.csproj --artifacts-path <external-build-directory>
```

The palette checks cover linear color gain, per-region overrides, preservation
of the source texture and rejection of invalid region names and indices.
The shadow checks cover a receiver under a wing, a lit surface and a change
in light direction. Success prints `Mobile shading checks passed.` and exits
with code zero. Use a rendered scene to check the final shader output.
