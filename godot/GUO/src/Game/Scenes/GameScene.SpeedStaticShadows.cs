// SPDX-License-Identifier: BSD-2-Clause
// PORT DEVIATION (GUO): ADR-0048 reads the completed native static geometry.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using GUO.Game.GameObjects;
using GUO.Renderer;
using GUO.Renderer.Lights;
using GUO.Renderer.SpeedMode.Shadows;

namespace GUO.Game.Scenes;

internal partial class RenderLists
{
    internal GameObject SpeedShadowStatic(int group)
    {
        int index=group-1;
        return (uint)index<(uint)_world.Count && _world[index].Object is Static or Multi or Item
            ? _world[index].Object : null;
    }
}

internal partial class GameScene
{
    // What the shadows read of one map block, recomputed only when its objects or its mesh change. Casters: the
    // statics that could cast a sun shadow (art and tiledata), in tile order; a wide view of thousands of blocks
    // walks these short lists instead of every tile every frame, with the per-frame visibility checks on each.
    // Walls: a hash of the statics and multi parts the lamp-shadow wall grid is built from, so a mobile stepping
    // about leaves that grid as it is.
    private sealed class SpeedShadowBlock
    {
        internal int Version=-1,Geometry=-1,X=-1,Y=-1;
        internal bool Slits;
        internal ulong Walls;
        internal readonly List<GameObject> Casters=new();
    }
    private readonly ConditionalWeakTable<GUO.Game.Map.Chunk,SpeedShadowBlock> _speedShadowBlocks=new();
    private readonly NativeStaticShadow _speedStaticContact=new();
    internal int SpeedStaticQuadCount { get; private set; }
    internal Action<GameObject,NativeShadowQuad,Vector2,bool> SpeedStaticShadowObserver;

    private void CollectSpeedStaticShadows(SpeedShadowInputs inputs,UltimaBatcher2D batcher,
        Transform2D view,Vector2 direction,float length,float strength)
    {
        SpeedStaticQuadCount=0;
        var capture=batcher.OrderedWorldProbe;
        if(!inputs.SunEnabled || capture==null || !capture.CanAttachSpeedLight) return;
        var tiles=Client.Game.UO.FileManager.TileData.StaticData;
        bool Eligible(GameObject obj) {
            if(obj is not (Static or Multi or Item) || obj.IsDestroyed || !obj.AllowedToDraw || obj.Z>=_maxZ || _world.RoofPeeling.ShouldPeel(obj) || obj.Graphic>=tiles.Length) return false;
            ref var data=ref Client.Game.UO.FileManager.TileData.StaticData[obj.Graphic];
            return SunShadowProjection.Eligible(data.Flags,data.Height);
        }
        void Add(GameObject owner,NativeShadowQuad quad,bool resident) {
            if(!_speedStaticContact.TryContact(quad,out var contact)) return;
            var used=quad;
            // Physical cover, not the roof-draw toggle. A cover at or above the
            // camera's max Z is the existing visibility slice and is left whole.
            short cover=_rtField.CoverZ(owner.X,owner.Y);
            if(cover!=RealtimeLightField.NoBlock && cover<_maxZ && owner.Z<cover) {
                float yCut=contact.Y-(cover-owner.Z)*4f;
                if(!quad.TryKeepAbove(yCut,out used)) return;
            }
            float top=Math.Min(Math.Min(used.A.Y,used.B.Y),Math.Min(used.C.Y,(used.B+used.C-used.A).Y));
            float height=Math.Max(1,contact.Y-top);
            inputs.Sun.Add(used.Project(contact,direction*length,height,strength,view) with { ReceiverZ=owner.Z });
            SpeedStaticQuadCount++;
            SpeedStaticShadowObserver?.Invoke(owner,quad,contact,resident);
        }
        int count=capture.BeginSpeedShadowRead();
        try {
            var inverse=view.AffineInverse();
            for(int i=0;i<count;i++) {
                var owner=_renderLists.SpeedShadowStatic(capture.SpeedShadowGroup(i));
                if(Eligible(owner) && capture.ReadSpeedShadowQuad(i,inverse,out var quad)) Add(owner,quad,false);
            }
            // Resident statics bypass the ordered occurrence array. Use their
            // exact native mesh/visibility, with the same integer camera offset.
            // CanAttachSpeedLight guarantees resident transaction admission.
            var offset=new Vector2(-_offset.X,-_offset.Y);
            foreach(var chunk in _meshChunks) {
                if(chunk==null || chunk.IsDestroyed || chunk.Mesh==null) continue;
                var layer=chunk.Mesh.Statics;
                foreach(var owner in ShadowBlock(chunk).Casters) {
                    int index=owner.MeshSpriteIndex;
                    if(!owner.InChunkMesh || owner.Z>_maxGroundZ || (uint)index>=(uint)layer.Count || !layer.Visible[index]
                        || !Eligible(owner)) continue;
                    Add(owner,NativeStaticShadow.FromMesh(layer.Textures[index],layer.Vertices[index],offset),true);
                }
            }
        }
        finally { capture.EndSpeedShadowRead(); }
    }

    private SpeedShadowBlock ShadowBlock(GUO.Game.Map.Chunk chunk)
    {
        var cached=_speedShadowBlocks.GetOrCreateValue(chunk);
        int geometry=chunk.Mesh.Statics.GeometryStamp;
        bool slits=LightOpenings.ProbeSlitsTransmit;
        if(cached.Version==chunk.ObjectsVersion && cached.Geometry==geometry && cached.X==chunk.X && cached.Y==chunk.Y
            && cached.Slits==slits) return cached;
        var tiles=Client.Game.UO.FileManager.TileData.StaticData;
        cached.Casters.Clear();
        ulong walls=MixStamp(MixStamp(MixStamp(14695981039346656037UL,slits ? 1 : 0),chunk.X),chunk.Y);
        for(int y=0;y<8;y++) for(int x=0;x<8;x++)
            for(var obj=chunk.Tiles[x,y];obj!=null;obj=obj.TNext) {
                if(obj is Static or Multi) walls=MixStamp(MixStamp(MixStamp(walls,obj.Graphic),(x<<3)|y),obj.Z);
                if(obj is Static or Multi or Item && obj.Graphic<tiles.Length
                    && SunShadowProjection.Eligible(tiles[obj.Graphic].Flags,tiles[obj.Graphic].Height))
                    cached.Casters.Add(obj);
            }
        cached.Walls=walls;
        cached.Version=chunk.ObjectsVersion; cached.Geometry=geometry; cached.X=chunk.X; cached.Y=chunk.Y; cached.Slits=slits;
        return cached;
    }
}
