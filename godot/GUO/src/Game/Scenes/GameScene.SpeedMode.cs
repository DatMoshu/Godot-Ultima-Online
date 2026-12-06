// SPDX-License-Identifier: BSD-2-Clause
using Godot;
using System;
using GUO.Configuration;
using GUO.Renderer;
using GUO.Renderer.Lights;
using GUO.Renderer.SpeedMode;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    private SpeedLightFrame _speedLights;
    private Texture2D _speedLightOverride;
#if DEBUG
    internal int SpeedAmbientProbeTerm;
#endif
    internal int SpeedLightOfferCount=>_speedLights?.Count??0;
    internal bool UseSpeedLights=>SpeedModeDebug.Active && _world.InGame
        && !(_world.Player.IsDead && ProfileManager.CurrentProfile.EnableBlackWhiteEffect);
    // Other slice adapters implement these in their own GameScene partial.
    partial void PrepareSpeedLightInputs(SpeedLightFrame frame);
    partial void PrepareSpeedShadowInputs(SpeedLightFrame frame,UltimaBatcher2D batcher,Transform2D matrix);
    partial void DisposeSpeedShadows();
    partial void BindSpeedLightTarget(UltimaBatcher2D batcher,Texture2D lightTarget,Vector4 targetPixelBounds,Vector3 ambient);
    partial void ClearSpeedLightTarget(UltimaBatcher2D batcher);
    private void OnSpeedLightTarget(UltimaBatcher2D batcher,Texture2D lightTarget,Vector4 bounds,Vector3 ambient)
        =>BindSpeedLightTarget(batcher,lightTarget,bounds,ambient);
    private void OnSpeedLightClear(UltimaBatcher2D batcher)=>ClearSpeedLightTarget(batcher);

    // PORT DEVIATION (GUO): ADR-0048. Match the camera's existing walking and
    // peek offsets, then select the integer tile containing its centre.
    // Snapshot once before capture; every consumer gets that same origin.
    private Vector2I SpeedModeCameraOrigin()
    {
        var player=_world.Player;
        var peek=Camera.Offset;
        return Renderer.SpeedMode.SpeedModeBindings.CameraOrigin(player.X,player.Y,
            player.Offset.X,player.Offset.Y,peek.X,peek.Y,Camera.Zoom);
    }

    // PORT DEVIATION (GUO): ADR-0048. Offers are collected by the existing
    // AddLight path; only reach maps are evaluated here, never the full field.
    private void DrawSpeedLights(UltimaBatcher2D batcher,RenderTargets targets,ref Transform2D matrix)
    {
        if(ReferenceEquals(targets.LightOverride,_speedLightOverride)) targets.LightOverride=null;
        targets.SpeedLightBlend=null;
        GuoEffectPolicy.EnhancedShadowsProduced=false; // task 1136: set again only by a prepared frame
        if(!UseSpeedLights || !batcher.CanQueueSpeedLight) { _rtSourceCount=0; return; }
        try
        {
            _rtField ??=new RealtimeLightField();
            long gridStart=System.Diagnostics.Stopwatch.GetTimestamp();
            bool gridChanged=BuildSpeedGrid();
            long reachStart=System.Diagnostics.Stopwatch.GetTimestamp();
            SpeedLightFrame.GridTicks+=reachStart-gridStart;
            _rtField.BeginSpeedReach(gridChanged);
            _rtSources ??=new RealtimeLightField.Source[RtSourceCapacity];
            float level=RealtimeAmbientLevel();
            FilterSpeedWindowLights(RealtimeLightField.OutdoorLampFactor(level));
            _rtSourceCount+=RealtimeLightEffects.Collect(Time.Ticks,_rtSources,_rtSourceCount,
                SpellLighting.Enabled(ProfileManager.CurrentProfile));
#if !PERF_DUMP_CUO
            if (GUO.Host.ShotDump.ShowcaseLights.Count > 0)
            {
                foreach (var sl in GUO.Host.ShotDump.ShowcaseLights)
                {
                    if (_rtSourceCount >= RtSourceCapacity) break;
                    if (_rtSourceWindow != null) _rtSourceWindow[_rtSourceCount] = false;
                    if (_rtSourceLampGraphic != null) _rtSourceLampGraphic[_rtSourceCount] = 0;
                    if (_rtSourceLampDefaultStyle != null) _rtSourceLampDefaultStyle[_rtSourceCount] = false;
                    _rtSources[_rtSourceCount++] = sl;
                }
            }
#endif
#if GUO_LABS
            if (GUO.Labs.Sparks.SparksLab.Active)
            {
                GUO.Labs.Sparks.SparksLab.CaptureSceneLights(_rtSources.AsSpan(0, _rtSourceCount));
                foreach (var sl in GUO.Labs.Sparks.SparksLab.FrameLights)
                {
                    if (_rtSourceCount >= RtSourceCapacity) break;
                    if (_rtSourceWindow != null) _rtSourceWindow[_rtSourceCount] = false;
                    if (_rtSourceLampGraphic != null) _rtSourceLampGraphic[_rtSourceCount] = 0;
                    if (_rtSourceLampDefaultStyle != null) _rtSourceLampDefaultStyle[_rtSourceCount] = false;
                    _rtSources[_rtSourceCount++] = sl;
                }
            }
            if (GUO.Labs.Volumetrics.VolumetricsLab.Active)
            {
                foreach (var sl in GUO.Labs.Volumetrics.VolumetricsLab.FrameLights)
                {
                    if (_rtSourceCount >= RtSourceCapacity) break;
                    if (_rtSourceWindow != null) _rtSourceWindow[_rtSourceCount] = false;
                    if (_rtSourceLampGraphic != null) _rtSourceLampGraphic[_rtSourceCount] = 0;
                    if (_rtSourceLampDefaultStyle != null) _rtSourceLampDefaultStyle[_rtSourceCount] = false;
                    _rtSources[_rtSourceCount++] = sl;
                }
                GUO.Labs.Volumetrics.VolumetricsLab.CaptureSceneLights(_rtSources.AsSpan(0, _rtSourceCount));
            }
            long labsStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _rtSourceCount = GUO.Labs.LightExplorer.LightExplorer.ApplySources(_rtSources, _rtSourceCount,
                RtSourceCapacity, _world.MapIndex, _rtField);
            GUO.Labs.LightExplorer.LightExplorer.CostTicks += System.Diagnostics.Stopwatch.GetTimestamp() - labsStart;
#endif
            _speedLights ??=new SpeedLightFrame { BindLightTarget=OnSpeedLightTarget,ClearLightTarget=OnSpeedLightClear };
            var frame=_speedLights;
            frame.Batcher=batcher;
            frame.LampShadowAtlas=frame.SunMask=default;
            frame.StructuralSunDepth=frame.StructuralSunParameters=default; frame.PhysicalWorld=null;
            frame.StructuralLampDepth=frame.StructuralLampParameters=default;
            frame.ReceiverSurface=default;
            frame.PhysicalShelter=null; frame.WeatherShelterEnabled=false;
            frame.SunShadowStrength=0;
#if DEBUG
            frame.AmbientProbeTerm=SpeedAmbientProbeTerm;
#endif
            frame.RenderInputs=null; frame.RenderPatches=null;
            frame.Count=Math.Min(_rtSourceCount,frame.Lights.Length);
            frame.Origin=batcher.SpeedSurfaceOrigin;
            frame.Soften=Math.Clamp(ProfileManager.CurrentProfile.SpeedModeSoften,0,10);
            float floor=Math.Clamp(ProfileManager.CurrentProfile.SpeedModeNightFloor,0,100)*0.01f;
            SkyLightTerms.EvaluateDayNight(level,floor,out var skyColor,out var sunColor);
            float daylight=Math.Clamp((level-0.35f)/0.65f,0f,1f);
            float localLightScale=1f-0.85f*(daylight*daylight*(3f-2f*daylight));
            frame.SkyAmbientColor=new Vector3(skyColor.X,skyColor.Y,skyColor.Z);
            frame.DirectSunColor=new Vector3(sunColor.X,sunColor.Y,sunColor.Z);
            frame.UseSkySunSplit=true;
            frame.Ambient=frame.SkyAmbientColor+frame.DirectSunColor;
            frame.RoofShare=RealtimeLightField.RoofDaylight+(1-RealtimeLightField.RoofDaylight)*(1-Math.Clamp(level,0,1));
            for(int i=0;i<frame.Count;i++)
            {
                var source=_rtSources[i];
                var reach=_rtField.GetSpeedReach(in source);
                var centre=_rtField.LightOrigin(source.X,source.Y);
                // The same wall standoff as ComputeReach, plus walking offsets.
                source=new RealtimeLightField.Source(source.X,source.Y,source.Z,source.Radius,source.Color,
                    source.OffsetX+centre.X-source.X-0.5f,source.OffsetY+centre.Y-source.Y-0.5f,
                    source.Curve,source.Energy*localLightScale,source.CustomCurve);
                float x=source.X+source.OffsetX+0.5f,y=source.Y+source.OffsetY+0.5f;
                var pixel=matrix*new Vector2((x-y)*22-_offset.X,(x+y)*22-(source.Z+10)*4-_offset.Y);
                float flicker=0.975f+0.025f*MathF.Sin(Time.Ticks*0.006f+source.X*7.13f+source.Y*3.17f);
                frame.Lights[i]=new SpeedLightFrame.Entry { Source=source,Reach=reach,PixelCentre=pixel,
                    PixelRadius=1.6f*source.Radius*22*matrix.X.Length(),Flicker=flicker,ShadowRow=-1 };
            }
            long loopEnd=System.Diagnostics.Stopwatch.GetTimestamp();
            PrepareSpeedLightInputs(frame);
            long lightEnd=System.Diagnostics.Stopwatch.GetTimestamp();
            PrepareSpeedShadowInputs(frame,batcher,matrix);
            long reachEnd=System.Diagnostics.Stopwatch.GetTimestamp();
            SpeedLightFrame.ReachTicks+=reachEnd-reachStart;
            SpeedLightFrame.ReachLoopTicks+=loopEnd-reachStart; SpeedLightFrame.LightInputTicks+=lightEnd-loopEnd; SpeedLightFrame.ShadowInputTicks+=reachEnd-lightEnd;
#if GUO_LABS
            PrepareLightExplorer(frame);
#endif
            _speedLightOverride=batcher.QueueSpeedLight(frame);
            if(_speedLightOverride!=null) { targets.LightOverride=_speedLightOverride; targets.SpeedLightBlend=_darknessBlend; targets.SpeedLightAmbient=frame.Ambient; }
#if GUO_LABS
            // A debug view shows the light buffer itself instead of multiplying it into the world.
            if(_speedLightOverride!=null && frame.LabsView!=0) targets.SpeedLightBlend=LightExplorerViewBlend;
#endif
        }
        catch(Exception error) { GD.PrintErr("[lighting-speed] classic lighting this frame: "+error.Message); }
        finally { _rtSourceCount=0; }
    }
}
