// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/occlusion/LocalEnclosureGeometry.cs.
using Uohd.Enclosures;

#if GODOT
using GUO.Game.GameObjects;
namespace GUO.Game.Enclosures
#else
using ClassicUO.Game.GameObjects;
namespace ClassicUO.Game.Enclosures
#endif
{
    // Query-only reconstruction from the client's existing map/multi/item inputs. No serialized geometry cache.
    internal static class LocalEnclosureGeometry
    {
        public static EnclosureColumn Read(World world, int x, int y, bool items = true, bool partitionsOnly = false, bool doors = true,
            System.Func<int,int,ColumnInput> owner=null)
        {
            // Filter the gathered copy. The walk excludes both static and placed door leaves.
            var input=ColumnBuilder.Gather(x,y,owner ?? ((xx,yy)=>ReadOwned(world,xx,yy,items)));
            if (input!=null && (partitionsOnly || !doors))
                input.Pieces.RemoveAll(p=>!doors && p.Shape.Class==PieceClass.Door || partitionsOnly &&
                    p.Shape.Class is not (PieceClass.Wall or PieceClass.Door or PieceClass.Opening));
            return input==null?null:ColumnBuilder.Build(input);
        }
        internal static ColumnInput ReadOwned(World world,int x,int y,bool items=true)
        {
            if (world.Map == null || x < 0 || y < 0) { return null; }
            var map = world.Map;
            int width=Client.Game.UO.FileManager.Maps.MapBlocksSize[world.MapIndex,0]*8;
            int height=Client.Game.UO.FileManager.Maps.MapBlocksSize[world.MapIndex,1]*8;
            if(x>=width||y>=height) { return null; }
            int east=System.Math.Min(x+1,width-1),south=System.Math.Min(y+1,height-1);
            var input = new ColumnInput { X=x,Y=y,Land=new LandSurface { NorthWest=map.GetTileZ(x,y),NorthEast=map.GetTileZ(east,y),SouthEast=map.GetTileZ(east,south),SouthWest=map.GetTileZ(x,south) } };
            // A rock shelter's raised cap rocks make its roof and its ring boulders walls (RockShelter).
            int land=map.GetTileZ(x,y);
            bool capped=false;
            for (var obj = map.GetTile(x,y); obj != null; obj = obj.TNext)
                if (obj is Static && RockShelter.RaisedCap(obj.Graphic,obj.Z-land)) { capped=true; break; }
            for (var obj = map.GetTile(x,y); obj != null; obj = obj.TNext)
            {
                if (obj is Land || obj is Mobile || obj is Item item && (!items || item.IsMulti || !item.OnGround)) { continue; }
                var shape = ShapeAdapter.Get(obj.Graphic) ?? (capped && obj is Static ? RockShelter.Shape(obj.Graphic,obj.Z-land,Client.Game.UO.FileManager.TileData.StaticData[obj.Graphic].Height) : null);
                if (shape == null || shape.Class == PieceClass.None || shape.Class == PieceClass.Light) { continue; }
                input.Pieces.Add(new StructuralPiece { X=x,Y=y,Z=obj.Z,Graphic=obj.Graphic,Shape=shape,Roof=shape.Class==PieceClass.Roof,SubX=obj is Item placed?placed.SubX:0,SubY=obj is Item placedY?placedY.SubY:0 });
            }
            // Open door leaves use their actual graphic and offset position; the closed doorway
            // is not seeded from the server's baseline geometry because no such geometry is sent.
            return input;
        }
    }
}
