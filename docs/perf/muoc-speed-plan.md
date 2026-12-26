# MUOC-to-GUO Performance Port Plan (`perf/muoc-speed`)

Status: **Phase 1 — Source map complete; waiting on baseline Release profile to finalize priority order.**

## Reference Pins

- **GUO branch base:** `af4f567e` (Godot 4.7.2 mono, `.NET 8`, Forward+ Vulkan Depth World)
- **MUOC reference:** `modernuo/ModernUO-Client` branch `poc/modern-client-clean` @ `c9680088169f68d082dbd5b43c9c631e7ea2aa98` (2026-12-21, BSD 2-Clause)
- **New in MUOC since `ae291e6c` (2026-12-16):** 2 added files (`Diagnostics/Rendering/PresentMarker.cs`, `Loop/RefreshLock.cs`) and 23 modified files focused on present-cap/refresh-lock loop timing, `LargeBufferPool`/`LargePoolCaps`, `MapWarmup`, and `GpuWorldRenderer`.

## 14-Area Architecture & Speed Map

| # | Area | MUOC (`poc/modern-client-clean` @ `c9680088`) | GUO (`af4f567e`) | MUOC Better? | Fits Godot? | Effort | Expected Gain |
|---|---|---|---|---|---|---|---|
| 1 | **Main loop & update** | `GameController.cs:828,1255`, `GameControllerPresentCap.cs`, `Loop/RefreshLock.cs`, `Loop/DisplayRateSchedule.cs` | `godot/GUO/src/Client/GameController.cs:956` (`_Process`) | Conditional (present-on-change / idle pacing) | Partial (Godot owns loop; `Engine.MaxFps` or idle pacing only) | Medium | Low–Med (idle power/CPU; watch input/net latency) |
| 2 | **Entity storage** | `ClassicUO.Ecs/WorldMirror.cs`, `Components.cs`, `MobileClockSystem.cs`, `RangeSweepSystem.cs` (Friflo ECS mirror) | `Game/World.cs`, `Game/GameObjects/*` | Yes for batch sweeps | Low (major rewrite; violates transplant model) | Very High | Out of scope (requires ADR/trial) |
| 3 | **Visibility & culling** | `Game/Scenes/GameSceneGpuPrepare.cs` (chunk `GpuWalkMask`/`GpuFullMask`, tight fade steps) | `Game/Scenes/GameScene.ChunkReuse.cs` (`ReusableTiles`, `MouseNearChunk`), `GameScene.cs:623` | Yes (tighter mouse bounds & tile masks) | Yes (fits `GameScene.ChunkReuse.cs`) | Low–Med | Medium (fewer walked tiles per frame) |
| 4 | **Sorting & draw order** | `Uo.Render/TieOrder.cs`, `WorldRenderer.TieOrder.cs`, `TranslucentOrderCache.cs` | `Render/WorldDepthOrder.cs`, `WorldDepthKey.cs`, `WorldDepthPass.cs` | Comparable (GUO Depth World already hardware-depth + sorted ordered pass) | N/A | — | Minimal |
| 5 | **Batching & vertex buffers** | `Uo.Render/WorldRenderer.cs`, `ChunkBaker.cs`, `Renderer.cs` (SDL_GPU via FNA3D) | `Render/DepthWorld/DepthWorldResident.cs`, `OrderedWorldDevice.cs`, `UltimaBatcher2D.cs` | Yes on raw throughput (FNA3D direct) | Partial (Godot `RenderingDevice` owns GPU pipeline) | High | High if draw/upload overhead reduced |
| 6 | **Atlases & uploads** | `Uo.Render/PageResidency.cs`, `StagingSlots.cs`, `UploadContentCache.cs`, `Workers.cs` | `Render/TextureAtlas.cs` (`FlushAll`, whole-page `ImageTexture.Update`), `LandPages.cs` | Yes (bounded upload budget + worker staging) | Partial (Godot `ImageTexture.Update` uploads full page; bounded queue + staging/1024 pages possible) | Med–High | **High** (eliminates 140–200 ms movement hitches) |
| 7 | **Asset loading & caches** | `Game/Map/MapWarmup.cs`, `MapObjectRecycler.cs`, `ChunkPool.cs`, `Map.cs` | `Game/Map/Chunk.cs:139,508`, `Map.cs:120` | Yes (`MapObjectRecycler` + `MapWarmup` prefill + height cache) | Yes (pure C# in `Game/Map/`) | Medium | **High** (cuts chunk-load GC & elevation read spikes) |
| 8 | **Animation** | `ClassicUO.Assets/AnimationsLoader.cs`, `ClassicUO.Ecs/MobileClockSystem.cs` | `Assets/AnimationsLoader.cs:19`, `GameObjects/MobileAnimation.cs` | Minor (pooled buffers, clock sweep) | Yes for pooling | Low–Med | Low–Med |
| 9 | **Lights** | Direct FNA blend state (`BlendState`), pre-compiled shaders | `GameScene.cs:27,461`, `UltimaBatcher2D.cs` (lazy `ShaderMaterial` compile on first night/dungeon) | Yes (no first-use shader stall) | Yes (`lights-only.patch` offscreen 4x4 warmup) | Low | **High** (cut Despise worst frame from 181 ms to 19 ms) |
| 10 | **Text & gumps** | `GameControllerUiCache.cs` (byte-for-byte `RecordedPass` comparison, skips GPU replay when unchanged) | `UltimaBatcher2D.RetainedCanvas.cs`, `RetainedCanvasCommands.cs`, `GameController.cs:1170` | Yes (skips UI GPU work on static frames) | Yes (retain `UiRenderTarget` canvas commands under Depth World) | Medium | Medium (reduces UI CPU/GPU cost on steady frames) |
| 11 | **Network & packets** | `Network/NetClient.cs`, `NetRing.cs` (double-mapped ring buffer), `BufferPool.Rent` in `PacketHandlers/*` | `Network/NetClient.cs`, `CircularBuffer.cs`, `PacketHandlers.cs` | Yes (zero-wrap `NetRing` + pooled packet buffers) | Yes (pure C# / Win32+POSIX P/Invoke) | Medium | Medium (cuts packet-dispatch allocs & spikes) |
| 12 | **Memory & garbage** | `Uo.Buffers/BufferPool.cs`, `STArrayPool.cs`, `LargeBufferPool.cs`, `PooledRefList.cs`, `Gen2Epoch.cs` | Ad-hoc `ArrayPool<T>.Shared` in a few loaders; ~3.3–6.1 KB/frame allocated | **Yes** (0 B/frame steady-state vs ~3.4 KB/frame in GUO) | Yes (pure C#; drop-in `Uo.Buffers` / pooling) | Med | **High** (eliminates per-frame GC pressure) |
| 13 | **Threads** | `Uo.Render/Workers.cs` (`WorkerPool` high/normal queues) | Main-thread decode/upload in `GameController` / `TextureAtlas` | Yes (offloads decode/prep off main thread) | Partial (Godot `RenderingServer`/`ImageTexture` calls stay main-thread; decode/prep can run on workers) | Med–High | High (reduces movement/entry stalls) |
| 14 | **Runtime & build settings** | `.NET 11` (`net11.0`), `NativeAOT` (`x86-64-v3`), `InvariantGlobalization`, `UseSystemResourceKeys` | `godot/GUO/GUO.csproj` (`net8.0`, `LangVersion=latest`, Godot 4.7.2 mono) | Yes (`.NET 11` JIT + PGO/config) | Yes (`GuoNet11=true` opt-in for desktop; Android/Web stay `net9.0`) | Low | Low–Med (+2–3% throughput from `.NET 11`) |

## Next Step

Waiting for the queued worktree headless import to complete, then running the baseline Release profile on an isolated shard to establish GUO's exact frame times, stage breakdown, allocations/frame, and hitch attribution before starting Change #1.
