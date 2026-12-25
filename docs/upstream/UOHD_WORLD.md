# UOHD visual pack sources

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
The sibling client's camera, ship and sky images are not included. A player who
has them can put them in the `ui` folder of the UOHD files (data_formats section 62).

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
