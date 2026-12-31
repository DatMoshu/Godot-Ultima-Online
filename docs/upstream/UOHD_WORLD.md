# UOHD visual pack sources

## Code and asset provenance

Both ClassicUO revisions cited below are commits by Alex Yankov in the
private [Ultimate Dream fork](https://github.com/ultimate-dream/ClassicUO).
They are not revisions of the public upstream ClassicUO repository. The
Ultimate Dream team used AI coding agents to develop the UOHD extensions
and the GUO port. The existing ClassicUO code retains its original notices.

The shared implementation comes from
[UltimateProtocol](https://github.com/ultimate-dream/UltimateProtocol)
under the [BSD 2-Clause license](LICENSE-UltimateProtocol-BSD-2).
It was developed independently of ModernUO and ServUO. Both servers consume
the shared implementation. No code from either server was used as its source.

[UltimateAssets](https://github.com/ultimate-dream/UltimateAssets) contains
the pipeline and source models. The team used generative AI for the original
building, prop, character and clothing models and textures. GUO may ship
or offer the team's original assets for download under BSD-2-Clause, subject
to the notices and third-party exclusions in that repository. The bake uses
original UO art and data. The grant does not authorize redistribution of
UO material embedded in a recipe or baked pack. Build locally from the
player's own UO installation unless separate distribution rights are in place.

## Downloaded models

`tools/model_pack` turns the meshes of UltimateAssets into a model pack (data_formats section 67, "Downloaded models").
The tested pack was made from commit `32d2d4bb9acd6a32e37e16b88569b0d8d90bad7f`. The models are by Alex Yankov
(fooladder) and the UltimateAssets contributors under the [BSD 2-Clause licence](LICENSE-UltimateAssets-BSD-2). The pack carries their licence text, and
the client names them on the options page.

Only the geometry, the face roles and the paint rules of a `mesh.json` are read. The source records also hold cut-outs of
UO's art and textures made from it. The tool opens none of those files, drops the flat colours of the paint rules, and
refuses an input face with a field it does not know. Character models are left out. The paint rules follow the meanings in
`art_pipeline/worldmesh/Model/KitMesh.cs`; no code was copied, and the material code of that repository's own bake is not used.

The second set contains GUO's own geometry. The combined pack includes its BSD 2-Clause notice
in `LICENCE-guo.txt` alongside `LICENCE-foo.txt`. Keep both notices with the pack. The client paints
these shapes using the player's installed art.

## World and mobile rendering

The workspace ClassicUO checkout at 8240469817d4cd84e643ddfb52e4704ee4b1aec8
supplied the BSD-2-Clause sources under
`src/ClassicUO.Client/Game/WorldModels/`. The [ClassicUO licence](LICENSE-ClassicUO-BSD-2)
applies. The UOHD world pass in `godot/GUO/src/Render/Uohd/` uses the following files.

- `WorldModelPack.cs` uses a local namespace and internal visibility. It skips
  reserved vertex bytes by seeking in the validated stream.
- `PropCategories.cs` retains the category and digest validation.
- `WorldModel.cs`, `WorldModelDebugCamera.cs` and `WorldModelTerrainSurface.cs`
  supply the conventions for rotation, scale, camera projection and terrain.

The shared pack validators in Game/WorldModels/Shared remain managed by
UltimateProtocol. The client copies of `Game/GameObjects/HangingArt.cs` and
`Game/WorldModels/ArtPlacement.cs` come from `UltimateProtocol/shared/worldmodels/art`.
They share ClassicUO's hanging art classifier and the floor and tabletop
rules from `WorldModelPerspectiveGeometry.cs`. The face and support tests in
`WorldView.Geometry.cs` follow `WorldModelDebugCamera.cs`.
No game data or baked pack is included.

The player controls use the same ClassicUO revision. The sources under
`src/ClassicUO.Client/Game/UI/Gumps/` are `CameraPadGump.cs`, `CameraDial.cs`,
the key drawing and art loader from `WorldCameraGump.cs`, `EmoteGump.cs`,
`ShipHelmGump.cs` and `TopBarGump.cs`. The standard helm interception is
adapted from `Network/PacketHandlers.cs`. The controls use native gump art.

## Panel and sky images

Six images in `godot/GUO/src/Resources/embedded/uohd/` come unchanged from the ClassicUO revision above. Alex Yankov
(fooladder) allowed GUO to check them in and ship them under BSD-2-Clause with the notices for this work
([UltimateProtocol](LICENSE-UltimateProtocol-BSD-2), [UltimateAssets](LICENSE-UltimateAssets-BSD-2)) in
[pull request 214](https://github.com/DatMoshu/Godot-Ultima-Online/pull/214#discussion_r5069105190), 2026-12-27.
The permission covers these six files only.

| File | Origin |
| --- | --- |
| `camera_case.png`, `helm.png`, `needle.png` | Drawn with coding agents as SVG, rendered with `rsvg-convert` |
| `orbit_marker.png` | Drawn with a coding agent |
| `moon_albedo.png` | Made by a script, no source picture |
| `sky_clouds.png` | Made by a script from two photos their authors released into the public domain: [Cumulus humilis](https://commons.wikimedia.org/wiki/File:Cumulus_humilis_sweden_2009.jpg) by Kr-val and [Cirrus clouds](https://commons.wikimedia.org/wiki/File:Cirrus_Clouds.jpg) by Kevinlyfellow |

They hold no UO art. The compass and the crystals on the camera pad (gumps 5011 and 2152) are drawn over the case at run
time from the player's own files. A file with the same name in the `ui` folder of the UOHD files (data_formats section
67) is used instead of GUO's.

## Characters and motion

The same revision supplies the glTF loader, CPU mesh and animation routines,
outfit validation, equipment motion, body paint, mount seats, jump clips and
coverage contracts in `src/ClassicUO.Client/Game/Skeletal3D/`. The port under
`Render/Uohd/Skeletal/` uses SharpGLTF.Core 1.0.7 ([MIT](SHARPGLTF-MIT.md)), Godot image decoding and
Godot world geometry. `EquipmentCoverage.cs` adapts the idle skin and mask
calculations from `PoseBuilder.cs`. The draw integration follows
`SkeletalImpostorRenderer.cs`, the horse mapping in `Game/Data/Mounts.cs`
and the timing in `Game/GameObjects/Mobile.Dance.cs` and `Mobile.Jump.cs`.
Jump packets, motion sampling and clip IDs use UltimateProtocol's
`shared/physics/CharacterJump.cs` and its physics dependencies through
the workspace shared-source sync.
The port reads installed GLBs and sidecars at runtime. No models are bundled.

The same checkout supplies the seat and fabric solvers in `Game/Skeletal3D`,
including ChairPose, LimbPose, the seated and mounted cloth routines,
FlowingGarmentFit, ClothLayerFit, CloakBillow and CloakMotion. Pilot contacts
follow PoseBuilder and ShipLayout. Travel timing follows Mobile.Dance and
PlayerMobile. Terrain sampling follows WorldModelSlopeAtlas and the debug
camera's LandAtlas. Source clearance and the glass and flame colour key
come from WorldLighting3D and the renderer's IsometricWorld.fx.

Mobile projection and lighting follow ImpostorView, CpuSkinnedMesh,
WorldModelMobileSprites and MobileMesh.fx. The fold normals use the
closed-shell test and 60-degree cloak crease from PoseBuilder. GarmentCoverage,
GarmentOverlap, PosedInsetSurface, TrouserCuffs and MountedFootwearFit
come from the sibling client's Skeletal3D directory. WorldModelRenderer
and IsometricWorld.fx supply the atlas selection, hue and cutout rules.

WorldView.MobilePixels adapts the sample kernels from PoseBuilder, the
canvas sizes from ImpostorCanvas and the layer depth and coverage passes
from MobileMeshRenderer and MobileMesh.fx. The Godot port resolves samples
in managed code and applies the coverage curve in world.gdshader.
WorldModels.SeatTop follows FurnitureSittingBounds.BroadTop.

## Sitting and lying down

ClassicUO revision `97f3978c3ff5998ca963efa7edc73714f781d9cd` supplied
the BSD-2-Clause bed and chair behavior. The adaptations use
`Mobile.BedPose.cs`, `Mobile.SeatSnap.cs`, `FurnitureSittingBounds.cs`,
`WorldModelBedPlacement.cs` and `WorldModelFurnitureJoins.cs` for placement.
The skeletal renderer uses the same revision's `RestPoseMath.cs`,
`LyingDownPoses.cs`, `ChairPose.cs`, `ChairClothDrape.cs`, `SeatedLegFit.cs`
and the leg coverage test from `RidingSkirt.cs`.
`Game/BedPose/BedDefinition.cs` and `Game/BedPose/BedWire.cs` are verbatim
copies from `UltimateProtocol/shared/bedpose/`. The pose data comes from
the installed model pack.
