// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): ADR-0048 reuses the ADR-0039 tile grid for light rays.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using GUO.Game.Map;
using GUO.Renderer.Lights;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    /// <summary>The widest grid, tiles a side: the lights a 4K view shows across the normal zoom range.</summary>
    private const int RtFarSide=384;
    /// <summary>The grid's origin moves in steps this big, so walking refills it rarely.</summary>
    private const int RtStep=32;

    private readonly List<Chunk> _speedGridChunks=new(1024);
    private ulong[] _speedSlotStamps=Array.Empty<ulong>();
    private RealtimeLightField _speedGridOwner;
    private int _speedGridMap;
    private ulong _speedGridHash;
    internal static long SpeedGridBuilds,SpeedGridHits;

    private static ulong MixStamp(ulong hash,int value)=>unchecked((hash^(uint)value)*1099511628211UL);

    // What one loaded map block adds to the light grid: which block it is and what it holds (0 when there is none).
    // Hash uses GeometryStamp (task 2343): alpha/translucency writes bump only ContentStamp. Moving objects change
    // the ObjectsVersion too; that may cause an extra refill but cannot hide a changed wall or upper floor.
    private static ulong ChunkStamp(Chunk chunk)
    {
        if(chunk==null || chunk.IsDestroyed) return 0;
        ulong hash=MixStamp(14695981039346656037UL,LightOpenings.ProbeSlitsTransmit ? 1 : 0);
        hash=MixStamp(MixStamp(MixStamp(hash,RuntimeHelpers.GetHashCode(chunk)),chunk.X),chunk.Y);
        hash=MixStamp(MixStamp(MixStamp(hash,chunk.ObjectsVersion),chunk.Mesh.Land.GeometryStamp),chunk.Mesh.Statics.GeometryStamp);
        return hash|1;
    }

    // The grid stays on the view's centre and widens with the zoom, so the lights a wide view shows are inside it.
    // Its corner moves in RtStep steps; it grows at once and shrinks only when two steps too big, so a wheel rocking
    // across a step does not refill it each notch.
    private (int X,int Y,int Side) SpeedGridWindow()
    {
        int reach=(int)((Camera.Bounds.Width+Camera.Bounds.Height)*Camera.Zoom/88f)+RtMargin;
        int wanted=Math.Min(RtFarSide,(2*reach+RtStep+63)&~63);
        int side=_rtField.Width>=wanted && _rtField.Width-wanted<=64 ? _rtField.Width : wanted;
        var centre=SpeedModeCameraOrigin();
        return ((centre.X-side/2+RtStep/2)&~(RtStep-1),(centre.Y-side/2+RtStep/2)&~(RtStep-1),side);
    }

    // Refills only the map blocks that changed; a new corner or size refills all. True when any cell may have changed.
    private bool BuildSpeedGrid()
    {
        var (ox,oy,side)=SpeedGridWindow();
        int blocks=side>>3;
        bool rebuild=!ReferenceEquals(_speedGridOwner,_rtField) || _speedGridMap!=_world.MapIndex
            || _rtField.OriginX!=ox || _rtField.OriginY!=oy || _rtField.Width!=side || _rtField.Height!=side;
        if(rebuild)
        {
            _rtField.Begin(ox,oy,side,side);
            if(_speedSlotStamps.Length!=blocks*blocks) _speedSlotStamps=new ulong[blocks*blocks];
            else Array.Clear(_speedSlotStamps);
            _speedGridOwner=_rtField; _speedGridMap=_world.MapIndex;
        }
        bool changed=rebuild;
        ulong hash=MixStamp(MixStamp(MixStamp(MixStamp(14695981039346656037UL,_world.MapIndex),ox),oy),side);
        _speedGridChunks.Clear();
        for(int by=0,slot=0;by<blocks;by++)
            for(int bx=0;bx<blocks;bx++,slot++)
            {
                var chunk=_world.Map.GetChunk(ox+bx*8,oy+by*8,false);
                // Past the map's edge the block index wraps to another block; that one is not here.
                if(chunk!=null && (chunk.X!=(ox>>3)+bx || chunk.Y!=(oy>>3)+by)) chunk=null;
                ulong stamp=ChunkStamp(chunk);
                if(stamp!=0) _speedGridChunks.Add(chunk);
                hash=unchecked((hash^stamp)*1099511628211UL);
                if(stamp==_speedSlotStamps[slot]) continue;
                if(!rebuild) _rtField.ClearTiles(ox+bx*8,oy+by*8,8,8);
                if(stamp!=0) FillRealtimeChunk(chunk);
                _speedSlotStamps[slot]=stamp; changed=true;
            }
        if(_speedGridChunks.Count==0) throw new InvalidOperationException("No loaded chunks for lighting.");
        _speedGridHash=hash;
        if(changed) SpeedGridBuilds++; else SpeedGridHits++;
        return changed;
    }
}
