// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): ADR-0048 opt-in scene adapter. Native draw/pick lists unchanged.
using System;
using System.Collections.Generic;
using Godot;
using GUO.Assets;
using GUO.Configuration;
using GUO.Game.GameObjects;
using GUO.Renderer;
using GUO.Renderer.Lights;
using GUO.Renderer.SpeedMode;
using GUO.Renderer.SpeedMode.Shadows;
using GUO.Renderer.SpeedMode.WindowLight;
using GUO.Renderer.SpeedMode.PhysicalWorld;
using N2=System.Numerics.Vector2;
using N3=System.Numerics.Vector3;
using N4=System.Numerics.Vector4;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    private SpeedShadowInputs _speedShadows;
    private sealed class SpeedWindowCandidates { internal int Version=-1; internal readonly List<GameObject> Objects=new(); }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<GUO.Game.Map.Chunk,SpeedWindowCandidates> _speedWindowCandidates=new();
    private ulong _shadowGridHash;
    private static long _physicalWorldIdentityCounter;
    private readonly ulong _physicalWorldIdentity=(ulong)System.Threading.Interlocked.Increment(ref _physicalWorldIdentityCounter);
    private ulong _physicalGeneration;
    internal int SpeedWindowCount=>_speedShadows?.Windows.Count??0;
    internal int SpeedSunStampCount=>_speedShadows?.Sun.Count??0;
    internal string SpeedSunSource { get; private set; }

    // Called after the core has retired its previous ticket and built reaches.
    // The existing profile and validated world clock are read at this seam.
    partial void PrepareSpeedShadowInputs(SpeedLightFrame frame,UltimaBatcher2D batcher,Transform2D matrix)
    {
        var profile=ProfileManager.CurrentProfile;
        int lamps=profile.SpeedModeLampShadows;
        bool sun=profile.SpeedModeSunShadows,windows=profile.SpeedModeWindowLight;
        _speedShadows??=new SpeedShadowInputs();
        var inputs=_speedShadows; inputs.Begin();
        inputs.LampCount=frame.Count; inputs.Requested=Math.Clamp(lamps,0,10); inputs.SunEnabled=sun;
        inputs.ShelterEnabled=frame.WeatherShelterEnabled=profile.SpeedModeWeather;
        inputs.Viewer=new N3(_world.Player.X,_world.Player.Y,_world.Player.Z);
        for(int i=0;i<frame.Count;i++) {
            var s=frame.Lights[i].Source;
            inputs.Lamps[i]=new ShadowLamp(new N3(s.X+s.OffsetX+.5f,s.Y+s.OffsetY+.5f,s.Z+10),s.Radius,(uint)i);
        }
        ref var tiles=ref Client.Game.UO.FileManager.TileData.StaticData;
        long t0=System.Diagnostics.Stopwatch.GetTimestamp();
        // The reach snapshot already has stable chunk membership/content stamps.
        // Rebuild from source, never aggregate BlockTop (which includes trees).
        // The walls serve the lamp shadows nearest the viewer, so they cover the grid's middle only: a zoomed-out
        // grid would otherwise upload four times the cells on every change.
        int wallSide=Math.Min(_rtField.Width,RtMaxSide);
        int wallX=_rtField.OriginX+((_rtField.Width-wallSide)>>4<<3),wallY=_rtField.OriginY+((_rtField.Height-wallSide)>>4<<3);
        ulong wallHash=MixStamp(MixStamp(MixStamp(14695981039346656037UL,wallX),wallY),wallSide);
        bool InWalls(GUO.Game.Map.Chunk chunk) => chunk.X*8>=wallX && chunk.Y*8>=wallY
            && chunk.X*8<wallX+wallSide && chunk.Y*8<wallY+wallSide;
        foreach(var chunk in _speedGridChunks) if(InWalls(chunk)) wallHash=unchecked((wallHash^ShadowBlock(chunk).Walls)*1099511628211UL);
        if(_shadowGridHash!=wallHash || inputs.Grid.Width==0) {
            inputs.Grid.Begin(wallX,wallY,wallSide,wallSide);
            foreach(var chunk in _speedGridChunks) if(InWalls(chunk)) for(int y=0;y<8;y++) for(int x=0;x<8;x++) {
                bool foliage=false;
                for(var o=chunk.Tiles[x,y];o!=null;o=o.TNext)
                    if(o is Static or Multi && o.Graphic<tiles.Length && tiles[o.Graphic].IsFoliage) foliage=true;
                for(var o=chunk.Tiles[x,y];o!=null;o=o.TNext) {
                    if(o is not (Static or Multi) || o.Graphic>=tiles.Length) continue;
                    ref var data=ref tiles[o.Graphic];
                    // An arrow slit is flagged Window but casts like solid masonry (LightOpenings).
                    var flags=LightOpenings.TransmissionFlags(o.Graphic,data.Flags);
                    if(!WallShadowGrid.Accepts(flags,data.Height,data.Name,foliage)) continue;
                    WallFaces faces=data.IsWall ? WallFaces.For(o.Graphic) : default;
                    if(faces.Count==0) inputs.Grid.AddBlocker(o.X,o.Y,o.Z+data.Height,flags,data.Height,data.Name,foliage);
                    else {
                        inputs.Grid.AddEdge(o.X,o.Y,faces.First.AlongX,faces.First.Offset,o.Z+data.Height);
                        if(faces.Count>1) inputs.Grid.AddEdge(o.X,o.Y,faces.Second.AlongX,faces.Second.Offset,o.Z+data.Height);
                    }
                }
            }
            _shadowGridHash=wallHash;
        }
        long t1=System.Diagnostics.Stopwatch.GetTimestamp(); SpeedLightFrame.ShadowGridTicks+=t1-t0;
        // Validated packet0x5B wins; otherwise use the named brightness
        // approximation. Never derive server time from the PC clock.
#if GUO_LABS
        var sky=GUO.Labs.LightingClock.LightingTestClock.Resolve(profile,_world.ShardClock,RealtimeAmbientLevel(),Time.Ticks);
#else
        var sky=SunShadowProjection.Resolve(_world.ShardClock,RealtimeAmbientLevel(),Time.Ticks);
#endif
        SpeedSunSource=sky.Source;
        frame.SunShadowStrength=sun ? sky.Strength : 0;
        {
            N2 h=sky.Direction.LengthSquared()>1e-6f ? N2.Normalize(sky.Direction) : new N2(0,1);
            N3 s=N3.Normalize(new N3(-h.X,-h.Y,1f/MathF.Max(0.25f,sky.Length)));
            frame.SunDirection=new Vector3(s.X,s.Y,s.Z);
        }
#if GUO_LABS
        frame.LightingStudy=new Vector4(-sky.Direction.X,-sky.Direction.Y,
            RealtimeAmbientLevel(),GUO.Labs.LightingStudy.LightingStudy.Enabled ? 1 : 0);
#endif
        bool sparksActive = false;
#if GUO_LABS
        sparksActive = GUO.Labs.Sparks.SparksLab.Active;
#endif
        if(sun && sky.Strength>0 || inputs.Requested>0 && frame.Count>0 || inputs.ShelterEnabled || sparksActive) {
            // Physical source is independent of visible chunks and roof cutaways.
            // Keep a bounded, chunk-aligned region around the current viewer.
            int x=(_world.Player.X>>3)*8-24,y=(_world.Player.Y>>3)*8-24;
            inputs.PhysicalWorld=CaptureSpeedPhysicalWorld(_physicalWorldIdentity,++_physicalGeneration,
                new PhysicalRect(x,y,PhysicalWorldBuilder.MaxSide,PhysicalWorldBuilder.MaxSide));
            if(sun && sky.Strength>0) inputs.PhysicalSun=PhysicalSunProjection.Create(inputs.PhysicalWorld,
                new N2(frame.Origin.X,frame.Origin.Y),sky.Direction,sky.Length,sky.Strength);
        }
#if GUO_LABS
        if(sparksActive) {
            GUO.Labs.Sparks.SparksLab.CaptureSnapshot(inputs.PhysicalWorld);
            GUO.Labs.Sparks.SparksLab.CaptureCamera(matrix,new Vector2(_offset.X,_offset.Y),Camera.Bounds.Width,Camera.Bounds.Height);
        }
        if(GUO.Labs.Volumetrics.VolumetricsLab.Active) {
            GUO.Labs.Volumetrics.VolumetricsLab.CaptureCamera(matrix,new Vector2(_offset.X,_offset.Y),Camera.Bounds.Width,Camera.Bounds.Height);
        }
#endif
        long t2=System.Diagnostics.Stopwatch.GetTimestamp(); SpeedLightFrame.ShadowPhysicalTicks+=t2-t1;
        N2 ray=sky.Direction;
        Vector2 direction=new(ray.X-ray.Y,ray.X+ray.Y);
        direction=direction.Normalized();
        Transform2D view=matrix;
        Span<int> selected=stackalloc int[10];
        int selectedCount=PolarShadowGeometry.Select(inputs.Lamps.AsSpan(0,frame.Count),inputs.Viewer,inputs.Requested,selected);
        if(selectedCount>0 && inputs.PhysicalWorld!=null) {
            int structuralCount=Math.Min(selectedCount,StructuralLampDepthRd.MaxLamps);
            inputs.PhysicalLampCount=structuralCount;
            for(int i=0;i<structuralCount;i++) {
                inputs.PhysicalLamps[i]=PhysicalLampProjection.Create(inputs.PhysicalWorld,inputs.Lamps[selected[i]],
                    new N2(frame.Origin.X,frame.Origin.Y),selected[i],faceResolution:i<2?192:128);
            }
        }
        // Window light. The objects that can be windows change only when a chunk's contents do
        // (Chunk.ObjectsVersion), so each chunk keeps its short list in tile order and the frame
        // walks that instead of every object on every visible tile. What changes per frame (roof
        // cut-away, visibility, the view) is still checked per frame.
        if(windows) foreach(var chunk in _visibleChunks) {
            if(chunk==null || chunk.IsDestroyed) continue;
            var cached=_speedWindowCandidates.GetOrCreateValue(chunk);
            if(cached.Version!=chunk.ObjectsVersion) {
                cached.Objects.Clear();
                for(int y=0;y<8;y++) for(int x=0;x<8;x++) for(var obj=chunk.Tiles[x,y];obj!=null;obj=obj.TNext) {
                    // Mobile silhouettes come from the completed native draw below.
                    if(obj is Mobile) continue;
                    if(obj is not (Static or Multi or Item) || obj.Graphic>=tiles.Length) continue;
                    if(WindowLightTable.BuiltIn.ContainsKey(obj.Graphic)
                        || (tiles[obj.Graphic].IsWindow && LightOpenings.TransmissionFlags(obj.Graphic,tiles[obj.Graphic].Flags).HasFlag(TileFlag.Window)))
                        cached.Objects.Add(obj);
                }
                cached.Version=chunk.ObjectsVersion;
            }
            foreach(var obj in cached.Objects) {
                if(!obj.AllowedToDraw || obj.Z>=_maxZ || _world.RoofPeeling.ShouldPeel(obj)) continue;
                WindowLightTable.BuiltIn.TryGetValue(obj.Graphic,out var opening);
                if(SpeedWindowVerify && opening!=null) _speedWindowSeen.Add(obj);
                CollectSpeedWindow(inputs,opening,obj,ray,view);
            }
        }
        if(SpeedWindowVerify && windows) VerifySpeedWindowCandidates(ref tiles);
        long t3=System.Diagnostics.Stopwatch.GetTimestamp(); SpeedLightFrame.ShadowWindowTicks+=t3-t2;
        CollectSpeedStaticShadows(inputs,batcher,view,direction,sky.Length,sky.Strength);
        long t4=System.Diagnostics.Stopwatch.GetTimestamp(); SpeedLightFrame.ShadowStaticTicks+=t4-t3;
        CollectSpeedMobileShadows(inputs,batcher,view,direction,sky.Length,sky.Strength,selected[..selectedCount]);
        SpeedLightFrame.ShadowMobileTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-t4;
        // PORT DEVIATION (GUO): task 1136. Enhanced shadows exist this frame only with a sun shadow
        // (strength > 0) or a selected lamp shadow; at night with no lamp in reach there are none.
        GuoEffectPolicy.EnhancedShadowsProduced=(sun && sky.Strength>0) || selectedCount>0;
        frame.RenderInputs = SpeedLightFrame.TimestampObserver == null ? inputs.RenderCallback
            : (rd, f) => { inputs.RenderCallback(rd, f); SpeedLightFrame.TimestampObserver?.Invoke(rd); };
        frame.RenderPatches=inputs.PatchCallback; frame.ReleaseInputs=inputs.ReleaseCallback;
    }

    // Probe-only check (GUO_SPEED_WINDOW_VERIFY=1): the cached candidates must name the same
    // objects, in the same order, as the full tile scan they replace.
    internal static readonly bool SpeedWindowVerify=System.Environment.GetEnvironmentVariable("GUO_SPEED_WINDOW_VERIFY")=="1";
    internal static long SpeedWindowVerifyFrames,SpeedWindowVerifyMismatches,SpeedWindowVerifyObjects;
    private readonly List<GameObject> _speedWindowSeen=new();
    private void VerifySpeedWindowCandidates(ref StaticTiles[] tiles)
    {
        int at=0; bool same=true;
        foreach(var chunk in _visibleChunks) {
            if(chunk==null || chunk.IsDestroyed) continue;
            for(int y=0;y<8;y++) for(int x=0;x<8;x++) for(var obj=chunk.Tiles[x,y];obj!=null;obj=obj.TNext) {
                if(!obj.AllowedToDraw || obj.Z>=_maxZ || _world.RoofPeeling.ShouldPeel(obj)) continue;
                if(obj is Mobile) continue;
                if(obj is not (Static or Multi or Item) || obj.Graphic>=tiles.Length) continue;
                if(!WindowLightTable.BuiltIn.ContainsKey(obj.Graphic)) continue;
                if(at>=_speedWindowSeen.Count || !ReferenceEquals(_speedWindowSeen[at],obj)) same=false;
                at++;
            }
        }
        if(at!=_speedWindowSeen.Count) same=false;
        SpeedWindowVerifyFrames++; SpeedWindowVerifyObjects+=at; if(!same) SpeedWindowVerifyMismatches++;
        _speedWindowSeen.Clear();
    }

    partial void DisposeSpeedShadows()
    {
        var inputs=_speedShadows;
        GuoEffectPolicy.EnhancedShadowsProduced=false;
        _speedShadows=null;
        _shadowGridHash=0;
        // Same queue discipline as OrderedWorldCapture.Dispose: outstanding
        // render callbacks retain the captured inputs until they have retired.
        // Release is idempotent with the core light target's ReleaseInputs.
        if(inputs!=null) RenderingServer.CallOnRenderThread(Callable.From(inputs.Release));
    }

    private void CollectSpeedWindow(SpeedShadowInputs inputs,WindowOpening opening,GameObject obj,N2 ray,Transform2D view)
    {
        if(inputs.Windows.Count>=4096 || (opening!=null && opening.Shape==OpeningShape.None)) return;
        var faces=WallFaces.For(obj.Graphic);
        if(faces.Count==0) return;
        for(int i=0;i<faces.Count;i++) {
            var face=i==0 ? faces.First : faces.Second;
            N2 tangent=face.AlongX ? N2.UnitX : N2.UnitY;
            N2 normal=face.AlongX ? N2.UnitY : N2.UnitX;
            for(int side=0;side<2;side++) {
                float sign=side==0 ? 1 : -1;
                N2 inward=normal*sign;
                N2 origin=new N2(obj.X,obj.Y)+(face.AlongX ? new N2(.5f,face.Offset) : new N2(face.Offset,.5f));
                N2 inside=origin+inward*.6f,outside=origin-inward*.6f;
                bool covered=_rtField.IsRoofed((int)MathF.Floor(inside.X),(int)MathF.Floor(inside.Y));
                bool open=!_rtField.IsRoofed((int)MathF.Floor(outside.X),(int)MathF.Floor(outside.Y));
                float z=_rtField.GroundZ((int)MathF.Floor(inside.X),(int)MathF.Floor(inside.Y));
                float level=RealtimeAmbientLevel();
                if(covered && open && level<=0.65f) {
                    N2 outward=-inward;
                    float outZ=_rtField.GroundZ((int)MathF.Floor(outside.X),(int)MathF.Floor(outside.Y));
                    N2 sOrigin=origin-tangent*0.45f, sDepth=outward*1.45f, sWidth=tangent*0.9f;
                    Vector2 slo=new(float.MaxValue,float.MaxValue), shi=new(float.MinValue,float.MinValue);
                    for(int c=0;c<4;c++) {
                        N2 sp=sOrigin+sWidth*(c&1)+sDepth*((c>>1)&1);
                        Vector2 px=view*new Vector2((sp.X-sp.Y)*22-_offset.X,(sp.X+sp.Y)*22-outZ*4-_offset.Y);
                        slo=slo.Min(px); shi=shi.Max(px);
                    }
                    if(inputs.Windows.Count<4096 && WindowLightPatch.TryCreateNightSpill(origin,outZ,tangent,outward,
                        covered,open,level,new N4(slo.X-2,slo.Y-2,shi.X+2,shi.Y+2),out var spill))
                        inputs.Windows.Add(spill);

                    Vector2 flo=new(float.MaxValue,float.MaxValue), fhi=new(float.MinValue,float.MinValue);
                    for(int c=0;c<2;c++) for(int u=0;u<2;u++) {
                        N2 fp=origin+tangent*(c==0 ? -0.4f : 0.4f);
                        Vector2 px=view*new Vector2((fp.X-fp.Y)*22-_offset.X,(fp.X+fp.Y)*22-(obj.Z+u*20)*4-_offset.Y);
                        flo=flo.Min(px); fhi=fhi.Max(px);
                    }
                    if(inputs.Windows.Count<4096 && WindowLightPatch.TryCreateNightFacade(origin,obj.Z,face.AlongX,
                        covered,open,level,new N4(flo.X-2,flo.Y-2,fhi.X+2,fhi.Y+2),out var facade))
                        inputs.Windows.Add(facade);
                }
                if(opening==null || !opening.TryProject(origin,tangent,inward,ray,out N2 width,out N2 depth)) continue;
                origin-=width*.5f;
                Vector2 lo=new(float.MaxValue,float.MaxValue),hi=new(float.MinValue,float.MinValue);
                for(int corner=0;corner<4;corner++) for(int upright=0;upright<2;upright++) {
                    N2 p=origin+width*(corner&1)+depth*((corner>>1)&1);
                    Vector2 pixel=view*new Vector2((p.X-p.Y)*22-_offset.X,(p.X+p.Y)*22-(z+upright*4)*4-_offset.Y);
                    lo=lo.Min(pixel); hi=hi.Max(pixel);
                }
                if(WindowLightPatch.TryCreate(opening,origin,z,tangent,inward,ray,covered,open,RealtimeAmbientLevel(),
                    new N4(lo.X-1,lo.Y-1,hi.X+1,hi.Y+1),new N4(1,.88f,.65f,1),out var patch)) {
                    inputs.Windows.Add(patch);
                    N2 paneCentre=origin+width*.5f;
                    Vector2 source=view*new Vector2((paneCentre.X-paneCentre.Y)*22-_offset.X,(paneCentre.X+paneCentre.Y)*22-z*4-_offset.Y);
                    if(inputs.Rays.Count<WindowRayPatch.Limit && WindowRayPatch.TryCreate(patch,source,inputs.SunEnabled,covered,open,out var shaft))
                        inputs.Rays.Add(shaft);
                }
            }
        }
    }
}
