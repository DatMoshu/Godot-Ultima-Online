// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/worldmodels/roofs/WorldGableFill.cs.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Uohd.World;

#if GODOT
using GUO.Game.GameObjects;
namespace GUO.Game.WorldModels
{
#else
using ClassicUO.Game.GameObjects;
namespace ClassicUO.Game.WorldModels
{
#endif
    // The shared gable/eave fill (Uohd.World.GableFill) of a placed wall: the physical solid
    // between an outer wall's crown and the roofs over it. 3D lighting stops light with it in
    // every view, and the 2:1 and perspective views draw its faces (WorldModelRoofSupport); both
    // servers' physics build the same solid. It does not depend on peeling or view cuts.
    internal static class WorldGableFill
    {
        private sealed class Entry
        {
            internal GableFillResult Result;
            internal int Structure=-1,X,Y,Z;
            internal ulong Area;
            internal bool ShapesLoaded;
        }
        private static readonly ConditionalWeakTable<GameObject,Entry> Cached=new();
        private static readonly GableFill Fills=new();
        private static readonly Action<int,int,List<FillPiece>> Read=ReadTile;
        private static World _world;

        // The fill reads the wall's column, roofs up to RoofTileReach + 1 tiles away and the
        // canopy test two tiles across: a change in those chunks rebuilds it.
        private static int Reach => Math.Max(3,Shapes.RoofTileReach+1);

        internal static GableFillResult For(GameObject obj)
        {
            if(!Shapes.Loaded||obj.IsDestroyed||obj is not (Static or Multi or Item { OnGround:true,IsMulti:false })) return null;
            if(!GableFill.Fillable(Shapes.GetStructure(obj.Graphic))) return null;
            var entry=Cached.GetOrCreateValue(obj);
            int now=GameObject.StructureRevision;
            bool same=entry.X==obj.X&&entry.Y==obj.Y&&entry.Z==obj.Z&&entry.ShapesLoaded==Shapes.Loaded&&entry.Structure!=-1;
            if(same&&entry.Structure==now) return entry.Result;
            ulong area=AreaOf(obj);
            if(same&&entry.Area==area) { entry.Structure=now;return entry.Result; }
            _world=obj.World;
            try { entry.Result=Fills.Get(new FillPiece(obj.Graphic,obj.X,obj.Y,obj.Z),Read); }
            finally { _world=null; }
            entry.X=obj.X;entry.Y=obj.Y;entry.Z=obj.Z;entry.ShapesLoaded=Shapes.Loaded;entry.Structure=now;entry.Area=area;
            return entry.Result;
        }

        private static ulong AreaOf(GameObject obj)
        {
            int reach=Reach;
            return obj.World.Map?.StructureArea(obj.X-reach,obj.Y-reach,obj.X+reach,obj.Y+reach)??0;
        }

        private static void ReadTile(int x,int y,List<FillPiece> output)
        {
            var map=_world?.Map;
            if(map==null||x<0||y<0) return;
            for(var obj=map.GetTile(x,y,false);obj!=null;obj=obj.TNext)
            {
                if(obj is Land land) { output.Add(new FillPiece(FillPiece.Land,x,y,land.IsStretched?land.AverageZ:land.Z));continue; }
                if(obj.IsDestroyed||obj is not (Static or Multi or Item { OnGround:true,IsMulti:false })) continue;
                output.Add(new FillPiece(obj.Graphic,x,y,obj.Z));
            }
        }
    }
}
