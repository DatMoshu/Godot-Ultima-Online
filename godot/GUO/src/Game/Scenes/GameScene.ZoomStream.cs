// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): upstream loads every block of the walk range in the frame that first needs it, so a zoom-out
// stalls while hundreds of blocks load and mesh at once. Blocks that only a wider view added load over the next frames
// instead, nearest first, inside a time budget. Everything within the range already shown loads at once, as before,
// and so does the whole range after a jump or a map change. Only the draw waits: game logic asks the map directly.
using System;
using System.Diagnostics;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    /// <summary>A view centre that moves further than this in one frame has jumped, and loads at once.</summary>
    private const int StreamJumpTiles=24;
    /// <summary>Loading time a frame may spend on blocks a wider view added: a share of the last frame, bounded.</summary>
    private const double StreamShare=0.25,StreamLeastMs=4,StreamMostMs=30;

    private int _streamMap=-1,_streamCentreX,_streamCentreY;
    /// <summary>Blocks this far (Chebyshev) from the centre block load at once; further ones are queued.</summary>
    private int _streamCore;
    private int _streamBlockX,_streamBlockY;
    private bool _streaming;
    private long _streamStamp;

    private bool LoadsNow(int blockX,int blockY) =>
        !_streaming || Math.Max(Math.Abs(blockX-_streamBlockX),Math.Abs(blockY-_streamBlockY))<=_streamCore;

    private void StreamZoomedBlocks(Map.Map map,int minX,int minY,int maxX,int maxY)
    {
        long now=Stopwatch.GetTimestamp();
        double lastMs=_streamStamp==0 ? 0 : (now-_streamStamp)*1000.0/Stopwatch.Frequency;
        _streamStamp=now;
        int centreX=(_minTile.X+_maxTile.X)/2,centreY=(_minTile.Y+_maxTile.Y)/2;
        int blockX=centreX>>3,blockY=centreY>>3;
        int reach=Math.Max(Math.Max(blockX-minX,maxX-blockX),Math.Max(blockY-minY,maxY-blockY));
        bool jumped=_streamMap!=_world.MapIndex
            || Math.Max(Math.Abs(centreX-_streamCentreX),Math.Abs(centreY-_streamCentreY))>StreamJumpTiles;
        _streamMap=_world.MapIndex; _streamCentreX=centreX; _streamCentreY=centreY;
        _streamBlockX=blockX; _streamBlockY=blockY;
        // The editor's World view has its own loading (GameScene.Ahead.cs) and checks what it drew.
        _streaming=!jumped && !DrawLoadedBlocksOnly && !Godot.Engine.IsEditorHint() && reach>_streamCore;
        if(!_streaming) { _streamCore=reach; return; }

        long budget=(long)(Math.Clamp(lastMs*StreamShare,StreamLeastMs,StreamMostMs)*Stopwatch.Frequency/1000);
        // Ring by ring outward, so the view fills from the middle; a full ring joins the blocks that load at once.
        for(int ring=_streamCore+1;ring<=reach;ring++)
        {
            for(int y=Math.Max(minY,blockY-ring);y<=Math.Min(maxY,blockY+ring);y++)
            {
                int step=y==blockY-ring || y==blockY+ring ? 1 : 2*ring;
                for(int x=blockX-ring;x<=blockX+ring;x+=step)
                {
                    if(x<minX || x>maxX || map.GetChunk2(x,y,false)!=null) continue;
                    map.GetChunk2(x,y,true);
                    if(Stopwatch.GetTimestamp()-now>budget) return;
                }
            }
            _streamCore=ring;
        }
        _streaming=false;
    }
}
