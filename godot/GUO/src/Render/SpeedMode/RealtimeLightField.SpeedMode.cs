// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;

namespace GUO.Renderer.Lights;

// ADR-0048: reuse the existing blocker rays, without accumulating a grid field.
internal sealed partial class RealtimeLightField
{
    internal sealed class SpeedReach
    {
        internal byte[] Pixels;
        internal int Side, Scale, X, Y, Revision;
        /// <summary>The blockers its rays can touch, as computed, and the grid generation they were last seen at.</summary>
        internal ulong Blockers;
        internal int Checked;
        /// <summary>The last frame it was asked for, so a full cache drops what walking has left behind.</summary>
        internal int Used;
        internal float[] Scratch;
        /// <summary>Frames this map has been served after its blockers changed (the budget's starvation guard).</summary>
        internal int StaleFrames,StaleStamp;
    }

    // PORT DEVIATION (GUO): idea from MeesaJarJar fork 495f077. After a grid
    // rebuild, at most this many same-position reach maps are recomputed per
    // frame; the rest keep last frame's map for a few frames instead of
    // spiking one frame. A light that moved or changed size has no map to
    // reuse and always computes at once; a map stale for MaxStaleFrames frames
    // is recomputed regardless of budget, so every map converges.
    internal const int ReachRefreshBudget=2;
    internal const int MaxStaleFrames=6;
    private int _reachRefreshesLeft=ReachRefreshBudget;
    private int _stampedFrame;
    /// <summary>Stale maps served from the previous frame since the last <c>BeginSpeedReach</c>.</summary>
    internal int LastDeferred { get; private set; }
    /// <summary>Cumulative reach maps computed and deferred, for the perf probe.</summary>
    internal static long ReachComputedTotal,ReachDeferredTotal;
    private readonly Dictionary<CacheKey,SpeedReach> _speedReach = new();
    private readonly List<CacheKey> _speedReachIdle = new();
    private int _speedGeneration;
    private int _speedRevision;
    private int[] _speedPrefix=Array.Empty<int>();
    private int[] _speedBlockerDistance=Array.Empty<int>();

    /// <summary>Penumbra half-width per reach sample of distance from the light (0.12 = about 1 tile at 8 tiles).</summary>
    internal const float PenumbraPerSample=0.12f;
    /// <summary>Largest penumbra half-width, tiles.</summary>
    internal const float PenumbraMaxTiles=1.25f;

    // Chebyshev tile distance to the nearest tile holding a blocker or wall line,
    // over the reach map's tiles (0 on such a tile). Capped; O(tiles * 25).
    private void EnsureBlockerDistance(int ox,int oy,int tiles)
    {
        const int cap=4;
        if(_speedBlockerDistance.Length<tiles*tiles) _speedBlockerDistance=new int[tiles*tiles];
        for(int ty=0;ty<tiles;ty++) for(int tx=0;tx<tiles;tx++)
        {
            int best=cap;
            for(int dy=-cap+1;dy<cap && best>0;dy++) for(int dx=-cap+1;dx<cap;dx++)
            {
                int d=Math.Max(Math.Abs(dx),Math.Abs(dy));
                if(d>=best || !HasBlocker(ox+tx+dx,oy+ty+dy)) continue;
                best=d;
            }
            _speedBlockerDistance[ty*tiles+tx]=best;
        }
    }

    private bool HasBlocker(int x,int y)
    {
        if(!Contains(x,y)) return false;
        int i=Index(x,y);
        return _blockTop[i]!=NoBlock || _hTop[i]!=NoBlock || _vTop[i]!=NoBlock;
    }

    /// <summary>Frames a map may go unasked before a full cache drops it.</summary>
    private const int ReachIdleFrames=120;

    internal void BeginSpeedReach(bool blockersChanged=true)
    {
        if(blockersChanged) _speedGeneration++;
        LastComputed=0; LastDeferred=0; _reachRefreshesLeft=ReachRefreshBudget; _stampedFrame++;
        if (_speedReach.Count<=CacheLimit) return;
        foreach(var pair in _speedReach) if(_stampedFrame-pair.Value.Used>ReachIdleFrames) _speedReachIdle.Add(pair.Key);
        foreach(var key in _speedReachIdle) _speedReach.Remove(key);
        _speedReachIdle.Clear();
        if (_speedReach.Count>CacheLimit) _speedReach.Clear();
    }

    // A map depends only on the cells its rays can reach: its window (ComputeReach samples radius tiles each way) and
    // the blocker-distance search three tiles beyond it. Hashing those, not the whole grid, keeps every map that a
    // change elsewhere (a walk, a new block, a far house) cannot have altered.
    private ulong LocalBlockers(int sx,int sy,int radius)
    {
        int r=radius+3;
        ulong h=14695981039346656037UL;
        unchecked {
            for(int y=sy-r;y<=sy+r;y++) for(int x=sx-r;x<=sx+r;x++) {
                if(!Contains(x,y)) { h=(h^ulong.MaxValue)*1099511628211UL; continue; }
                int i=Index(x,y);
                ulong cell=(ushort)_blockTop[i] | (ulong)(ushort)_hTop[i]<<16 | (ulong)(ushort)_vTop[i]<<32 | (ulong)(byte)_groundZ[i]<<48;
                h=(h^cell)*1099511628211UL;
                if(_hTop[i]!=NoBlock) h=(h^BitConverter.SingleToUInt32Bits(_hOff[i]))*1099511628211UL;
                if(_vTop[i]!=NoBlock) h=(h^BitConverter.SingleToUInt32Bits(_vOff[i]))*1099511628211UL;
            }
        }
        return h;
    }

    internal SpeedReach GetSpeedReach(in Source source)
    {
        var key=new CacheKey(in source);
        const int scale=4; // Fixed quarter-tile rays keep a 1/8-tile feather at every zoom.
        int radius=source.Radius+1;
        int side=(radius*2+1)*scale;
        if (!_speedReach.TryGetValue(key,out var reach))
            _speedReach.Add(key,reach=new SpeedReach());
        reach.Used=_stampedFrame;
        ulong blockers=0;
        bool hashed=false;
        if (reach.Pixels!=null && reach.Side==side && reach.X==source.X-radius && reach.Y==source.Y-radius)
        {
            if (reach.Checked!=_speedGeneration)
            {
                blockers=LocalBlockers(source.X,source.Y,radius);
                hashed=true;
                if (blockers==reach.Blockers) reach.Checked=_speedGeneration;
            }
            if (reach.Checked==_speedGeneration) { reach.StaleFrames=0; return reach; }
            if (_reachRefreshesLeft<=0 && reach.StaleFrames<MaxStaleFrames)
            {
                if (reach.StaleStamp!=_stampedFrame) { reach.StaleFrames++; reach.StaleStamp=_stampedFrame; }
                LastDeferred++; ReachDeferredTotal++;
                return reach;
            }
            _reachRefreshesLeft--;
        }
        // ComputeReach leaves its exact binary rays in _scratchVis. Its existing
        // classic blurred result stays private to this cache and is never summed.
        int classicScale=_fineScale;
        var raySource=new Source(source.X,source.Y,source.Z+10,source.Radius,source.Color);
        try { _fineScale=scale; reach.Scratch=ComputeReach(in raySource,reach.Scratch); }
        finally { _fineScale=classicScale; }
        reach.Pixels ??= new byte[side*side*2];
        if (reach.Pixels.Length!=side*side*2) reach.Pixels=new byte[side*side*2];
        int stride=side+1;
        if(_speedPrefix.Length<stride*stride) _speedPrefix=new int[stride*stride];
        Array.Clear(_speedPrefix,0,stride*stride);
        for(int y=0;y<side;y++) {
            int row=0;
            for(int x=0;x<side;x++) {
                row+=_scratchVis[y*side+x]>0f ? 1 : 0;
                _speedPrefix[(y+1)*stride+x+1]=row+_speedPrefix[y*stride+x+1];
            }
        }
        // Penumbra (owner 2026-11-21: no hard light/dark wedges). Each sample
        // averages the exact rays over a box whose half-width grows with its
        // distance from the light and from the nearest blocker tile, so a
        // shadow is sharp where it touches its wall (contact) and widens across
        // the street, and light never bleeds through a wall onto its far face.
        int tiles=side/scale;
        EnsureBlockerDistance(source.X-radius,source.Y-radius,tiles);
        float lightX=(source.X-(source.X-radius)+0.5f)*scale,lightY=(source.Y-(source.Y-radius)+0.5f)*scale;
        for (int y=0;y<side;y++) for(int x=0;x<side;x++)
        {
            int index=y*side+x;
            float dl=MathF.Sqrt((x+0.5f-lightX)*(x+0.5f-lightX)+(y+0.5f-lightY)*(y+0.5f-lightY));
            int db=_speedBlockerDistance[(y/scale)*tiles+x/scale];
            int k=(int)MathF.Round(Math.Min(Math.Min(dl*PenumbraPerSample,db*scale*0.5f),PenumbraMaxTiles*scale));
            int x0=Math.Max(0,x-k),x1=Math.Min(side,x+k+1);
            int y0=Math.Max(0,y-k),y1=Math.Min(side,y+k+1);
            int visible=_speedPrefix[y1*stride+x1]-_speedPrefix[y0*stride+x1]
                -_speedPrefix[y1*stride+x0]+_speedPrefix[y0*stride+x0];
            float soft=k==0 ? (_scratchVis[index]>0f ? 1f : 0f) : visible/(float)((x1-x0)*(y1-y0));
            reach.Pixels[index*2]=(byte)MathF.Round(soft*255f);
            // One tile of support; a summed-area table keeps dilation O(samples).
            x0=Math.Max(0,x-scale); x1=Math.Min(side,x+scale+1);
            y0=Math.Max(0,y-scale); y1=Math.Min(side,y+scale+1);
            int count=_speedPrefix[y1*stride+x1]-_speedPrefix[y0*stride+x1]
                -_speedPrefix[y1*stride+x0]+_speedPrefix[y0*stride+x0];
            reach.Pixels[index*2+1]=count>0 || soft>0f ? (byte)255 : (byte)0;
        }
        reach.Side=side; reach.Scale=scale; reach.X=source.X-radius; reach.Y=source.Y-radius;
        reach.Blockers=hashed ? blockers : LocalBlockers(source.X,source.Y,radius);
        reach.Checked=_speedGeneration; reach.Revision=++_speedRevision; reach.StaleFrames=0;
        LastComputed++; ReachComputedTotal++;
        return reach;
    }
}
