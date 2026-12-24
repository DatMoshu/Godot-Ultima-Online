// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/worldmodels/roofs/WorldModelMasonryJoins.Courses.cs.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Uohd.WorldModels;

#if GODOT
using GUO.Game.GameObjects;
using GUO.Game.Movement;
namespace GUO.Game.WorldModels;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Color = GUO.Compat.Color;
#else
using Microsoft.Xna.Framework;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Movement;
namespace ClassicUO.Game.WorldModels;
#endif

internal static partial class WorldModelMasonryJoins
{
    internal static WorldModel PlaceCourse(GameObject obj, WorldModel source)
    {
        bool south=ArchitecturalPlacement.CourseFacesSouth(obj.Graphic);
        // A doorway can remove the supporting home tile. Continue its wall
        // plane along the run, without borrowing a perpendicular wall.
        var columns=new ClientColumnSource(obj.World);
        var filter=default(ModelBearing);
        WorldModel bearing=null;
        if(ArchitecturalPlacement.TryFindCourseBearing(ref columns,ClientColumnSource.Place(obj),ref filter,out var found))
            WorldModelRenderer.TryGetGraphicGeometry((ushort)found.Graphic,out bearing);
        var course = bearing == null ? source : AlignToBearing(source, bearing, south);
        return obj.Graphic is 0x0199 or 0x019A && WorldModelArchOpening.TryGet(obj, out var courseOpening)
            ? WorldModelRoofSupport.CutArchCourse(course, courseOpening, revealZ: 2.75f) : course;
    }

    private struct ModelBearing : IBearingModelFilter
    {
        public bool IsBearing(int graphic, bool south) =>
            WorldModelRenderer.TryGetGraphicGeometry((ushort)graphic, out var model) && Bearing(model, south);
    }

    private static bool Bearing(WorldModel m,bool south)
    {
        Bounds(m.Vertices,south,out float lo,out float hi,out float runLo,out float runHi);
        return ArchitecturalPlacement.IsBearingSection(lo,hi,runLo,runHi);
    }
    private static void Bounds(WorldModel.Vertex[] vertices,bool south,out float lo,out float hi,out float runLo,out float runHi)
    {
        lo=runLo=float.MaxValue;hi=runHi=float.MinValue;
        foreach(var v in vertices){float c=south?v.Position.Y:v.Position.X,r=south?v.Position.X:v.Position.Y;lo=Math.Min(lo,c);hi=Math.Max(hi,c);runLo=Math.Min(runLo,r);runHi=Math.Max(runHi,r);}
    }
    internal static WorldModel AlignToBearing(WorldModel source,WorldModel bearing,bool south)
    {
        if(!Bearing(bearing,south))return source;
        Bounds(source.Vertices,south,out float lo,out _,out _,out _);Bounds(bearing.Vertices,south,out float target,out _,out _,out _);
        if(!ArchitecturalPlacement.TryBearingShift(lo,target,out float delta))return source;
        var vertices=(WorldModel.Vertex[])source.Vertices.Clone();
        for(int i=0;i<vertices.Length;i++){var v=vertices[i];var p=v.Position;if(south)p.Y+=delta;else p.X+=delta;vertices[i]=v with{Position=p};}
        return new WorldModel(vertices,source.Indices,source.Page,source.ExactTile);
    }
    // Pieces are stacked at their tiledata height, but many walls and courses were fitted a little
    // shorter (2.75 for a 3-high brick course). Between two of them the lit room behind showed
    // through as a line of dots. A flat top is raised to the height the next piece stands at.
    private const float FitShortfall = 1;

    internal static void CloseTop(WorldModel.Vertex[] vertices, int height)
    {
        float top = float.MinValue;
        foreach (var v in vertices) top = Math.Max(top, v.Position.Z);
        if (top >= height || height - top > FitShortfall
            || !Array.Exists(vertices, v => v.Position.Z == top && v.Normal.Z > .9f)) return;
        for (int i = 0; i < vertices.Length; i++)
            if (vertices[i].Position.Z == top)
            {
                var p = vertices[i].Position;
                p.Z = height;
                vertices[i] = vertices[i] with { Position = p };
            }
    }

    internal static bool Contains(ushort graphic) => graphic is
        0x0197 or 0x0198 or 0x0199 or 0x019A or 0x01B1 or 0x01B2 or 0x01B3 or 0x01B4;

    internal static void Apply(ushort graphic, WorldModel.Vertex[] vertices)
    {
        if (vertices.Length == 0) return;
        if (!Contains(graphic))
        {
            var data = Client.Game?.UO?.FileManager?.TileData?.StaticData;
            if (data != null && graphic < data.Length && data[graphic].IsWall) CloseTop(vertices, data[graphic].Height);
            return;
        }
        bool south = graphic is 0x0197 or 0x0199 or 0x01B1 or 0x01B3;
        float offset = graphic is 0x0199 or 0x019A ? 0 : 12;
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var v in vertices) { lo=Vector3.Min(lo,v.Position); hi=Vector3.Max(hi,v.Position); }
        float crossLo=south?lo.Y:lo.X, crossSize=south?hi.Y-lo.Y:hi.X-lo.X;
        float height=hi.Z-lo.Z;
        if (crossSize<=0 || height<=0) return;
        Vector3 scale=south?new(1,10/crossSize,3/height):new(10/crossSize,1,3/height);
        for(int i=0;i<vertices.Length;i++)
        {
            var v=vertices[i];var p=v.Position;
            if(south)p.Y=offset+(p.Y-crossLo)*scale.Y;
            else p.X=offset+(p.X-crossLo)*scale.X;
            p.Z=(p.Z-lo.Z)*scale.Z;
            var n=v.Normal/scale;if(n.LengthSquared()>0)n=Vector3.Normalize(n);
            vertices[i]=v with { Position=p,Normal=n };
        }
    }

}
