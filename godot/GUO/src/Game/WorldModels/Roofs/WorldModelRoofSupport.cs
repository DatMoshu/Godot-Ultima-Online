// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/worldmodels/roofs/WorldModelRoofSupport.cs.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Uohd.Enclosures;
using Uohd.World;

#if GODOT
using GUO.Game.GameObjects;
namespace GUO.Game.WorldModels
{
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Color = GUO.Compat.Color;
using Matrix = System.Numerics.Matrix4x4;
#else
using ClassicUO.Game.GameObjects;
using Microsoft.Xna.Framework;
namespace ClassicUO.Game.WorldModels
{
#endif
    // Presentation faces closing an exposed cutaway from the existing wall crown
    // to the retained roof underside. Map/enclosure and physical roof blockers
    // remain the original geometry, independent of the cutaway's visibility.
    internal static partial class WorldModelRoofSupport
    {
        internal readonly record struct Cover(WorldModel Model,Vector3 Offset);
        private sealed partial class Cache
        {
            internal WorldModel Source,Result,Extra;
            internal bool OwnsGable;
            internal long Structure;
            internal ulong Area;
            internal int X,Y,Z;
            internal (int RoofCut, int Peel, int Cutaway) Visibility;
            internal bool ShapesLoaded,RegisterRoofs;
            // The filler material, kept apart from the fill: see MaterialCached.
            internal Material Material;
            internal WorldModel MaterialSource;
            internal ulong MaterialArea;
            internal int MaterialX,MaterialY,MaterialZ;
        }
        private static readonly ConditionalWeakTable<GameObject,Cache> Cached=new();

        // A roof further above a wall's top than this belongs to another storey.
        private const int RoofReach=24;
        private const int RunReach=12;
        // Material selection walks the connected wall run and reads the roofs around its end.
        internal static int ContextTileReach => Math.Max(RunReach + 1,
            Math.Max(Shapes.GeometryTileReach + 2, Shapes.RoofTileReach + 1));
        // Z per model unit along a wall's run above which the roof over it slopes along the wall
        // (a roof rises 3 Z a 22-unit tile: .14); an eave along the wall is level.
        private const float SlopedRun=.05f;

        private static bool Matches(Cache cache,GameObject wall) =>
            cache.Visibility==VisibilityFor(wall)&&cache.ShapesLoaded==Shapes.Loaded
            &&cache.X==wall.X&&cache.Y==wall.Y&&cache.Z==wall.Z&&cache.RegisterRoofs==RoofRegistration.Enabled
            &&SameStructure(cache,wall);

        // What the fill reads: the wall's column, roofs within GeometryTileReach + 1 tiles and its
        // run up to RunReach tiles along it, all inside the chunks AreaOf covers. The global
        // StructureRevision moves whenever anything joins any tile (map blocks streaming in at
        // the edge of the 3D camera's reach, while walking), which made every wall in view build
        // its fill again: only a change in those chunks does now.
        private static bool SameStructure(Cache cache,GameObject wall)
        {
            int now=GameObject.StructureRevision;
            if(cache.Structure==now) return true;
            if(cache.Area!=AreaOf(wall)) return false;
            cache.Structure=now;
            return true;
        }

        private static ulong AreaOf(GameObject wall)
        {
            int reach=ContextTileReach;
            return wall.World.Map?.StructureArea(wall.X-reach,wall.Y-reach,wall.X+reach,wall.Y+reach)??0;
        }

        private static void Stamp(Cache cache,GameObject wall)
        {
            cache.Structure=GameObject.StructureRevision;cache.Area=AreaOf(wall);cache.ShapesLoaded=Shapes.Loaded;
            cache.RegisterRoofs=RoofRegistration.Enabled;
        }

        // The fill drawn now: a cache left from another state (a wall no longer kept, another view) is
        // not drawn and does not count.
        internal static int SupportTriangles(GameObject wall)
        {
            if(!Filling||!Cached.TryGetValue(wall,out var cache)||!Matches(cache,wall)) return 0;
            return ((cache.Extra?.Indices.Length??0)+Math.Max(0,(cache.Result?.Indices.Length??0)-(cache.Source?.Indices.Length??0)))/3;
        }

        internal static WorldModel SupportFor(GameObject wall)
        {
            if(!Filling) return null;
            return Cached.TryGetValue(wall,out var cache)&&Matches(cache,wall)?cache.Extra:null;
        }

        private static (Vector2 Min,Vector2 Max) Bounds(WorldModel model)
        {
            var min=new Vector2(float.PositiveInfinity);var max=new Vector2(float.NegativeInfinity);
            foreach(var v in model.Vertices)
            { var p=new Vector2(v.Position.X,v.Position.Y);min=Vector2.Min(min,p);max=Vector2.Max(max,p); }
            return (min,max);
        }

        internal static WorldModel FillOnly(WorldModel material,IReadOnlyList<Cover> roofs)
        {
            var filled=Extend(material,roofs);
            int count=filled.Indices.Length-material.Indices.Length;
            if(count==0) return null;
            var indices=new ushort[count];Array.Copy(filled.Indices,material.Indices.Length,indices,0,count);
            return new WorldModel(filled.Vertices,indices,material.Page);
        }

        internal static WorldModel FitToRoof(GameObject wall, WorldModel source)
        {
            if(!IsWallClass(ShapeOf(wall.Graphic))) return source;
            var cache=Cached.GetOrCreateValue(wall);
            if(cache.Source==source&&Matches(cache,wall)) return cache.Result;
            cache.Visibility=VisibilityFor(wall);
            cache.Source=source;Stamp(cache,wall);
            cache.X=wall.X;cache.Y=wall.Y;cache.Z=wall.Z;
            cache.Extra=null;cache.OwnsGable=false;
            return cache.Result=FillTo(wall,source,cache);
        }
        private static readonly Dictionary<ushort,StructuralShape> ShapeCache=new();
        private static StructuralShape ShapeOf(ushort graphic)
        {
            // Shapes load after the world appears: only cache what was found.
            if(!ShapeCache.TryGetValue(graphic,out var shape)&&(shape=ShapeAdapter.Get(graphic))!=null) ShapeCache[graphic]=shape;
            return shape;
        }
        internal static bool IsWallPiece(ushort graphic) => IsWallClass(ShapeOf(graphic));
        private static bool IsWallClass(StructuralShape shape) => shape?.Class is
            PieceClass.Wall or PieceClass.LowWall or PieceClass.Opening or PieceClass.SeeThrough;
        private static bool IsWindow(GameObject obj,StructuralShape shape) => shape?.Class is PieceClass.Opening or PieceClass.SeeThrough
            ||Client.Game.UO.FileManager.TileData.StaticData[obj.Graphic].IsWindow;
        // A walkable floor piece (boards, flagstones): a surface that is not a wall, stair or roof.
        private static bool IsFloor(GameObject obj)
        {
            var data=Client.Game.UO.FileManager.TileData.StaticData[obj.Graphic];
            return data.IsSurface&&!data.IsWall&&!data.IsRoof&&data.Height<=3&&!IsWallClass(ShapeOf(obj.Graphic));
        }
        private static int HeightOf(GameObject obj) => Client.Game.UO.FileManager.TileData.StaticData[obj.Graphic].Height;
        private static bool Structural(GameObject obj) => !obj.IsDestroyed&&obj is Static or Multi or Item { OnGround:true,IsMulti:false };

        // Shared gable fill owns eligibility and roof membership. Visible faces
        // stand on the placed wall model and stop at drawn mesh undersides;
        // peeled, cut or hidden roofs leave the wall its own height.
        private static WorldModel FillTo(GameObject wall,WorldModel source,Cache cache)
        {
            var map=wall.World.Map;
            if(HiddenPiece(wall)||source.Vertices.Length==0) return source;
            // A piece under a floor is its foundation or a doorway step: the space above it is walked
            // through, so it never grows to the roof. A doorway with its door open or gone was
            // bricked up to the eave by its 5-high stone step (1555,1663, Britain).
            if(UnderFloor(wall)) return source;
            // A chimney rises through the roof by design: it is never cut at the roof's underside.
            // Where the roof was authored around it, leaving its tile's eave out, the eave is
            // closed from the matching pieces on either side (ChimneyEave).
            if(IsChimney(wall.Graphic))
            {
                cache.Extra=ChimneyEave(wall);
                return source;
            }
            // Nothing of a wall or a gable course rises through a drawn roof that spans it: classic
            // courses were set under the roof as the classic view draws it, and some stand above the
            // roof where the 3D views put it (RoofRegistration).
            var roofBase = IsLogCourse(wall.Graphic) ? LogCrownBase(wall) : wall;
            var visible=VisibleRoofs(wall,roofBase);
            if (visible.Count != 0 && TryLogCrown(wall, source, visible, cache, roofBase) is { } logs)
                return logs;
            if (IsFinishedCourse(wall.Graphic)
                && TryFinishedCourse(wall, source, visible, cache))
                return Empty(source);
            if(visible.Count!=0&&IsCourse(wall))
            {
                // Gable courses of the building's own wall material read as a band of strips beside
                // the walls: the wall below continues up through them instead (StackTo), and over a
                // doorway the lowest course carries the building's wall up. Courses of another
                // material are the building's own visible element and stay.
                var under=FullWallUnder(wall);
                if (under != null)
                {
                    if (!SameName(under, wall)) return StackTo(wall, source, visible, cache);
                    // A wall below whose reach stops short of the roof does not grow to it: the
                    // course stays the column's top and closes up to the roof itself (the King's Men
                    // Theater's 10-high brick under its gable roofs, 25 above the wall below).
                    // Nor does a jamb, cut for its door's frame (JambUnderCourses).
                    // Nor does a wall with a window or another piece standing on it among the courses
                    // (1584,1567, Britain: brick courses laid over a window on the wall below).
                    var reached = VisibleRoofs(under, under);
                    if (JambUnderCourses(under) || !TopOfColumn(under, true) || reached.Count == 0
                        || RoofSections(source, reached, 0, out _, out _, out _).Count == 0)
                        return StackTo(wall, source, visible, cache);
                    // The wall below takes over where it grows to the roof. Keep the placed
                    // course outside that span, including parapets beside small tower roofs.
                    return KeepUncoveredCourse(source, visible, wall);
                }
                // Over a doorway: the lowest course carries the building's full wall when that wall's
                // model shares the course's texture page (one mesh); otherwise the courses stay.
                // A course standing on the floor is not over one: the stone plinth under an arcade's
                // arches and open bays (1632,1559, Britain), replaced by a wall cut to the roof
                // spans, was gone wherever no roof covered it.
                var stack=StackBase(wall);
                var material=MaterialCached(wall,source,cache);
                if(!OverOpening(stack)||material.Graphic==0||Client.Game.UO.FileManager.TileData.StaticData[material.Graphic].Height<=CourseHeight
                    ||!SameName(material.Graphic,wall.Graphic)||material.Model.Page!=source.Page) return StackTo(wall,source,visible,cache);
                return stack==wall?StackTo(wall,source,visible,cache,material.Model):Empty(source);
            }
            return StackTo(wall,source,visible,cache);
        }

        internal static bool IsChimney(ushort graphic) => string.Equals(
            Client.Game.UO.FileManager.TileData.StaticData[graphic].Name?.Trim(), "chimney", StringComparison.OrdinalIgnoreCase);

        // The roof piece missing from a chimney's tile: a copy of the drawn roof pieces on both
        // sides of it (same graphic and height, so one plane runs through), placed on the tile, in
        // the wall's model space. The lowest chimney piece of the column carries it, once.
        private static WorldModel ChimneyEave(GameObject chimney)
        {
            var map=chimney.World.Map;
            int top=chimney.Z+HeightOf(chimney);
            for(var o=map.GetTile(chimney.X,chimney.Y,false);o!=null;o=o.TNext)
            {
                if(o==chimney||!Structural(o)) continue;
                if(IsChimney(o.Graphic)&&(o.Z<chimney.Z||o.Z==chimney.Z&&o.Graphic<chimney.Graphic)) return null;
                if(ShapeOf(o.Graphic)?.Class==PieceClass.Roof&&o.Z<=top&&o.Z+HeightOf(o)>=chimney.Z-RoofReach) return null; // the tile has its roof
            }
            GameObject Donor(int x,int y,GameObject like)
            {
                for(var o=map.GetTile(x,y,false);o!=null;o=o.TNext)
                    if(Structural(o)&&ShapeOf(o.Graphic)?.Class==PieceClass.Roof&&o.Z<=top&&o.Z>=chimney.Z-ChimneyEaveDrop
                        &&(like==null||o.Graphic==like.Graphic&&o.Z==like.Z)
                        &&!HiddenRoof(o)) return o;
                return null;
            }
            foreach(var (dx,dy) in new[]{(0,1),(1,0)})
            {
                var before=Donor(chimney.X-dx,chimney.Y-dy,null);
                if(before==null||Donor(chimney.X+dx,chimney.Y+dy,before) is not { } after) continue;
                if(!WorldModelRenderer.TryGetLightGeometry(before,out var roof)||roof.Vertices.Length==0) continue;
                float registered=RoofRegistration.Of(before)*22;
                var shift=new Vector3(registered,registered,before.Z+RoofRegistration.PitchLift(before)-chimney.Z);
                var vertices=Array.ConvertAll(roof.Vertices,v=>v with { Position=v.Position+shift });
                return new WorldModel(vertices,roof.Indices,roof.Page,roof.ExactTile);
            }
            return null;
        }
        // How far below a chimney piece's base the roof it stands in may lie (an eave under a stack).
        private const int ChimneyEaveDrop=10;

        // Map courses are placed at integer Z increments. Their sprite-fit meshes
        // can be shorter (2.5 for a 3-Z plank) or include a shaded coping. Neither
        // the gaps nor the individual caps belong inside a filled gable.
        // Only straight courses participate. Corners, freestanding parapets and
        // cutaways retain the placed mesh. Log crowns have their own run chart.
        internal static (ushort South, ushort East, float Bottom, float Height) CourseFinish(ushort graphic)
            => graphic switch
            {
                0x0018 or 0x0019 => (0x0007, 0x0008, 4, 12),
                0x0031 or 0x0032 => (0x001C, 0x001B, 2, 16),
                0x0055 or 0x0056 => (0x0034, 0x0035, 2, 16),
                0x0078 or 0x0079 => (0x0058, 0x0057, 2, 16),
                0x00C1 or 0x00C2 => (0x00A8, 0x00A7, 4, 12),
                0x00DD or 0x00DE or 0x00E6 or 0x00E7 => (0x00C8, 0x00C9, 2, 16),
                0x0125 or 0x0126 => (0x00F9, 0x00FA, 4, 12),
                0x0197 or 0x0198 => (0x0160, 0x015F, 2, 14),
                0x0199 or 0x019A or >= 0x01B1 and <= 0x01B4 => (0x0159, 0x015A, 2, 10),
                0x01C8 or 0x01C9 => (0x01B8, 0x01B7, 3, 12),
                0x01E9 or 0x01EA => (0x01D0, 0x01D1, 2, 16),
                0x020B or 0x020C => (0x0203, 0x0204, 4, 12),
                0x02A5 or 0x02A6 => (0x0292, 0x0293, 4, 12),
                _ => default
            };

        private static bool IsFinishedCourse(ushort graphic) => WorldModelPlaster.IsGableCourse(graphic)
            || CourseFinish(graphic).Height > 0;

        // One surface owns a stack of the building's plain gable courses. The
        // decorative cornice and the actual wall and arch below keep their art.
        private static bool TryFinishedCourse(GameObject wall, WorldModel source, List<Cover> visible, Cache cache)
        {
            // A course over another of the stack goes only when the stack's lowest course draws
            // the surface. Where that one cannot (over a doorway or window, under a narrower roof
            // span), each course keeps its own piece: emptied anyway, they left the gable over
            // the door open (3739,1206, Britain).
            if (CourseBelow(wall) is { } below)
            {
                while (CourseBelow(below) is { } lower) below = lower;
                return FinishedOwner(below) != null;
            }
            if (visible.Count == 0 || FinishedSurface(wall, source, visible) is not { Indices.Length: > 0 } extra) return false;
            cache.Extra = extra;
            cache.OwnsGable = true;
            return true;
        }

        // Query the lowest course's actual result, even when the upper course
        // renders first or is placed higher than the roof's anchor.
        private static WorldModel FinishedOwner(GameObject course)
        {
            if (!WorldModelRenderer.TryGetLightGeometry(course, out var model)) return null;
            FitToRoof(course, model);
            return Cached.TryGetValue(course, out var cache) && cache.OwnsGable ? model : null;
        }

        // Trinsic alternates narrow and broad sandstone in the same stack.
        internal static ushort CourseStack(ushort graphic) => graphic switch
        {
            0x0197 or 0x0199 or 0x01B3 => 0x01B1,
            0x0198 or 0x019A or 0x01B4 => 0x01B2,
            _ => graphic
        };

        private static GameObject CourseBelow(GameObject wall)
        {
            for (var candidate = wall.World.Map.GetTile(wall.X, wall.Y, false); candidate != null; candidate = candidate.TNext)
                if (Structural(candidate) && CourseStack(candidate.Graphic) == CourseStack(wall.Graphic)
                    && candidate.Z < wall.Z && candidate.Z == wall.Z - HeightOf(candidate)
                    && !HiddenPiece(candidate))
                    return candidate;
            return null;
        }

        private static bool FinishedSections(GameObject wall, WorldModel source, List<Cover> visible, out List<RoofSection> sections,
            out bool alongY, out float low, out float high, out Material finish)
        {
            finish = default;
            if (visible.Count == 0)
            {
                sections = new List<RoofSection>();
                alongY = false;
                low = high = 0;
                return false;
            }
            sections = RoofSections(source, visible, 0, out alongY, out low, out high);
            bool plaster = WorldModelPlaster.IsGableCourse(wall.Graphic);
            if (sections.Count == 0 || !plaster && !sections.Exists(section => Math.Abs(section.Slope) > SlopedRun))
                return false;
            if (!plaster) finish = NativeFinish(wall.Graphic, alongY);
            return plaster || finish.Model != null;
        }

        // The surface a stack's lowest finished course draws for the whole stack, or null.
        private static WorldModel FinishedSurface(GameObject wall, WorldModel source, List<Cover> visible)
        {
            if (!FinishedSections(wall, source, visible, out var sections, out bool alongY, out float low, out float high, out var finish))
                return null;
            // Thin plank courses are placement markers. Continue both faces
            // of the actual boards below, including the strip above a window.
            if (wall.Graphic is 0x00C1 or 0x00C2)
            {
                for (var below = wall.World.Map.GetTile(wall.X, wall.Y, false); below != null; below = below.TNext)
                {
                    if (!Structural(below) || below.Z + 20 != wall.Z || !PlankWall(below.Graphic, alongY)
                        || HiddenPiece(below) || !WorldModelRenderer.TryGetLightGeometry(below, out var boards)) continue;
                    source = boards;
                    finish = PlankFinish(boards, below.Graphic);
                    break;
                }
            }
            var extra = GableSurface(wall, source, 0, sections, alongY, low, high, finish);
            if (extra == null) return null;
            if (WorldModelArchOpening.TryGet(wall, out var arch) && FaceMap.Find(finish.Model, 1) is { } masonry)
            {
                var cut = CutArchCourse(extra, arch);
                var triangles = new List<WorldModel.Vertex>(cut.Vertices);
                var reveal = new List<WorldModel.Vertex>();
                foreach (var (a, az, b, bz) in arch.Segments())
                    if (Math.Min(az, bz) >= WorldModelArchOpening.CourseBase - .001f)
                        arch.Reveal(reveal, masonry, a, az, b, bz, WorldModelArchOpening.CourseBase);
                foreach (var vertex in ClipBy(WorldModelArchOpening.Mesh(reveal, cut.Page), sections, alongY, low, high).Vertices)
                    triangles.Add(vertex);
                extra = WorldModelArchOpening.Mesh(triangles, cut.Page);
            }
            return extra;
        }

        internal static WorldModel CutArchCourse(WorldModel model, WorldModelArchOpening arch, float? revealZ = null)
        {
            var segments = new List<(float U0, float Z0, float U1, float Z1)>(arch.Segments());
            if (segments.Count == 0 || !arch.CrossesCourse) return model;
            float end = segments[^1].U1;
            if (end < 22) segments.Add((end, 0, 22, 0)); // stone over the right pillar
            var vertices = new List<WorldModel.Vertex>();
            for (int i = 0; i < model.Indices.Length; i += 3)
            {
                var triangle = new List<WorldModel.Vertex> { model.Vertices[model.Indices[i]],
                    model.Vertices[model.Indices[i + 1]], model.Vertices[model.Indices[i + 2]] };
                foreach (var (a, az, b, bz) in segments)
                {
                    var piece = Clip(Clip(triangle, v => arch.Run(v.Position) - a), v => b - arch.Run(v.Position));
                    float slope = (bz - az) / (b - a);
                    piece = Clip(piece, v => v.Position.Z + WorldModelArchOpening.CourseBase
                        - az - slope * (arch.Run(v.Position) - a));
                    for (int j = 1; j + 1 < piece.Count; j++)
                    {
                        var p = piece[0]; var q = piece[j]; var r = piece[j + 1];
                        if (Vector3.Cross(q.Position - p.Position, r.Position - p.Position).LengthSquared() < 1e-8f) continue;
                        vertices.Add(p); vertices.Add(q); vertices.Add(r);
                    }
                }
            }
            if (revealZ is { } sample && FaceMap.Find(model, 1) is { } finish)
                foreach (var (a, az, b, bz) in segments)
                    if (Math.Min(az, bz) >= WorldModelArchOpening.CourseBase - .001f)
                        arch.Reveal(vertices, finish, a, az, b, bz, WorldModelArchOpening.CourseBase, sample);
            return WorldModelArchOpening.Mesh(vertices, model.Page);
        }

        private static Material NativeFinish(ushort graphic, bool alongY)
        {
            var course = CourseFinish(graphic);
            if (course.Height > 0)
                return Get(alongY ? course.East : course.South, course.Bottom, course.Height);
            // Interior bands of the original wall charts. These measured Z
            // intervals exclude the painted trim and preserve native UV scale.
            return graphic switch
            {
                0x0007 or 0x0008 or 0x000B or 0x000C or 0x000D or 0x000E or 0x000F
                    => Get(alongY ? (ushort)0x0008 : (ushort)0x0007, 4, 12),
                >= 0x0046 and <= 0x0049
                    => Get(alongY ? (ushort)0x0035 : (ushort)0x0034, 0, 20),
                >= 0x00B9 and <= 0x00BC
                    => Get(alongY ? (ushort)0x00A7 : (ushort)0x00A8, 4, 12),
                0x0162 or 0x0163
                    => Get(alongY ? (ushort)0x015F : (ushort)0x0160, 2, 14),
                0x0159 or 0x015A or 0x0165 or 0x0166 or >= 0x016C and <= 0x0170
                    => Get(alongY ? (ushort)0x015A : (ushort)0x0159, 2, 10),
                _ => default
            };

            static Material Get(ushort graphic, float bottom, float height)
                => WorldModelRenderer.TryGetGraphicGeometry(graphic, out var model)
                    ? new Material(model, bottom, height, graphic) : default;
        }

        // Several of the log walls include end grain on the other axis. Use the wall's
        // registered bearing instead of guessing it from that corner-shaped mesh's bounds.
        private static ushort LogBearing(ushort graphic) => graphic switch
        {
            0x0091 or 0x0094 or 0x0096 or 0x0099 or 0x00A3 or 0x00A5 => 0x0094,
            0x0092 or 0x0095 or 0x0097 or 0x0098 or 0x00A2 or 0x00A4 => 0x0095,
            _ => 0
        };

        private static bool IsLogCourse(ushort graphic) => graphic is >= 0x00A2 and <= 0x00A5;

        private static readonly ConditionalWeakTable<WorldModel, WorldModel> RegisteredLogPlates = new();
        private static readonly ConditionalWeakTable<WorldModel, Dictionary<(ushort Graphic, int Phase), WorldModel>> StraightLogWalls = new();

        internal static bool TryGetLogWall(GameObject obj, ushort graphic, out WorldModel model)
        {
            model = null;
            if (graphic is < 0x0091 or > 0x0099 or 0x0093 || !TryGetLogPlate(graphic, out var plate)) return false;
            bool alongY = LogBearing(graphic) == 0x0094;
            int phase = (alongY ? obj.Y : obj.X) % LogChartPeriodInTiles;
            var variants = StraightLogWalls.GetValue(plate, static _ => new());
            if (variants.TryGetValue((graphic, phase), out model)) return model != null;

            var bounds = Bounds(plate);
            float min = alongY ? bounds.Min.X : bounds.Min.Y;
            float max = alongY ? bounds.Max.X : bounds.Max.Y;
            bool endsInPost = graphic is 0x0096 or 0x0097;
            model = WorldModelLogCabin.Build(plate, alongY, min, max, phase, graphic is 0x0098 or 0x0099, endsInPost);
            if (model != null && endsInPost)
                model = AddLogPost(model, alongY, (min + max) * .5f);
            variants[(graphic, phase)] = model;
            return model != null;
        }

        private static bool TryGetLogPlate(ushort graphic, out WorldModel plate)
        {
            ushort bearing = LogBearing(graphic);
            plate = null;
            if (bearing == 0 || !WorldModelRenderer.TryGetGraphicGeometry(bearing, out var model)) return false;
            if (bearing == 0x0094) plate = model;
            else plate = RegisteredLogPlates.GetValue(model, south =>
            {
                // The straight south donor stops a unit short of the facade used by the
                // placed south walls, windows and posts. Keep its inner face registered.
                float face = Bounds(south).Max.Y;
                var vertices = Array.ConvertAll(south.Vertices, v => Math.Abs(v.Position.Y - face) < .001f
                    ? v with { Position = v.Position with { Y = 22 } } : v);
                return new WorldModel(vertices, south.Indices, south.Page, south.ExactTile);
            });
            return true;
        }

        private static WorldModel AddLogPost(WorldModel wall, bool alongY, float wallCenter)
        {
            if (!WorldModelRenderer.TryGetGraphicGeometry(0x0093, out var post) || post.Page != wall.Page)
                return null;
            var axis = alongY ? Vector3.UnitX : Vector3.UnitY;
            float Across(Vector2 p) => alongY ? p.X : p.Y;
            var postBounds = Bounds(post);
            float postCenter = (Across(postBounds.Min) + Across(postBounds.Max)) * .5f;
            var postVertices = Array.ConvertAll(post.Vertices, v =>
            {
                float cross = Vector3.Dot(v.Position, axis);
                // Give the upright a small relief so it stays clear of the wall faces.
                float offset = wallCenter - postCenter + (cross - postCenter) * .1f;
                return v with { Position = v.Position + axis * offset };
            });
            return AppendSamePage(wall, new WorldModel(postVertices, post.Indices, post.Page));
        }

        // Stay inside the opaque part of the projected log face. The
        // 24-unit mirror cycle realigns with a 22-unit tile every 12 tiles.
        internal const float LogChartStart = 5, LogChartEnd = 16;
        internal const float LogChartWidth = 12;
        internal const int LogChartPeriodInTiles = 12;

        internal static float LogChartRun(float worldRun)
        {
            int strip = (int)MathF.Floor(worldRun / LogChartWidth);
            float run = worldRun - strip * LogChartWidth;
            return LogChartStart + ((strip & 1) == 0 ? run : LogChartWidth - run) * ((LogChartEnd - LogChartStart) / LogChartWidth);
        }

        private static GameObject LogCrownBase(GameObject course)
        {
            var bottom = course;
            ushort bearing = LogBearing(course.Graphic);
            // Placed heights determine which strips touch, even when their meshes overlap.
            var column = course.World.Map.GetTile(course.X, course.Y, false);
            while (IsLogCourse(bottom.Graphic))
            {
                GameObject next = null;
                for (var candidate = column; candidate != null; candidate = candidate.TNext)
                    if (candidate.Z < bottom.Z && Structural(candidate) && LogBearing(candidate.Graphic) == bearing
                        && candidate.Z + HeightOf(candidate) >= bottom.Z - 1 && (next == null || candidate.Z > next.Z)
                        && !HiddenPiece(candidate))
                        next = candidate;
                if (next == null || !IsLogCourse(next.Graphic) && !TopOfColumn(next, true, bearing)) break;
                bottom = next;
            }
            return bottom;
        }

        private static WorldModel TryLogCrown(GameObject wall, WorldModel source, List<Cover> visible, Cache cache,
            GameObject owner)
        {
            ushort bearing = LogBearing(wall.Graphic);
            if (!TryGetLogPlate(wall.Graphic, out var plate)) return null;
            // The projected ends contain the source log outline and end grain. Sample the
            // opaque interior of the broad faces on both sides of the wall.
            var finish = new Material(plate, 4, 12, bearing);

            bool course = IsLogCourse(wall.Graphic);
            float crown = course ? 0 : HeightOf(wall);
            float ownerCrown = owner.Z - wall.Z + (IsLogCourse(owner.Graphic) ? 0 : HeightOf(owner));
            var sections = RoofSections(plate, visible, ownerCrown, out bool alongY, out float low, out float high);
            if (sections.Count == 0) return source;
            var clipped = ClipBy(source, sections, alongY, low, high);

            if (owner != wall) return ClipBy(source, sections, alongY, low, high, RoofSpan.Uncovered);
            if (!course && !TopOfColumn(wall, true, bearing)) return clipped;

            var extra = GableSurface(wall, plate, crown, sections, alongY, low, high, finish, coveredOnly: true);
            if (course && extra is { Indices.Length: > 0 })
                clipped = ClipBy(source, sections, alongY, low, high, RoofSpan.Uncovered);

            if (!course)
            {
                int span = OpeningSpan(wall, alongY, bearing);
                var axis = alongY ? Vector3.UnitY : Vector3.UnitX;
                for (int tile = 1; tile <= span; tile++)
                {
                    var offset = axis * (22 * tile);
                    var shifted = Shift(plate, offset);
                    var under = RoofSections(shifted, visible, crown, out _, out float start, out float end);
                    var lintel = GableSurface(wall, shifted, crown, under, alongY, start, end, finish,
                        coveredOnly: true, chartTileOffset: tile);
                    if (lintel is { Indices.Length: > 0 }) extra = extra == null ? lintel : AppendSamePage(extra, lintel);
                }
            }
            cache.Extra = extra;
            return clipped;
        }

        internal static bool PlankWall(ushort graphic, bool alongY) =>
            alongY ? graphic is 0x00A7 or 0x00B9 or 0x00BB : graphic is 0x00A8 or 0x00BA or 0x00BC;

        // The sprite's last fraction of a Z includes the dark top edge.
        // Meet on the last clean row and reflect down the board at native
        // scale, stopping above any window frame.
        internal const float PlankJoin = 19.25f;
        internal static Material PlankFinish(WorldModel boards, ushort graphic)
        {
            float bottom = graphic is 0x00A7 or 0x00A8 ? 4 : 15;
            return new Material(boards, bottom, PlankJoin - bottom, graphic, JoinBoards: true);
        }

        internal static WorldModel JoinPlankCrown(WorldModel model, WorldModel source, bool? alongY)
        {
            var vertices = (WorldModel.Vertex[])model.Vertices.Clone();
            // L corners have two perpendicular runs, with separate atlas charts.
            if (alongY != false) Join(true);
            if (alongY != true) Join(false);
            return new WorldModel(vertices, model.Indices, model.Page, model.ExactTile);

            void Join(bool axisY)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    if (FaceMap.Find(source, side, axisY) is not { } chart) continue;
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        var v = vertices[i];
                        // KeepAbove clips the copy slightly inside the original.
                        // Its lower vertices must use the same chart as its top.
                        if (v.Position.Z < 20 - ProfileOverlap - .001f || (axisY ? v.Normal.X : v.Normal.Y) * side < .9f) continue;
                        float run = axisY ? v.Position.Y : v.Position.X;
                        var sample = chart.Vertex(v.Position, v.Normal, run, PlankJoin - Math.Abs(v.Position.Z - 20));
                        if (alongY.HasValue || (sample.Role == v.Role && (axisY ? v.Position.X : v.Position.Y) > 0))
                            vertices[i] = v with { UV = sample.UV };
                    }
                }
            }
        }

        private static WorldModel GableSurface(GameObject wall, WorldModel source, float crown,
            List<RoofSection> sections, bool alongY, float low, float high, Material finish = default,
            bool coveredOnly = false, int chartTileOffset = 0)
        {
            bool native = finish.Model != null;
            var bounds = Bounds(source);
            float thickness = alongY ? bounds.Max.X - bounds.Min.X : bounds.Max.Y - bounds.Min.Y;
            if (sections.Count == 0 || high - low < 21.9f || thickness < 1 || thickness > (native ? 12 : 8))
                return null;

            float roof = crown;
            foreach (var section in sections) roof = Math.Max(roof, Math.Max(section.At(section.Low), section.At(section.High)));
            if (roof <= crown + .01f) return null;

            var vertices = new List<WorldModel.Vertex>();
            var indices = new List<ushort>();
            int tile = (alongY ? wall.Y : wall.X) + chartTileOffset;
            float height = native ? finish.Height : WorldModelPlaster.SurfaceHeight;
            bool logs = finish.Graphic is 0x0094 or 0x0095;
            float worldRunOffset = tile * 22 - low;
            // Only the narrow, source-shaded margins are skipped. Interior
            // coordinates advance 1:1 along the run and in height.
            bool spansTiles = native && high - low > 22.01f;
            var runs = new List<float> { low };
            if (logs)
            {
                // Mirror the opaque source strip in world space. The grain runs through
                // tile boundaries at native scale, including over the doorway.
                float join = (MathF.Floor((worldRunOffset + low) / LogChartWidth) + 1) * LogChartWidth - worldRunOffset;
                for (; join < high; join += LogChartWidth) runs.Add(join);
            }
            else if (spansTiles)
            {
                for (float start = MathF.Floor(low / 22) * 22; start < high; start += 22)
                    foreach (float edge in new[] { start + .75f, start + 21.25f, start + 22 })
                        if (edge > low && edge < high) runs.Add(edge);
            }
            else if (native)
            {
                runs.Add(low + .75f);
                runs.Add(high - .75f);
            }
            runs.Add(high);
            for (int side = -1; side <= 1; side += 2)
            {
                var chart = logs ? WorldModelLogCabin.WallChart(finish.Model, alongY) : FaceMap.Find(finish.Model ?? source, side);
                if (chart is not { } map) return null;
                Vector2 edge = side < 0 ? bounds.Min : bounds.Max;
                float cross = alongY ? edge.X : edge.Y;
                var normal = (alongY ? Vector3.UnitX : Vector3.UnitY) * side;
                bool boards = finish.JoinBoards;
                float origin = boards ? crown : -wall.Z;
                int firstBand = (int)MathF.Floor((crown - origin) / height);
                for (int band = firstBand; origin + band * height < roof; band++)
                {
                    float baseZ = origin + band * height;
                    float bottom = Math.Max(baseZ, crown), top = Math.Min(baseZ + height, roof);
                    if (top <= bottom) continue;
                    WorldModel.Vertex V(float run, float z, int runTile)
                    {
                        var p = alongY ? new Vector3(cross, run, z) : new Vector3(run, cross, z);
                        if (native)
                        {
                            float start = spansTiles ? runTile * 22 : low;
                            var uvAt = GableChartCoordinates(tile + runTile, boards ? band + 1 : band, run - start, z - baseZ, finish.Bottom, height, finish.Graphic);
                            if (logs) uvAt.X = LogChartRun(worldRunOffset + run);
                            return map.Vertex(p, normal, uvAt.X, uvAt.Y);
                        }
                        var uv = WorldModelPlaster.SurfaceUv(tile, (run - low) / (high - low), z - baseZ);
                        return new WorldModel.Vertex(p, normal, Color.White, uv, 0, 0);
                    }
                    for (int strip = 1; strip < runs.Count; strip++)
                    {
                        int first = vertices.Count;
                        int runTile = spansTiles ? (int)MathF.Floor((runs[strip - 1] + runs[strip]) / 44) : 0;
                        var a = V(runs[strip - 1], bottom, runTile); var b = V(runs[strip], bottom, runTile);
                        var c = V(runs[strip - 1], top, runTile); var d = V(runs[strip], top, runTile);
                        vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                        bool reverse = Vector3.Dot(Vector3.Cross(b.Position - a.Position, c.Position - a.Position), normal) * map.Winding < 0;
                        foreach (int i in reverse ? new[] { 0, 2, 1, 1, 2, 3 } : new[] { 0, 1, 2, 1, 3, 2 })
                            indices.Add((ushort)(first + i));
                    }
                }
            }
            ushort page = native ? finish.Model.Page : WorldModelPlaster.GablePage;
            return ClipBy(new WorldModel(vertices.ToArray(), indices.ToArray(), page, exactTile: true), sections, alongY, low, high,
                coveredOnly ? RoofSpan.Covered : RoofSpan.All);
        }

        internal static Vector2 GableChartCoordinates(int tile, int band, float run, float rise, float bottom, float height,
            ushort graphic = 0)
        {
            float z = bottom + ((band & 1) == 0 ? rise : height - rise);
            // The boards and plain stucco already tile. Mirroring doubles the
            // end plank, offsets the joints and makes rings in the stucco.
            if (graphic is 0x00A7 or 0x00A8 or >= 0x00B9 and <= 0x00BC or 0x0203 or 0x0204)
                return new Vector2(run, z);
            float u = Math.Clamp(run, .75f, 21.25f);
            // Adjacent tiles and courses meet at the same original texel.
            return new Vector2((tile & 1) == 0 ? u : 22 - u, z);
        }

        // A short wall piece (a gable course) on a wall.
        private const int CourseHeight=10;
        private static bool IsCourse(GameObject obj) => HeightOf(obj)<=CourseHeight&&IsWallClass(ShapeOf(obj.Graphic))
            &&!IsWindow(obj,ShapeOf(obj.Graphic));
        private static bool SameName(GameObject a,GameObject b) => SameName(a.Graphic,b.Graphic);
        private static bool SameName(ushort a,ushort b)
        {
            var data=Client.Game.UO.FileManager.TileData.StaticData;
            return string.Equals(data[a].Name?.Trim(),data[b].Name?.Trim(),StringComparison.OrdinalIgnoreCase);
        }
        private static WorldModel Empty(WorldModel source) => new(Array.Empty<WorldModel.Vertex>(),Array.Empty<ushort>(),source.Page);

        // The full-height wall the course stands on: the highest in its column below it, within a
        // storey (not the basement wall under that).
        private static GameObject FullWallUnder(GameObject course)
        {
            GameObject best=null;int lowest=course.Z;
            for(var o=course.World.Map.GetTile(course.X,course.Y,false);o!=null;o=o.TNext)
                if(o!=course&&Structural(o)&&o.Z<course.Z&&o.Z>=course.Z-RoofReach&&IsCourse(o)&&SameName(o,course)) lowest=Math.Min(lowest,o.Z);
            for(var o=course.World.Map.GetTile(course.X,course.Y,false);o!=null;o=o.TNext)
                if(o!=course&&Structural(o)&&o.Z<course.Z&&HeightOf(o)>CourseHeight&&o.Z+HeightOf(o)>=lowest-1
                    &&IsWallClass(ShapeOf(o.Graphic))&&!IsWindow(o,ShapeOf(o.Graphic))&&(best==null||o.Z>best.Z)) best=o;
            return best;
        }

        // The lowest of the courses of `course`'s material stacked directly under it in its column
        // (each standing on the one below); `course` itself when none is.
        private static GameObject StackBase(GameObject course)
        {
            var current=course;
            for(bool found=true;found;)
            {
                found=false;
                for(var o=course.World.Map.GetTile(course.X,course.Y,false);o!=null;o=o.TNext)
                    if(o!=current&&Structural(o)&&o.Z<current.Z&&o.Z+HeightOf(o)>=current.Z-StackGap&&IsCourse(o)&&SameName(o,course))
                    { current=o;found=true;break; }
            }
            return current;
        }
        private const int StackGap=2;

        // Whether `course` spans an opening: in its column a piece (a door, a window) reaches up to
        // its base, or nothing does while a wall beside it does (an open doorway or bay).
        private static bool OverOpening(GameObject course)
        {
            bool Reaches(GameObject o) => o!=course&&Structural(o)&&o.Z<course.Z&&o.Z+HeightOf(o)>=course.Z-StackGap
                &&(IsWallClass(ShapeOf(o.Graphic))||Client.Game.UO.FileManager.TileData.StaticData[o.Graphic].IsDoor);
            var map=course.World.Map;
            for(var o=map.GetTile(course.X,course.Y,false);o!=null;o=o.TNext) if(Reaches(o)) return true;
            foreach(var (dx,dy) in new[]{(-1,0),(1,0),(0,-1),(0,1)})
                for(var o=map.GetTile(course.X+dx,course.Y+dy,false);o!=null;o=o.TNext) if(Reaches(o)) return true;
            return false;
        }

        /// <summary>
        ///     A wall or course with no wall above it, under a drawn roof whose underside is above its
        ///     top: copies of the piece itself stacked up its own height at a time and the whole cut at
        ///     the roof's underside (building-truth-20261129.md). The gable is its own material, closes
        ///     without seams or corner holes, and goes with the roof when the roof is peeled or cut.
        ///     A window or opening repeats its building's plain wall or course instead (MaterialFor).
        /// </summary>
        private static WorldModel StackTo(GameObject wall,WorldModel source,List<Cover> visible,Cache cache,WorldModel carry=null)
        {
            if(visible.Count==0) return source;
            float crown=float.MinValue;
            foreach(var v in source.Vertices)crown=Math.Max(crown,v.Position.Z);
            var sections=RoofSections(source,visible,crown,out bool alongY,out float low,out float high,wall);
            if(sections.Count==0) return source;
            var clipped=ClipBy(source,WithFaces(source,visible,sections,alongY),alongY,low,high);
            if(carry!=null)
            {
                // `carry` replaces the piece under the roof's spans: copies of it from the piece's own
                // base up to the roof. Outside them the piece stays: a course over a tower's window
                // was gone where no roof covered it (2039,2748, Trinsic).
                float baseZ=float.MaxValue;foreach(var v in source.Vertices)baseZ=Math.Min(baseZ,v.Position.Z);
                crown=baseZ;
                clipped=carry.Page==source.Page?ClipBy(source,sections,alongY,low,high,RoofSpan.Uncovered):Empty(carry);
            }
            else if (crown == 20 && PlankWall(wall.Graphic, alongY))
            {
                // Windows are named differently from their courses, so the
                // general TopOfColumn test does not look through those stacks.
                for (var course = wall.World.Map.GetTile(wall.X, wall.Y, false); course != null; course = course.TNext)
                    if (Structural(course) && course.Z == wall.Z + 20 && course.Graphic == (alongY ? 0x00C2 : 0x00C1)
                        && FinishedOwner(course) != null)
                        return JoinPlankCrown(clipped, source, alongY);

                bool sloped = sections.Exists(s => Math.Abs(s.Slope) > SlopedRun);
                // Keep solid ends on level eaves. Only windows need a separate
                // surface there, drawn strictly within the original roof span.
                if ((sloped || IsWindow(wall, ShapeOf(wall.Graphic))) && TopOfColumn(wall, true)
                    && GableSurface(wall, source, crown, sections, alongY, low, high, PlankFinish(source, wall.Graphic), coveredOnly: !sloped)
                        is { Indices.Length: > 0 } extension)
                {
                    cache.Extra = extension;
                    return WithLintels(wall, JoinPlankCrown(clipped, source, alongY), source, crown, visible);
                }
            }
            // A door is cut at the roof but never repeated: the course over it carries the wall up.
            if(carry==null && (clipped.Vertices.Length==0||!TopOfColumn(wall,true)||Client.Game.UO.FileManager.TileData.StaticData[wall.Graphic].IsDoor)) return clipped;
            // The original map sometimes starts the gable one Z inside the
            // wall (Trinsic, 1845,2799). Trim just that overlap, and never
            // project a second wall extension through the finished surface.
            if (carry == null && !IsCourse(wall))
                for (var candidate = wall.World.Map.GetTile(wall.X, wall.Y, false); candidate != null; candidate = candidate.TNext)
                {
                    if (!Structural(candidate) || !IsFinishedCourse(candidate.Graphic) || !IsCourse(candidate)) continue;
                    float start = candidate.Z - wall.Z;
                    if (start <= 0 || start > crown || crown - start > 1 || FinishedOwner(candidate) is not { } owner) continue;
                    var extent = Bounds(owner);
                    var size = extent.Max - extent.Min;
                    if (alongY != (size.Y >= size.X)) continue;
                    // The courses close only their own run of a corner.
                    if (IsCorner(source)) cache.Extra = CornerRun(wall, source, crown, visible, !alongY, candidate.Graphic);
                    return start == crown ? clipped : ClipBy(clipped, new List<RoofSection> { new(low, high, 0, start) }, alongY, low, high);
                }
            bool window = IsWindow(wall, ShapeOf(wall.Graphic));
            if (carry == null && !IsCourse(wall)
                && (WorldModelPlaster.IsOpening(wall.Graphic) || SameName(wall.Graphic, WorldModelPlaster.EastWall)))
            {
                var plaster = IsCorner(source)
                    ? Joined(CornerRun(wall, source, crown, visible, true, WorldModelPlaster.EastGable),
                        CornerRun(wall, source, crown, visible, false, WorldModelPlaster.SouthGable))
                    : GableSurface(wall, source, crown, sections, alongY, low, high, coveredOnly: true);
                if (plaster is { Indices.Length: > 0 })
                {
                    cache.Extra = plaster;
                    return WithLintels(wall, clipped, source, crown, visible);
                }
            }
            bool roofArch = WorldModelArchOpening.IsHalf(wall.Graphic) && !WorldModelArchOpening.IsPlasterHalf(wall.Graphic)
                && WorldModelArchOpening.TryGet(wall, out var arch) && arch.OwnsSpandrel;
            if (carry == null && !IsCourse(wall) && (roofArch || sections.Exists(section => Math.Abs(section.Slope) > SlopedRun)))
            {
                var finish = NativeFinish(wall.Graphic, alongY);
                if (finish.Model != null)
                {
                    if (GableSurface(wall, source, crown, sections, alongY, low, high, finish) is { } surface)
                    {
                        if (roofArch && WorldModelArchOpening.BrickWall(wall.Graphic) != 0 && surface.Page == clipped.Page)
                            return AppendSamePage(clipped, surface);
                        cache.Extra = surface;
                        return WithLintels(wall, clipped, source, crown, visible);
                    }
                }
            }
            var piece = carry ?? source;
            if (carry == null && wall.Graphic is 0x0165 or 0x0166 && WorldModelArchOpening.TryGet(wall, out _)
                && WorldModelRenderer.TryGetGraphicGeometry(wall.Graphic, out var uncutCourse))
                piece = uncutCourse;
            else if (carry == null && window)
            {
                // A window's tiledata name is often just "window". Use its
                // wall family even on a level eave, then look along the wall
                // for an aligned solid piece when the family has no recipe.
                var finish = NativeFinish(wall.Graphic, alongY);
                if (finish.Model == null) finish = MaterialCached(wall, source, cache);
                if (finish.Model == null || finish.Graphic == wall.Graphic) finish = AdjacentWindowFinish(wall, source, alongY);
                if (finish.Model == null) return clipped;
                // An arch's or window's top is not level: from its highest point the fill left a
                // strip open over the lower parts of its top (the arcade at 1639,1559, Britain).
                // Start at its lowest top and keep the fill above its silhouette.
                var top = TopProfile(source, alongY, low, high, crown, out float start);
                if (GableSurface(wall, source, start, sections, alongY, low, high, finish, coveredOnly: true) is { Indices.Length: > 0 } surface)
                {
                    cache.Extra = KeepAbove(surface, top, alongY);
                    return clipped;
                }
                piece = finish.Model;
                // A separate atlas page is fine. Keep the aperture on its own page and submit
                // the plain wall on the donor page, without ever cloning the whole aperture.
                var above = KeepAbove(Stacked(Empty(piece), piece, start - CopyOverlap, sections, alongY, low, high), top, alongY);
                if (piece.Page != source.Page)
                {
                    cache.Extra = above;
                    return clipped;
                }
                return WithLintels(wall, AppendSamePage(clipped, above), piece, crown, visible);
            }
            // A jamb (the wall beside a door) is cut for the door's frame: stacked up a gable, its
            // notch ran up as a slot (the King's Men Theater's south gable). Under courses of its
            // own material it stays its height, and they carry the gable (FillTo).
            else if (carry == null && !IsCourse(wall) && JambUnderCourses(wall)) return clipped;
            if (carry == null && piece.Page == clipped.Page)
            {
                // From the piece's lowest top, as over a window: a corner's post rising above its
                // wall's top left the gable open between them (3673,2262, Magincia). The copies
                // start CopyOverlap lower: their ragged bottom edge (board-and-batten ends) lies
                // under the piece's top, where KeepAbove drops it.
                var top = TopProfile(source, alongY, low, high, crown, out float start);
                var above = KeepAbove(Stacked(Empty(piece), piece, start - CopyOverlap, sections, alongY, low, high), top, alongY);
                var joined = AppendSamePage(clipped, above);
                // Short eaves and corner returns fit in a single reflected band.
                if (wall.Graphic is 0x00A6 or 0x00A7 or 0x00A8 && start == 20 && above.Indices.Length > 0
                    && Array.TrueForAll(above.Vertices, v => v.Position.Z <= 20 + PlankJoin - 4))
                    joined = JoinPlankCrown(joined, source, wall.Graphic == 0x00A6 ? null : alongY);
                return WithLintels(wall, joined, piece, crown, visible);
            }
            var stacked=Stacked(clipped,piece,crown,sections,alongY,low,high);
            return carry==null?WithLintels(wall,stacked,piece,crown,visible):stacked;
        }

        // The upper edge of `source` along its run, sampled every half unit: the highest point of the
        // model over each sample, `crown` where nothing is. `floor` is its lowest point.
        private const float CopyOverlap = 2;

        private static List<RoofSection> TopProfile(WorldModel source, bool alongY, float low, float high, float crown, out float floor)
        {
            float U(Vector3 p) => alongY ? p.Y : p.X;
            float A(Vector3 p) => alongY ? p.X : p.Y;
            var bounds = Bounds(source);
            float middle = alongY ? (bounds.Min.X + bounds.Max.X) / 2 : (bounds.Min.Y + bounds.Max.Y) / 2;
            int n = Math.Max(2, (int)MathF.Ceiling((high - low) / .5f) + 1);
            float step = (high - low) / (n - 1);
            var z = new float[n];
            // Each face's highest point, then the lower of the two: battens rising on one face
            // left the other's lower top open (3673,2262, Magincia).
            var faces = new[] { new float[n], new float[n] };
            Array.Fill(faces[0], float.NegativeInfinity);
            Array.Fill(faces[1], float.NegativeInfinity);
            for (int t = 0; t + 2 < source.Indices.Length; t += 3)
            {
                var a = source.Vertices[source.Indices[t]].Position;
                var b = source.Vertices[source.Indices[t + 1]].Position;
                var c = source.Vertices[source.Indices[t + 2]].Position;
                float u0 = Math.Min(U(a), Math.Min(U(b), U(c))), u1 = Math.Max(U(a), Math.Max(U(b), U(c)));
                int i0 = Math.Max(0, (int)MathF.Ceiling((u0 - low) / step - .001f));
                int i1 = Math.Min(n - 1, (int)MathF.Floor((u1 - low) / step + .001f));
                // Only the faces: a sloped cap over the boards rose above where they end.
                var normal = Vector3.Cross(b - a, c - a);
                if (Math.Abs(normal.Z) > .5f * normal.Length()) continue;
                var side = faces[(A(a) + A(b) + A(c)) / 3 < middle ? 0 : 1];
                for (int i = i0; i <= i1; i++)
                {
                    float u = low + i * step;
                    foreach (var (p, q) in new[] { (a, b), (b, c), (c, a) })
                    {
                        float pu = U(p), qu = U(q);
                        if ((pu - u) * (qu - u) > 0) continue;
                        float at = Math.Abs(qu - pu) < 1e-4f ? Math.Max(p.Z, q.Z) : p.Z + (q.Z - p.Z) * (u - pu) / (qu - pu);
                        side[i] = Math.Max(side[i], at);
                    }
                }
            }
            for (int i = 0; i < n; i++)
                z[i] = float.IsNegativeInfinity(faces[0][i]) ? faces[1][i]
                    : float.IsNegativeInfinity(faces[1][i]) ? faces[0][i] : Math.Min(faces[0][i], faces[1][i]);
            // The lowest top within the run: at its ends a skirting or chamfer reaches only a little
            // way up (a board-and-batten corner's end sample stood at -2), and the ends never sit
            // below it.
            floor = crown;
            for (int i = 0; i < n; i++)
            {
                if (float.IsNegativeInfinity(z[i]) || z[i] > crown) z[i] = crown;
                float u = low + i * step;
                if (u >= low + 1 && u <= high - 1) floor = Math.Min(floor, z[i]);
            }
            for (int i = 0; i < n; i++) z[i] = Math.Max(z[i], floor);
            var profile = new List<RoofSection>();
            for (int i = 0; i + 1 < n; i++)
            {
                float ua = low + i * step, ub = low + (i + 1) * step, slope = (z[i + 1] - z[i]) / (ub - ua);
                bool level = Math.Abs(z[i] - crown) < .01f && Math.Abs(z[i + 1] - crown) < .01f;
                if (level && profile.Count != 0 && profile[^1] is { Slope: 0 } last && Math.Abs(last.Intercept - crown) < .01f)
                    profile[^1] = last with { High = ub };
                else profile.Add(level ? new RoofSection(ua, ub, 0, crown) : new RoofSection(ua, ub, slope, z[i] - slope * ua));
            }
            return profile;
        }

        private const float ProfileOverlap = .05f;

        // `model` without what lies below `profile` (beyond its ends, below its end sections).
        private static WorldModel KeepAbove(WorldModel model, List<RoofSection> profile, bool alongY)
        {
            if (model.Vertices.Length == 0 || profile.Count == 0) return model;
            float U(WorldModel.Vertex v) => alongY ? v.Position.Y : v.Position.X;
            var vertices = new List<WorldModel.Vertex>();
            for (int t = 0; t + 2 < model.Indices.Length; t += 3)
            {
                var triangle = new List<WorldModel.Vertex> { model.Vertices[model.Indices[t]], model.Vertices[model.Indices[t + 1]], model.Vertices[model.Indices[t + 2]] };
                float tu0 = Math.Min(U(triangle[0]), Math.Min(U(triangle[1]), U(triangle[2])));
                float tu1 = Math.Max(U(triangle[0]), Math.Max(U(triangle[1]), U(triangle[2])));
                for (int k = 0; k < profile.Count; k++)
                {
                    var section = profile[k];
                    bool first = k == 0, last = k + 1 == profile.Count;
                    if (!first && tu1 < section.Low - .001f || !last && tu0 > section.High + .001f) continue;
                    var piece = triangle;
                    if (!first) piece = Clip(piece, v => U(v) - section.Low);
                    if (!last) piece = Clip(piece, v => section.High - U(v));
                    piece = Clip(piece, v => v.Position.Z - section.At(U(v)) + ProfileOverlap);
                    for (int j = 1; j + 1 < piece.Count; j++) { vertices.Add(piece[0]); vertices.Add(piece[j]); vertices.Add(piece[j + 1]); }
                }
            }
            if (vertices.Count > ushort.MaxValue) return model;
            var indices = new ushort[vertices.Count];
            for (int i = 0; i < indices.Length; i++) indices[i] = (ushort)i;
            return new WorldModel(vertices.ToArray(), indices, model.Page, model.ExactTile);
        }

        private static Material AdjacentWindowFinish(GameObject wall, WorldModel source, bool alongY)
        {
            var bounds = Bounds(source);
            float Across(Vector2 p) => alongY ? p.X : p.Y;
            float Run(Vector2 p) => alongY ? p.Y : p.X;
            int height = HeightOf(wall);
            // First a solid piece of the window's own height and Z along the wall; failing that (an
            // arcade, all arches: 1639,1559, Britain), the plain wall or course nearest it, its own
            // column's plinth or a lintel over the next bay, at any height.
            for (int pass = 0; pass < 2; pass++)
            for (int distance = 1 - pass; distance <= LintelSpan; distance++)
            for (int side = -1; side <= 1; side += distance == 0 ? 3 : 2)
            {
                int step = side * distance;
                int x = wall.X + (alongY ? 0 : step), y = wall.Y + (alongY ? step : 0);
                for (var other = wall.World.Map.GetTile(x, y, false); other != null; other = other.TNext)
                {
                    var shape = ShapeOf(other.Graphic);
                    if (other == wall || !Structural(other)
                        || (pass == 0 ? other.Z != wall.Z || HeightOf(other) != height : Math.Abs(other.Z - wall.Z) > height + RoofReach)
                        || shape?.Class != PieceClass.Wall && (pass == 0 || shape?.Class != PieceClass.LowWall)
                        || IsWindow(other, shape)) continue;
                    // The fallback compares drawn meshes: a short course's light geometry is its shape's box.
                    WorldModel model = null;
                    if (!(pass == 1 && WorldModelRenderer.TryGetGraphicGeometry(other.Graphic, out model) && model.Vertices.Length != 0)
                        && (!WorldModelRenderer.TryGetLightGeometry(other, out model) || model.Vertices.Length == 0)) continue;
                    var box = Bounds(model);
                    bool near = Math.Abs(Across(box.Min) - Across(bounds.Min)) <= 2, far = Math.Abs(Across(box.Max) - Across(bounds.Max)) <= 2;
                    // The fallback may be thinner than the window (a plinth under an arch): one
                    // face flush with the window's, the other within its band.
                    bool inside = Across(box.Min) >= Across(bounds.Min) - 2 && Across(box.Max) <= Across(bounds.Max) + 2;
                    if (!(near && far || pass == 1 && (near || far) && inside) || Run(box.Max) - Run(box.Min) < 21.9f) continue;
                    return MaterialBand(model, other.Graphic);
                }
            }
            return default;
        }

        // Whether a door stands beside `wall` (either axis), at its height.
        private static bool BesideDoor(GameObject wall)
        {
            var data = Client.Game.UO.FileManager.TileData.StaticData;
            foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
                for (var o = wall.World.Map.GetTile(wall.X + dx, wall.Y + dy, false); o != null; o = o.TNext)
                    if (Structural(o) && Math.Abs(o.Z - wall.Z) <= 2 && o.Graphic < data.Length && data[o.Graphic].IsDoor) return true;
            return false;
        }

        // A jamb with a course of its own material standing on it (within RoofReach of its top).
        private static bool JambUnderCourses(GameObject wall)
        {
            if (!BesideDoor(wall)) return false;
            int top = wall.Z + HeightOf(wall);
            for (var o = wall.World.Map.GetTile(wall.X, wall.Y, false); o != null; o = o.TNext)
                if (o != wall && Structural(o) && o.Z >= top - 1 && o.Z <= top + RoofReach && IsCourse(o) && SameName(o, wall)) return true;
            return false;
        }

        // A corner wall: two full runs meeting on one tile.
        private static bool IsCorner(WorldModel source)
        {
            var bounds = Bounds(source);
            return bounds.Max.X - bounds.Min.X >= 21.9f && bounds.Max.Y - bounds.Min.Y >= 21.9f;
        }

        // One run of a corner wall, closed up to the roof in the finish of the gable course COURSE
        // (as that course closes its own run).
        private static WorldModel CornerRun(GameObject wall, WorldModel corner, float crown, List<Cover> visible, bool alongY, ushort course)
        {
            var finish = default(Material);
            WorldModel run;
            if (WorldModelPlaster.IsGableCourse(course))
                WorldModelRenderer.TryGetGraphicGeometry(alongY ? WorldModelPlaster.EastWall : WorldModelPlaster.SouthWall, out run);
            else run = (finish = NativeFinish(course, alongY)).Model;
            if (run == null) return null;
            // Only a run on the corner's own outer face.
            var at = Bounds(run); var whole = Bounds(corner);
            if (Math.Abs(alongY ? at.Max.X - whole.Max.X : at.Max.Y - whole.Max.Y) > .5f) return null;
            var sections = RoofSections(run, visible, crown, out bool along, out float low, out float high, wall);
            return along == alongY ? GableSurface(wall, run, crown, sections, alongY, low, high, finish, coveredOnly: true) : null;
        }

        private static WorldModel Joined(WorldModel a, WorldModel b) => a == null ? b : b == null ? a : AppendSamePage(a, b);

        private static WorldModel AppendSamePage(WorldModel lower, WorldModel upper)
        {
            int start = lower.Vertices.Length;
            if (start + upper.Vertices.Length > ushort.MaxValue) return lower;
            var vertices = new WorldModel.Vertex[start + upper.Vertices.Length];
            lower.Vertices.CopyTo(vertices, 0);
            upper.Vertices.CopyTo(vertices, start);
            var indices = new ushort[lower.Indices.Length + upper.Indices.Length];
            lower.Indices.CopyTo(indices, 0);
            for (int i = 0; i < upper.Indices.Length; i++)
                indices[lower.Indices.Length + i] = (ushort)(start + upper.Indices[i]);
            return new WorldModel(vertices, indices, lower.Page, lower.ExactTile);
        }

        // The roof undersides over `source`'s band. A gable end, where the roof stops at the wall's
        // outer face: a roof over either face of the band, only where its underside rises above the
        // wall's top (a porch roof meeting a higher wall's face lies below it, and must not cut it down).
        private static List<RoofSection> RoofSections(WorldModel source,List<Cover> visible,float crown,out bool alongY,out float low,out float high,GameObject wall=null)
        {
            // Like the shared gable fill (GableFill.Build), a roof over either face closes the run
            // under it, also where the centre line passes beside that roof (at the end of a run, a
            // neighbour roof stopping over the outer face only).
            var sections=Sections(source,visible,out alongY,out low,out high);
            var centre=sections.ToArray();
            var bounds=Bounds(source);
            float c0=alongY?bounds.Min.X:bounds.Min.Y,c1=alongY?bounds.Max.X:bounds.Max.Y;
            foreach(float edge in new[]{c0+.05f,c1-.05f})
                foreach(var section in Sections(source,visible,out _,out _,out _,edge))
                    foreach(var part in Outside(section,centre))
                        if(Math.Max(part.At(part.Low),part.At(part.High))>crown+.05f) sections.Add(part);
            if(wall!=null&&sections.Count!=0&&GableColumn(wall)) ExtendAcross(source,visible,crown,sections,low,high,c0,c1);
            return sections;
        }

        // Where no roof spans a gable end's band, a roof stopping short of it across closes the run
        // at its edge's height, as the shared fill closes it with the roof's plane: drawn half a tile
        // in (RoofRegistration), a roof over the wall's tile stops before its outer face, and where
        // the eave row beyond it is missing the gable stood open under it (1651,1655, Britain).
        private const int EaveGap=13;
        private static void ExtendAcross(WorldModel source,List<Cover> visible,float crown,List<RoofSection> sections,float low,float high,float c0,float c1)
        {
            var open=Outside(new RoofSection(low,high,0,0),sections.ToArray());
            for(int d=1;d<=EaveGap&&open.Count!=0;d++)
                foreach(float line in new[]{c0-d,c1+d})
                {
                    var found=new List<RoofSection>();
                    foreach(var s in Sections(source,visible,out _,out _,out _,line))
                        foreach(var span in open)
                        {
                            float from=Math.Max(s.Low,span.Low),to=Math.Min(s.High,span.High);
                            if(to-from>.001f&&Math.Max(s.At(from),s.At(to))>crown+.05f) found.Add(s with { Low=from,High=to });
                        }
                    if(found.Count==0) continue;
                    sections.AddRange(found);
                    var covered=found.ToArray();var rest=new List<RoofSection>();
                    foreach(var span in open) rest.AddRange(Outside(span,covered));
                    open=rest;
                }
        }

        // Whether the shared gable fill closes `wall`'s column: one of its pieces from `wall` up is
        // a gable end or eave under detailed roofs (WorldGableFill), as physics and lighting see it.
        private static bool GableColumn(GameObject wall)
        {
            int top=wall.Z+HeightOf(wall)+RoofReach;
            for(var o=wall.World.Map.GetTile(wall.X,wall.Y,false);o!=null;o=o.TNext)
                if(Structural(o)&&o.Z>=wall.Z&&o.Z<=top&&WorldGableFill.For(o)!=null) return true;
            return false;
        }

        // `section`'s run outside every one of `others`' runs.
        private static List<RoofSection> Outside(RoofSection section,RoofSection[] others)
        {
            var parts=new List<RoofSection>{section};
            foreach(var other in others)
            {
                var next=new List<RoofSection>();
                foreach(var part in parts)
                {
                    if(other.Low-part.Low>.001f) next.Add(part with { High=Math.Min(part.High,other.Low) });
                    if(part.High-other.High>.001f) next.Add(part with { Low=Math.Max(part.Low,other.High) });
                }
                parts=next;
            }
            parts.RemoveAll(p=>p.High-p.Low<.001f);
            return parts;
        }

        // A roof sloping across the band (a tower cap over its wall, half a tile in from the eave):
        // its underside is lower over one face than over the centre line, and a wall cut at the
        // centre showed its downhill face through the shingles. Where a roof spans the centre line,
        // its undersides over both faces join the sections there, for cutting the piece's own mesh
        // (the cut takes the lowest). What is stacked or laid up to the roof keeps the centre line:
        // stopped at the downhill face's underside, the fill over a window under an eave was gone.
        private static List<RoofSection> WithFaces(WorldModel source,List<Cover> visible,List<RoofSection> sections,bool alongY)
        {
            var bounds=Bounds(source);
            float c0=alongY?bounds.Min.X:bounds.Min.Y,c1=alongY?bounds.Max.X:bounds.Max.Y;
            var all=new List<RoofSection>(sections);
            foreach(float edge in new[]{c0+.05f,c1-.05f})
                foreach(var face in Sections(source,visible,out _,out _,out _,edge))
                    foreach(var centre in sections)
                    {
                        float from=Math.Max(face.Low,centre.Low),to=Math.Min(face.High,centre.High);
                        if(to-from>.001f) all.Add(face with { Low=from,High=to });
                    }
            return all;
        }

        internal static WorldModel KeepUncoveredCourse(WorldModel source, List<Cover> roofs, GameObject wall = null)
        {
            var sections = RoofSections(source, roofs, 0, out bool alongY, out float low, out float high, wall);
            return sections.Count == 0 ? source : ClipBy(source, sections, alongY, low, high, RoofSpan.Uncovered);
        }

        // Keep the placed wall and add copies of its material only under sampled roof spans.
        // Extending outside those spans leaves bare vertical strips next to the gable.
        internal static WorldModel Stacked(WorldModel kept,WorldModel piece,float crown,List<RoofSection> sections,bool alongY,float low,float high)
        {
            float bottom=float.MaxValue,top=float.MinValue;
            foreach(var v in piece.Vertices){bottom=Math.Min(bottom,v.Position.Z);top=Math.Max(top,v.Position.Z);}
            float height=top-bottom,roof=float.MinValue;
            foreach(var section in sections)roof=Math.Max(roof,Math.Max(section.At(section.Low),section.At(section.High)));
            if(height<.5f||roof<=crown+.05f) return kept;
            int copies=Math.Min(64,(int)MathF.Ceiling((roof-crown)/height));
            var vertices=new List<WorldModel.Vertex>();var indices=new List<ushort>();
            for(int k=0;k<copies;k++)
            {
                float lift=crown-bottom+k*height;
                int first=vertices.Count;
                if (first + piece.Vertices.Length > ushort.MaxValue) return kept;
                foreach(var v in piece.Vertices)vertices.Add(v with { Position=v.Position+new Vector3(0,0,lift) });
                foreach(var i in piece.Indices)indices.Add((ushort)(first+i));
            }
            var extension = ClipBy(new WorldModel(vertices.ToArray(), indices.ToArray(), piece.Page),
                sections, alongY, low, high, RoofSpan.Covered);
            if (extension.Vertices.Length == 0 || kept.Vertices.Length + extension.Vertices.Length > ushort.MaxValue)
                return kept;
            var combined = new WorldModel.Vertex[kept.Vertices.Length + extension.Vertices.Length];
            var triangles = new ushort[kept.Indices.Length + extension.Indices.Length];
            kept.Vertices.CopyTo(combined, 0);
            extension.Vertices.CopyTo(combined, kept.Vertices.Length);
            kept.Indices.CopyTo(triangles, 0);
            for (int i = 0; i < extension.Indices.Length; i++)
                triangles[kept.Indices.Length + i] = (ushort)(extension.Indices[i] + kept.Vertices.Length);
            return new WorldModel(combined, triangles, piece.Page, kept.ExactTile);
        }

        // Longest doorway a wall closes over.
        private const int LintelSpan=3;

        /// <summary>
        ///     A doorway has no wall piece of its own over the door, so the roof's underside showed through
        ///     above it (the stone house at 1591,1563-1564). The wall on its north/west side fills the
        ///     opening's columns after it with copies of itself from its top up to the roof, cut there:
        ///     only an opening closed by another wall of the storey within <see cref="LintelSpan" />
        ///     tiles, with nothing of its own above the door.
        /// </summary>
        private static WorldModel WithLintels(GameObject wall,WorldModel result,WorldModel piece,float crown,List<Cover> visible)
        {
            if(IsCourse(wall)||IsWindow(wall,ShapeOf(wall.Graphic))) return result;
            if (WorldModelArchOpening.IsHalf(wall.Graphic) && WorldModelArchOpening.TryGet(wall, out var arch) && arch.OwnsSpandrel)
                return result;
            var b=Bounds(piece);bool alongY=b.Max.Y-b.Min.Y>=b.Max.X-b.Min.X;
            int span = OpeningSpan(wall, alongY);
            if (span <= 0) return result;
            var vertices=new List<WorldModel.Vertex>(result.Vertices);var indices=new List<ushort>(result.Indices);
            var axis = alongY ? Vector3.UnitY : Vector3.UnitX;
            for(int k=1;k<=span;k++)
            {
                var shifted = Shift(piece, axis * (22 * k));
                var sections=RoofSections(shifted,visible,crown,out bool along,out float low,out float high);
                if(sections.Count==0) continue;
                var lintel=Stacked(Empty(piece),shifted,crown,sections,along,low,high);
                int first=vertices.Count;
                if(first+lintel.Vertices.Length>ushort.MaxValue) break;
                vertices.AddRange(lintel.Vertices);
                foreach(var i in lintel.Indices) indices.Add((ushort)(first+i));
            }
            return vertices.Count==result.Vertices.Length?result:new WorldModel(vertices.ToArray(),indices.ToArray(),result.Page);
        }

        private static WorldModel Shift(WorldModel model, Vector3 offset) => new(
            Array.ConvertAll(model.Vertices, v => v with { Position = v.Position + offset }), model.Indices, model.Page);

        private static int OpeningSpan(GameObject wall, bool alongY, ushort logBearing = 0)
        {
            int dx=alongY?0:1,dy=alongY?1:0,top=wall.Z+HeightOf(wall);
            for(int k=1;k<=LintelSpan+1;k++)
            {
                int x=wall.X+dx*k,y=wall.Y+dy*k;
                bool jamb=false,above=false;
                for(var o=wall.World.Map.GetTile(x,y,false);o!=null;o=o.TNext)
                {
                    if(!Structural(o)||Client.Game.UO.FileManager.TileData.StaticData[o.Graphic].IsDoor||!IsWallClass(ShapeOf(o.Graphic))) continue;
                    if(Math.Abs(o.Z-wall.Z)<=3&&HeightOf(o)>CourseHeight
                        && (logBearing == 0 || LogBearing(o.Graphic) == logBearing)) jamb=true;
                    else if(o.Z>=wall.Z-3&&o.Z<top+RoofReach) above=true;
                }
                if(jamb) return k-1;
                if(above) return 0;
            }
            return 0;
        }

        // No wall, opening or door stands on this piece within a storey above it.
        // `throughCourses`: gable courses of the wall's own material above it do not count (the 3D
        // views draw the wall up through them instead, FillTo).
        private static bool TopOfColumn(GameObject wall,bool throughCourses=false,ushort logBearing=0)
        {
            int top=wall.Z+HeightOf(wall);
            for(var o=wall.World.Map.GetTile(wall.X,wall.Y,false);o!=null;o=o.TNext)
                if(o!=wall&&Structural(o)&&!(throughCourses&&!IsCourse(wall)&&IsCourse(o)
                    && (logBearing == 0 ? SameName(o,wall) : LogBearing(o.Graphic) == logBearing))&&o.Z>wall.Z&&o.Z<=top+RoofReach&&(IsWallClass(ShapeOf(o.Graphic))
                    ||Client.Game.UO.FileManager.TileData.StaticData[o.Graphic].IsDoor)) return false;
            return true;
        }

        private static WorldModel FillToShared(GameObject wall,WorldModel source,Cache cache)
        {
            var map=wall.World.Map;
            var fill=WorldGableFill.For(wall);
            if(fill==null) return source;
            var drawn=new bool[fill.Roofs.Length];bool any=false;var covers=new List<Cover>();
            for(int r=0;r<drawn.Length;r++)
            {
                var roof=fill.Roofs[r];int z=wall.Z+roof.Z;
                for(var obj=map.GetTile(wall.X+roof.X,wall.Y+roof.Y,false);obj!=null;obj=obj.TNext)
                    if(Structural(obj)&&obj.Z==z&&obj.Graphic==roof.Graphic)
                    {
                        bool visible=!HiddenRoof(obj);
                        drawn[r]|=visible;
                        if(visible&&WorldModelRenderer.TryGetLightGeometry(obj,out var model))covers.Add(new(model,new Vector3(roof.X*22,roof.Y*22,roof.Z)));
                    }
                any|=drawn[r];
            }
            if(!any) return source;
            var material=MaterialCached(wall,source,cache);
            var extra=covers.Count==0?Faces(fill,drawn,source,material):MeshFaces(source,covers,material);
            if(extra==null) return source;
            if(material.Model.Page==source.Page)
            {
                if(source.Vertices.Length+extra.Count>ushort.MaxValue) return source;
                var vertices=new WorldModel.Vertex[source.Vertices.Length+extra.Count];
                source.Vertices.CopyTo(vertices,0);extra.CopyTo(vertices,source.Vertices.Length);
                var indices=new ushort[source.Indices.Length+extra.Count];
                source.Indices.CopyTo(indices,0);
                for(int i=0;i<extra.Count;i++) indices[source.Indices.Length+i]=(ushort)(source.Vertices.Length+i);
                return new WorldModel(vertices,indices,source.Page);
            }
            if(extra.Count>ushort.MaxValue) return source;
            var own=new ushort[extra.Count];for(int i=0;i<own.Length;i++) own[i]=(ushort)i;
            cache.Extra=new WorldModel(extra.ToArray(),own,material.Model.Page);
            return source;
        }

        // The roofs drawn now within reach of the wall (not peeled, cut or hidden), at their registered
        // place relative to the wall.
        // A floor or flat roof (a walkable surface, not a sloped roof piece) resting on `wall`'s top.
        private static bool CarriesFloor(GameObject wall)
        {
            var data = Client.Game.UO.FileManager.TileData.StaticData;
            int top = wall.Z + HeightOf(wall);
            for (var o = wall.World.Map.GetTile(wall.X, wall.Y, false); o != null; o = o.TNext)
                if (o != wall && Structural(o) && Math.Abs(o.Z - top) <= 1 && o.Graphic < data.Length && data[o.Graphic].IsSurface
                    && data[o.Graphic].Height <= 3 && !IsWallClass(ShapeOf(o.Graphic)) && ShapeOf(o.Graphic)?.Class != PieceClass.Roof)
                    return true;
            return false;
        }

        // A low piece (a plinth, a doorway step) with a walkable floor (not a sloped roof) on its top
        // or up to a step above it. A full wall carrying a storey's floor still meets the roof.
        private const int FloorStep=3, PlinthHeight=10;
        private static bool UnderFloor(GameObject wall)
        {
            var data = Client.Game.UO.FileManager.TileData.StaticData;
            if (HeightOf(wall) > PlinthHeight) return false;
            int top = wall.Z + HeightOf(wall);
            for (var o = wall.World.Map.GetTile(wall.X, wall.Y, false); o != null; o = o.TNext)
                if (o != wall && Structural(o) && o.Z >= top - 1 && o.Z <= top + FloorStep && o.Graphic < data.Length
                    && data[o.Graphic].IsSurface && data[o.Graphic].Height <= 3 && !IsWallClass(ShapeOf(o.Graphic))
                    && ShapeOf(o.Graphic)?.Class != PieceClass.Roof)
                    return true;
            return false;
        }

        private static List<Cover> VisibleRoofs(GameObject wall, GameObject roofBase = null)
        {
            var covers=new List<Cover>();int reach=Shapes.GeometryTileReach+2;
            // The registered underside of a sloped roof can still cover a short course
            // whose placement Z is above that of the roof tile. Use the crown owner's span.
            roofBase ??= wall;
            // A gable end reaches its ridge as far as the shared fill does (GableFill.Reach): a
            // sandstone hall's 20-high wall under a ridge 36 above it stood open (3739,1183, Nujel'm).
            int minZ = roofBase.Z, maxZ = minZ + HeightOf(roofBase) + (GableColumn(wall) ? GableFill.Reach : RoofReach);
            // A full wall carrying a floor or flat roof at its top is a whole storey: a roof below that
            // top abuts its face from outside (a porch or lean-to against an upper storey). Drawn half
            // a tile in, it crossed the wall's band and the storey above it was cut down to it
            // (1905,2811, Trinsic; 2969,3415, Serpent's Hold).
            if (!IsCourse(roofBase) && CarriesFloor(roofBase)) minZ = Math.Max(minZ, roofBase.Z + HeightOf(roofBase));
            for(int dy=-reach;dy<=reach;dy++) for(int dx=-reach;dx<=reach;dx++)
                for(var obj=wall.World.Map.GetTile(wall.X+dx,wall.Y+dy,false);obj!=null;obj=obj.TNext)
                {
                    if(!Structural(obj)||obj.Z<minZ||obj.Z>maxZ||ShapeOf(obj.Graphic)?.Class!=PieceClass.Roof) continue;
                    if(HiddenRoof(obj)) continue;
                    float registered=RoofRegistration.Of(obj);
                    if(WorldModelRenderer.TryGetLightGeometry(obj,out var roof))
                        covers.Add(new(roof,new Vector3((dx+registered)*22,(dy+registered)*22,obj.Z+RoofRegistration.PitchLift(obj)-wall.Z)));
                }
            return covers;
        }

        /// <summary>
        ///     `source` (a wall, a course) without what lies above the underside of the roofs that span
        ///     its band (a roof whose underside covers the band's centre line across its run; a porch
        ///     roof meeting the wall's face does not, so the storey above it stays). Null-safe: returns
        ///     `source` when no roof spans it.
        /// </summary>
        internal static WorldModel ClipUnder(WorldModel source,IReadOnlyList<Cover> roofs)
        {
            if(roofs.Count==0||source.Vertices.Length==0) return source;
            var sections=Sections(source,roofs,out bool alongY,out float low,out float high);
            return sections.Count==0?source:ClipBy(source,sections,alongY,low,high);
        }

        // The undersides of `roofs` over the band's centre line of `source`, as linear sections along
        // its run (u: y when the band runs north-south, else x).
        // `across`: sample the undersides there across the band instead of at its centre line (a gable
        // roof stopping at the wall's outer face covers its outer edge, not its centre).
        private static List<RoofSection> Sections(WorldModel source,IReadOnlyList<Cover> roofs,out bool alongY,out float low,out float high,float? across=null)
        {
            var bounds=Bounds(source);alongY=bounds.Max.Y-bounds.Min.Y>=bounds.Max.X-bounds.Min.X;
            bool ay=alongY;
            float center=across??(alongY?(bounds.Min.X+bounds.Max.X)/2:(bounds.Min.Y+bounds.Max.Y)/2);
            low=alongY?bounds.Min.Y:bounds.Min.X;high=alongY?bounds.Max.Y:bounds.Max.X;
            float lo=low,hi=high;
            var sections=new List<RoofSection>();
            foreach(var cover in roofs)
                for(int i=0;i<cover.Model.Indices.Length;i+=3)
                {
                    var va=cover.Model.Vertices[cover.Model.Indices[i]];
                    if(va.Normal.Z>=-.1f)continue;
                    var a=va.Position+cover.Offset;var b=cover.Model.Vertices[cover.Model.Indices[i+1]].Position+cover.Offset;
                    var c=cover.Model.Vertices[cover.Model.Indices[i+2]].Position+cover.Offset;
                    float area=Cross(b-a,c-a);if(Math.Abs(area)<.001f)continue;
                    Vector3 Point(float u)=>ay?new(center,u,0):new(u,center,0);
                    float u0=lo,u1=hi,sign=Math.Sign(area);
                    foreach(var edge in new[]{(a,b),(b,c),(c,a)})
                    {
                        float d0=sign*Cross(edge.Item2-edge.Item1,Point(u0)-edge.Item1)+.001f;
                        float d1=sign*Cross(edge.Item2-edge.Item1,Point(u1)-edge.Item1)+.001f;
                        if(d0<0&&d1<0){u1=u0;break;}
                        if((d0<0)!=(d1<0))
                        {
                            float cut=u0+(u1-u0)*d0/(d0-d1);
                            if(d0<0)u0=cut;else u1=cut;
                        }
                    }
                    if(u1-u0<.001f)continue;
                    float RoofZ(float u){var p=Point(u);return a.Z+(Cross(p-a,c-a)*(b.Z-a.Z)+Cross(b-a,p-a)*(c.Z-a.Z))/area;}
                    float z0=RoofZ(u0),z1=RoofZ(u1),slope=(z1-z0)/(u1-u0);
                    sections.Add(new(u0,u1,slope,z0-slope*u0));
                }
            return sections;
        }

        private enum RoofSpan { All, Covered, Uncovered }

        // Sorts the cuts along a run and merges those closer than a sliver: two roof sections meeting
        // at 2.4999 and 2.5 made an interval too thin to keep, and skipping it left a hairline crack
        // through the whole gable (1599,1593, Britain).
        private static void SortBreaks(List<float> breaks)
        {
            breaks.Sort();
            int kept = 0;
            for (int i = 0; i < breaks.Count; i++)
                if (kept == 0 || breaks[i] - breaks[kept - 1] >= .001f) breaks[kept++] = breaks[i];
                else if (i == breaks.Count - 1) breaks[kept - 1] = breaks[i]; // keep the run's far end
            breaks.RemoveRange(kept, breaks.Count - kept);
        }

        // `source` without what lies above the lowest of `sections` (where any covers it).
        private static WorldModel ClipBy(WorldModel source,List<RoofSection> sections,bool alongY,float low,float high,
            RoofSpan span = RoofSpan.All)
        {
            float top=float.MinValue;foreach(var v in source.Vertices)top=Math.Max(top,v.Position.Z);
            bool cuts=false;foreach(var section in sections) if(Math.Min(section.At(section.Low),section.At(section.High))<top-.01f){cuts=true;break;}
            if(!cuts && span == RoofSpan.All) return source;
            var breaks=new List<float>{low,high};
            foreach(var section in sections){breaks.Add(section.Low);breaks.Add(section.High);}
            for(int i=0;i<sections.Count;i++)for(int j=i+1;j<sections.Count;j++)
            {
                var a=sections[i];var b=sections[j];float delta=a.Slope-b.Slope;
                if(Math.Abs(delta)<1e-6f)continue;
                float cut=(b.Intercept-a.Intercept)/delta;
                if(cut>Math.Max(a.Low,b.Low)&&cut<Math.Min(a.High,b.High))breaks.Add(cut);
            }
            SortBreaks(breaks);
            float U(WorldModel.Vertex v)=>alongY?v.Position.Y:v.Position.X;
            var vertices=new List<WorldModel.Vertex>();
            for(int t=0;t+2<source.Indices.Length;t+=3)
            {
                var triangle=new List<WorldModel.Vertex>{source.Vertices[source.Indices[t]],source.Vertices[source.Indices[t+1]],source.Vertices[source.Indices[t+2]]};
                float tu0=Math.Min(U(triangle[0]),Math.Min(U(triangle[1]),U(triangle[2]))),tu1=Math.Max(U(triangle[0]),Math.Max(U(triangle[1]),U(triangle[2])));
                for(int k=0;k+1<breaks.Count;k++)
                {
                    float b0=breaks[k],b1=breaks[k+1];
                    if(b1-b0<.0005f||b1<tu0-.001f||b0>tu1+.001f)continue;
                    bool first=k==0,last=k+2==breaks.Count;
                    // The interval's slice of the triangle (the outermost intervals reach past the model).
                    var piece=triangle;
                    if(!first || span == RoofSpan.Covered)piece=Clip(piece,v=>U(v)-b0);
                    if(!last || span == RoofSpan.Covered)piece=Clip(piece,v=>b1-U(v));
                    if(piece.Count<3)continue;
                    float mid=(b0+b1)/2,best=float.PositiveInfinity;RoofSection? under=null;
                    foreach(var section in sections)
                        if(mid>=section.Low&&mid<=section.High&&section.At(mid)<best){best=section.At(mid);under=section;}
                    if (span == RoofSpan.Covered && under == null || span == RoofSpan.Uncovered && under.HasValue) continue;
                    if(under is {} roof)piece=Clip(piece,v=>roof.At(U(v))+.05f-v.Position.Z);
                    for(int j=1;j+1<piece.Count;j++){vertices.Add(piece[0]);vertices.Add(piece[j]);vertices.Add(piece[j+1]);}
                }
            }
            if(vertices.Count>ushort.MaxValue) return span == RoofSpan.Covered ? Empty(source) : source;
            var indices=new ushort[vertices.Count];for(int i=0;i<indices.Length;i++)indices[i]=(ushort)i;
            return new WorldModel(vertices.ToArray(),indices,source.Page,source.ExactTile);
        }

        /// <summary>A filler texture: a model whose side faces are repeated in bands of Height from Bottom.</summary>
        internal readonly record struct Material(WorldModel Model,float Bottom,float Height,ushort Graphic=0,bool JoinBoards=false);

        internal readonly record struct RoofSection(float Low,float High,float Slope,float Intercept)
        {
            internal float At(float u)=>Slope*u+Intercept;
        }

        // The physical/shared fill owns eligibility. Visible contact follows
        // actual mesh undersides, which can differ from the source-fit prism.
        internal static List<WorldModel.Vertex> MeshFaces(WorldModel source,IReadOnlyList<Cover> roofs,Material material)
        {
            float crown=float.MinValue;foreach(var v in source.Vertices)crown=Math.Max(crown,v.Position.Z);
            var bounds=Bounds(source);bool alongY=bounds.Max.Y-bounds.Min.Y>=bounds.Max.X-bounds.Min.X;
            var maps=new[]{FaceMap.Find(material.Model,-1),FaceMap.Find(material.Model,1)};
            maps[0]??=maps[1];maps[1]??=maps[0];if(maps[0]==null)return null;
            float low=alongY?bounds.Min.Y:bounds.Min.X,high=alongY?bounds.Max.Y:bounds.Max.X;
            float cross0=alongY?bounds.Min.X:bounds.Min.Y,cross1=alongY?bounds.Max.X:bounds.Max.Y;
            float contact=Math.Max(1,cross1-cross0);
            var output=new List<WorldModel.Vertex>();
            for(int side=0;side<2;side++)
            {
                float across=side==0?cross0:cross1;
                var sections=new List<RoofSection>();
                foreach(var cover in roofs)
                    for(int i=0;i<cover.Model.Indices.Length;i+=3)
                    {
                        var va=cover.Model.Vertices[cover.Model.Indices[i]];
                        if(va.Normal.Z>=-.1f)continue;
                        var a=va.Position+cover.Offset;var b=cover.Model.Vertices[cover.Model.Indices[i+1]].Position+cover.Offset;
                        var c=cover.Model.Vertices[cover.Model.Indices[i+2]].Position+cover.Offset;
                        float area=Cross(b-a,c-a);if(Math.Abs(area)<.001f)continue;
                        float Across(Vector3 p)=>alongY?p.X:p.Y;
                        float minCross=Math.Min(Across(a),Math.Min(Across(b),Across(c))),maxCross=Math.Max(Across(a),Math.Max(Across(b),Across(c)));
                        float sample=Math.Clamp(across,minCross,maxCross);
                        if(Math.Abs(sample-across)>contact+.01f)continue;
                        Vector3 Point(float u,float cross)=>alongY?new(cross,u,0):new(u,cross,0);
                        float u0=low,u1=high,sign=Math.Sign(area);
                        // Register only across the wall thickness. Expanding all
                        // triangle edges also borrowed higher tiles along the run.
                        foreach(var edge in new[]{(a,b),(b,c),(c,a)})
                        {
                            float d0=sign*Cross(edge.Item2-edge.Item1,Point(u0,sample)-edge.Item1)+.001f;
                            float d1=sign*Cross(edge.Item2-edge.Item1,Point(u1,sample)-edge.Item1)+.001f;
                            if(d0<0&&d1<0){u1=u0;break;}
                            if((d0<0)!=(d1<0))
                            {
                                float cut=u0+(u1-u0)*d0/(d0-d1);
                                if(d0<0)u0=cut;else u1=cut;
                            }
                        }
                        if(u1-u0<.001f)continue;
                        float RoofZ(float u)
                        {
                            var p=Point(u,across);
                            return a.Z+(Cross(p-a,c-a)*(b.Z-a.Z)+Cross(b-a,p-a)*(c.Z-a.Z))/area;
                        }
                        float z0=RoofZ(u0),z1=RoofZ(u1),slope=(z1-z0)/(u1-u0);
                        sections.Add(new(u0,u1,slope,z0-slope*u0));
                    }
                var breaks=new List<float>();foreach(var s in sections)
                {
                    breaks.Add(s.Low);breaks.Add(s.High);
                    if(Math.Abs(s.Slope)>1e-6f)
                    {
                        float cut=(crown-s.Intercept)/s.Slope;
                        if(cut>s.Low+.001f&&cut<s.High-.001f)breaks.Add(cut);
                    }
                }
                for(int i=0;i<sections.Count;i++)for(int j=i+1;j<sections.Count;j++)
                {
                    var a=sections[i];var b=sections[j];float delta=a.Slope-b.Slope;
                    if(Math.Abs(delta)<1e-6f)continue;
                    float cut=(b.Intercept-a.Intercept)/delta;
                    if(cut>Math.Max(a.Low,b.Low)+.001f&&cut<Math.Min(a.High,b.High)-.001f)breaks.Add(cut);
                }
                SortBreaks(breaks);
                var normal=alongY?new Vector3(side==0?-1:1,0,0):new Vector3(0,side==0?-1:1,0);
                var map=maps[side].Value;
                for(int k=0;k+1<breaks.Count;k++)
                {
                    float u0=breaks[k],u1=breaks[k+1];if(u1-u0<.001f)continue;
                    float mid=(u0+u1)/2,best=float.PositiveInfinity;RoofSection? chosen=null;
                    foreach(var section in sections)
                        if(mid>=section.Low&&mid<=section.High&&section.At(mid)<best){best=section.At(mid);chosen=section;}
                    if(chosen is not {} top||best<=crown+.001f)continue;
                    float z0=top.At(u0),z1=top.At(u1);
                    var face=new List<(float U,float Z)> {(u0,crown),(u1,crown),(u1,z1),(u0,z0)};
                    for(float band=crown;band<Math.Max(z0,z1)-.001f;band+=material.Height)
                    {
                        float bottom=band;
                        var slice=ClipUZ(ClipUZ(face,v=>v.Z-bottom),v=>bottom+material.Height-v.Z);
                        if(slice.Count<3)continue;
                        WorldModel.Vertex V((float U,float Z) p)=>map.Vertex(alongY?new(across,p.U,p.Z):new(p.U,across,p.Z),normal,p.U,material.Bottom+p.Z-bottom);
                        for(int j=1;j+1<slice.Count;j++)
                        {
                            var a=V(slice[0]);var b=V(slice[j]);var c=V(slice[j+1]);
                            var n=Vector3.Cross(b.Position-a.Position,c.Position-a.Position);if(n.LengthSquared()<1e-8f)continue;
                            if(Vector3.Dot(n,normal)*map.Winding<0)(b,c)=(c,b);
                            output.Add(a);output.Add(b);output.Add(c);
                        }
                    }
                }
            }
            return output.Count==0?null:output;
        }

        // The material reads the building around the wall (RunReach tiles), not the peeling: kept
        // apart from the fill, which is redone whenever the peeling changes.
        private static Material MaterialCached(GameObject wall,WorldModel source,Cache cache)
        {
            ulong area=AreaOf(wall);
            if(cache.MaterialSource==source&&cache.MaterialArea==area&&cache.MaterialX==wall.X&&cache.MaterialY==wall.Y&&cache.MaterialZ==wall.Z)
                return cache.Material;
            cache.Material=MaterialFor(wall,source);cache.MaterialSource=source;cache.MaterialArea=area;
            cache.MaterialX=wall.X;cache.MaterialY=wall.Y;cache.MaterialZ=wall.Z;
            return cache.Material;
        }

        // The filler family of the wall's building (its walls connected to this one, up to RunReach
        // tiles away): its gable courses (short courses standing on its walls under its roofs) when it
        // has any, else its most common full-height plain wall, else the wall itself.
        private static Material MaterialFor(GameObject wall,WorldModel source)
        {
            var map=wall.World.Map;
            int lowZ=wall.Z-2*RoofReach,highZ=wall.Z+HeightOf(wall)+3*RoofReach;
            var courses=new Dictionary<ushort,(int Count,WorldModel Model)>();var walls=new Dictionary<ushort,(int Count,WorldModel Model)>();
            var seen=new HashSet<(int,int)> {(wall.X,wall.Y)};var queue=new Queue<(int X,int Y)>();queue.Enqueue((wall.X,wall.Y));
            // The building is the walls of this wall's material (its tiledata name) connected to it: a
            // neighbour of another material touching it is another building. Strength and Steel's
            // plaster gable took the wooden courses of the guild hall beside it.
            string family=Client.Game.UO.FileManager.TileData.StaticData[wall.Graphic].Name;
            while(queue.Count>0)
            {
                var (x,y)=queue.Dequeue();bool building=x==wall.X&&y==wall.Y;
                for(var obj=map.GetTile(x,y,false);obj!=null;obj=obj.TNext)
                    if(Structural(obj)&&obj.Z>=lowZ&&obj.Z<=highZ&&IsWallClass(ShapeOf(obj.Graphic))
                        &&Client.Game.UO.FileManager.TileData.StaticData[obj.Graphic].Name==family) { building=true;break; }
                if(!building) continue;
                for(var obj=map.GetTile(x,y,false);obj!=null;obj=obj.TNext)
                {
                    if(!Structural(obj)||obj.Z<lowZ||obj.Z>highZ) continue;
                    var shape=ShapeOf(obj.Graphic);
                    if(!IsWallClass(shape)) continue;
                    if(IsWindow(obj,shape)||!WorldModelRenderer.TryGetLightGeometry(obj,out var model)||model.Vertices.Length==0) continue;
                    int height=HeightOf(obj);
                    // Full walls of the building's own material only: a basement's stone walls under a
                    // plaster house outnumbered its plaster walls.
                    var counts=shape.Class==PieceClass.LowWall&&height<=10&&StandsOnWall(map,obj)&&RoofOver(map,obj)?courses
                        :shape.Class==PieceClass.Wall&&height>=10&&Client.Game.UO.FileManager.TileData.StaticData[obj.Graphic].Name==family?walls:null;
                    if(counts!=null) counts[obj.Graphic]=(counts.TryGetValue(obj.Graphic,out var c)?c.Count+1:1,model);
                }
                if(!building) continue;
                for(int dy=-1;dy<=1;dy++) for(int dx=-1;dx<=1;dx++)
                {
                    var next=(x+dx,y+dy);
                    if(Math.Abs(next.Item1-wall.X)<=RunReach&&Math.Abs(next.Item2-wall.Y)<=RunReach&&seen.Add(next)) queue.Enqueue(next);
                }
            }
            static (WorldModel Model,ushort Graphic) MostCommon(Dictionary<ushort,(int Count,WorldModel Model)> counts)
            {
                ushort best=0;int most=0;WorldModel model=null;
                foreach(var pair in counts)
                    if(pair.Value.Count>most||pair.Value.Count==most&&pair.Key<best) { best=pair.Key;most=pair.Value.Count;model=pair.Value.Model; }
                return (model,best);
            }
            // The building's full wall, so the fill continues the wall below; its courses only when
            // they are another material (a visible element of the building of their own).
            var course=MostCommon(courses);var plain=MostCommon(walls);
            bool ownCourses=course.Model!=null&&(plain.Model==null
                ||!string.Equals(Client.Game.UO.FileManager.TileData.StaticData[course.Graphic].Name?.Trim(),family?.Trim(),StringComparison.OrdinalIgnoreCase));
            var pick=ownCourses?course:plain.Model!=null?plain:(source,wall.Graphic);
            return MaterialBand(pick.Item1, pick.Item2);
        }

        private static Material MaterialBand(WorldModel chosen, ushort graphic)
        {
            float top=float.NegativeInfinity,bottom=float.PositiveInfinity;
            foreach(var v in chosen.Vertices) { top=Math.Max(top,v.Position.Z);bottom=Math.Min(bottom,v.Position.Z); }
            float tall=top-bottom;
            // A short course repeats whole; a full wall repeats a band from its middle (its top and bottom carry trim).
            return tall<=10?new Material(chosen,bottom,Math.Max(.5f,tall),graphic):new Material(chosen,bottom+(tall-6)/2,6,graphic);
        }

        private static bool StandsOnWall(Map.Map map,GameObject obj)
        {
            for(var below=map.GetTile(obj.X,obj.Y,false);below!=null;below=below.TNext)
                if(below!=obj&&Structural(below)&&below.Z<obj.Z&&below.Z+HeightOf(below)>=obj.Z-1&&IsWallClass(ShapeOf(below.Graphic))) return true;
            return false;
        }

        private static bool RoofOver(Map.Map map,GameObject obj)
        {
            for(int dy=-1;dy<=1;dy++) for(int dx=-1;dx<=1;dx++)
                for(var roof=map.GetTile(obj.X+dx,obj.Y+dy,false);roof!=null;roof=roof.TNext)
                    if(Structural(roof)&&roof.Z>=obj.Z&&roof.Z<=obj.Z+RoofReach&&ShapeOf(roof.Graphic)?.Class==PieceClass.Roof) return true;
            return false;
        }

        // The fill's faces along the wall's two long sides, from its crown up to each drawn part's
        // roof plane, cut into bands of the material and textured from the material's own side faces.
        internal static List<WorldModel.Vertex> Faces(GableFillResult fill,bool[] drawn,WorldModel wall,Material material)
        {
            const float unit=ShapeGeometry.Unit;
            bool alongY=fill.AlongY;
            // The faces stand on the wall model's own sides, which may differ from the shared band by a cell.
            var bounds=Bounds(wall);
            float m0=alongY?bounds.Min.X:bounds.Min.Y,m1=alongY?bounds.Max.X:bounds.Max.Y;
            if(m1-m0<.5f) { m0=fill.Thickness0;m1=fill.Thickness1; }
            var maps=new FaceMap?[2] {FaceMap.Find(material.Model,-1),FaceMap.Find(material.Model,1)};
            maps[0]??=maps[1];maps[1]??=maps[0];
            if(maps[0]==null) return null;
            float crown=fill.Crown;
            var output=new List<WorldModel.Vertex>();
            var geometry=fill.Geometry;
            for(int i=0;i<geometry.Parts.Length;i++)
            {
                var prism=geometry.Parts[i].Prism;
                if(prism==null||!drawn[fill.PartRoof[i]]) continue;
                var footprint=prism.Footprint;
                for(int k=0;k<footprint.Length;k++)
                {
                    var p=footprint[k];var q=footprint[(k+1)%footprint.Length];
                    float pa=(alongY?p[0]:p[1])/unit,qa=(alongY?q[0]:q[1])/unit;
                    int side=Math.Abs(pa-fill.Thickness0)<.01f&&Math.Abs(qa-fill.Thickness0)<.01f?0
                        :Math.Abs(pa-fill.Thickness1)<.01f&&Math.Abs(qa-fill.Thickness1)<.01f?1:-1;
                    if(side<0) continue;
                    float pu=(alongY?p[1]:p[0])/unit,qu=(alongY?q[1]:q[0])/unit;
                    float pt=Math.Max(crown,PlaneZ(prism.Upper,p)),qt=Math.Max(crown,PlaneZ(prism.Upper,q));
                    if(pt<=crown+.01f&&qt<=crown+.01f||Math.Abs(pu-qu)<.01f) continue;
                    var face=new List<(float U,float Z)> {(pu,crown),(qu,crown),(qu,qt),(pu,pt)};
                    float across=side==0?m0:m1;
                    var normal=alongY?new Vector3(side==0?-1:1,0,0):new Vector3(0,side==0?-1:1,0);
                    var map=maps[side].Value;
                    float high=Math.Max(pt,qt);
                    for(float low=crown;low<high-.01f;low+=material.Height)
                    {
                        float band=low;
                        var slice=ClipUZ(ClipUZ(face,v=>v.Z-band),v=>band+material.Height-v.Z);
                        if(slice.Count<3) continue;
                        var vertices=new WorldModel.Vertex[slice.Count];
                        for(int j=0;j<slice.Count;j++)
                        {
                            var (u,z)=slice[j];
                            var position=alongY?new Vector3(across,u,z):new Vector3(u,across,z);
                            vertices[j]=map.Vertex(position,normal,u,material.Bottom+(z-band));
                        }
                        for(int j=1;j+1<vertices.Length;j++)
                        {
                            var a=vertices[0];var b=vertices[j];var c=vertices[j+1];
                            var n=Vector3.Cross(b.Position-a.Position,c.Position-a.Position);
                            if(n.LengthSquared()<1e-8f) continue;
                            // The material's own winding for an outward face.
                            if(Vector3.Dot(n,normal)*map.Winding<0) (b,c)=(c,b);
                            output.Add(a);output.Add(b);output.Add(c);
                        }
                    }
                }
            }
            return output.Count==0?null:output;
        }

        private static float PlaneZ(int[] plane,int[] p) =>
            (float)(((double)plane[0]*p[0]+(double)plane[1]*p[1]+plane[3])/plane[2]/ShapeGeometry.Unit);

        private static List<(float U,float Z)> ClipUZ(List<(float U,float Z)> input,Func<(float U,float Z),float> distance)
        {
            var output=new List<(float U,float Z)>();if(input.Count==0) return output;
            var previous=input[^1];float d0=distance(previous);
            foreach(var current in input)
            {
                float d1=distance(current);
                if((d0>=0)!=(d1>=0))
                {
                    float t=d0/(d0-d1);
                    output.Add((previous.U+(current.U-previous.U)*t,previous.Z+(current.Z-previous.Z)*t));
                }
                if(d1>=0) output.Add(current);
                previous=current;d0=d1;
            }
            return output;
        }

        // A material side face's texture as an affine function of (run coordinate, Z): the side whose
        // normal points along the material's own thin axis with the given sign.
        internal readonly struct FaceMap
        {
            private readonly Vector3 _u,_v; // UV = (u·(run, z, 1), v·(run, z, 1))
            private readonly WorldModel.Vertex _template;
            internal readonly float Winding;
            private FaceMap(Vector3 u,Vector3 v,WorldModel.Vertex template,float winding) { _u=u;_v=v;_template=template;Winding=winding; }

            internal WorldModel.Vertex Vertex(Vector3 position,Vector3 normal,float run,float z)
            {
                var p=new Vector3(run,z,1);
                return _template with { Position=position,Normal=normal,UV=new Vector2(Vector3.Dot(_u,p),Vector3.Dot(_v,p)) };
            }

            internal static FaceMap? Find(WorldModel model,int sign,bool? alongY = null, bool cap = false)
            {
                var bounds=Bounds(model);var size=bounds.Max-bounds.Min;
                bool runsAlongY=alongY ?? size.Y>=size.X; // the material's run; its sides face across it
                var axis=cap ? Vector3.UnitZ : runsAlongY?Vector3.UnitX:Vector3.UnitY;
                FaceMap? best=null;float bestArea=0;
                for(int i=0;i+2<model.Indices.Length;i+=3)
                {
                    var a=model.Vertices[model.Indices[i]];var b=model.Vertices[model.Indices[i+1]];var c=model.Vertices[model.Indices[i+2]];
                    var n=Vector3.Cross(b.Position-a.Position,c.Position-a.Position);
                    float area=n.Length();
                    if(area<1e-4f||a.Role==10) continue; // Role 10: glazing
                    if(Vector3.Dot(a.Normal,axis)*sign<.9f) continue;
                    float Run(in WorldModel.Vertex v) => runsAlongY?v.Position.Y:v.Position.X;
                    // Coping uses the depth across the wall as its second coordinate.
                    float Across(in WorldModel.Vertex v) => !cap ? v.Position.Z : runsAlongY ? v.Position.X : v.Position.Y;
                    var m=new Matrix(Run(a),Across(a),1,0, Run(b),Across(b),1,0, Run(c),Across(c),1,0, 0,0,0,1);
#if GODOT
                    if (area <= bestArea || Math.Abs(m.GetDeterminant()) < 1e-4f || !Matrix.Invert(m, out var inverse)) continue;
#else
                    if(Math.Abs(m.Determinant())<1e-4f||area<=bestArea) continue;
                    var inverse=Matrix.Invert(m);
#endif
                    Vector3 Solve(float ua,float ub,float uc) =>
                        new(inverse.M11*ua+inverse.M12*ub+inverse.M13*uc,inverse.M21*ua+inverse.M22*ub+inverse.M23*uc,inverse.M31*ua+inverse.M32*ub+inverse.M33*uc);
                    var u=Solve(a.UV.X,b.UV.X,c.UV.X);var v=Solve(a.UV.Y,b.UV.Y,c.UV.Y);
                    best=new FaceMap(u,v,a,Math.Sign(Vector3.Dot(n,a.Normal)));bestArea=area;
                }
                return best;
            }
        }

        internal static WorldModel Extend(WorldModel source,IReadOnlyList<Cover> roofs,float band=3)
        {
            if(roofs.Count==0||source.Vertices.Length==0) return source;
            float crown=float.NegativeInfinity;
            foreach(var v in source.Vertices) crown=Math.Max(crown,v.Position.Z);
            if(band<=0)return source;
            var footprint=Bounds(source);
            // Roof meshes follow their art silhouette, so adjoining underside
            // triangles can stop short of a wall face. Register contact across
            // the wall's thickness; every generated face still stays inside the
            // original wall footprint.
            float contact=Math.Max(1,Math.Min(footprint.Max.X-footprint.Min.X,footprint.Max.Y-footprint.Min.Y));
            var vertices=new List<WorldModel.Vertex>(source.Vertices);var indices=new List<ushort>(source.Indices);
            var templates=new List<WorldModel.Vertex[]>();
            for(int i=0;i<source.Indices.Length;i+=3)
                templates.Add(new[] {source.Vertices[source.Indices[i]],source.Vertices[source.Indices[i+1]],source.Vertices[source.Indices[i+2]]});
            foreach(var cover in roofs)
            {
                var roof=cover.Model;
                for(int ri=0;ri<roof.Indices.Length;ri+=3)
                {
                    var ra=roof.Vertices[roof.Indices[ri]];if(ra.Normal.Z>=-.1f) continue;
                    Vector3 a=ra.Position+cover.Offset,b=roof.Vertices[roof.Indices[ri+1]].Position+cover.Offset,
                        c=roof.Vertices[roof.Indices[ri+2]].Position+cover.Offset;
                    float cross=Cross(b-a,c-a);if(Math.Abs(cross)<.001f) continue;
                    float high=Math.Max(a.Z,Math.Max(b.Z,c.Z));if(high<=crown+.02f) continue;
                    float sign=Math.Sign(cross);
                    float Edge(Vector3 p,Vector3 from,Vector3 to)
                    {
                        var d=to-from;
                        return sign*Cross(d,p-from)+contact*(float)Math.Sqrt(d.X*d.X+d.Y*d.Y);
                    }
                    float RoofZ(Vector3 p) => a.Z+(Cross(p-a,c-a)*(b.Z-a.Z)+Cross(b-a,p-a)*(c.Z-a.Z))/cross;
                    foreach(var template in templates)
                    {
                        var va=template[0];if(Math.Abs(va.Normal.Z)>.2f) continue;
                        var vb=template[1];var vc=template[2];
                        if(Math.Max(va.Position.Z,Math.Max(vb.Position.Z,vc.Position.Z))<crown-.01f) continue;
                        var strip=Clip(new() {va,vb,vc},v=>v.Position.Z-(crown-band));
                        if(strip.Count<3) continue;
                        for(float lift=band;lift<high-crown+band;lift+=band)
                        {
                            var polygon=new List<WorldModel.Vertex>();
                            foreach(var v in strip) polygon.Add(v with { Position=v.Position+Vector3.UnitZ*lift });
                            polygon=Clip(polygon,v=>Edge(v.Position,a,b));
                            polygon=Clip(polygon,v=>Edge(v.Position,b,c));
                            polygon=Clip(polygon,v=>Edge(v.Position,c,a));
                            // Pushing a sliver's three edges out by `contact` stretches its sharp
                            // corners far past it: bound the reach to its own box, `contact` wider (a
                            // partition a tile from the eave rose in a stair of strips).
                            polygon=Clip(polygon,v=>v.Position.X-(Math.Min(a.X,Math.Min(b.X,c.X))-contact));
                            polygon=Clip(polygon,v=>Math.Max(a.X,Math.Max(b.X,c.X))+contact-v.Position.X);
                            polygon=Clip(polygon,v=>v.Position.Y-(Math.Min(a.Y,Math.Min(b.Y,c.Y))-contact));
                            polygon=Clip(polygon,v=>Math.Max(a.Y,Math.Max(b.Y,c.Y))+contact-v.Position.Y);
                            polygon=Clip(polygon,v=>RoofZ(v.Position)-v.Position.Z+.01f);
                            if(polygon.Count<3) continue;
                            for(int j=1;j+1<polygon.Count;j++)
                            {
                                if(Vector3.Cross(polygon[j].Position-polygon[0].Position,polygon[j+1].Position-polygon[0].Position).LengthSquared()<1e-8f) continue;
                                if(vertices.Count>ushort.MaxValue-3) return source;
                                foreach(var v in new[] {polygon[0],polygon[j],polygon[j+1]})
                                { if(vertices.Count>ushort.MaxValue-1) return source;indices.Add((ushort)vertices.Count);vertices.Add(v); }
                            }
                        }
                    }
                }
            }
            return vertices.Count==source.Vertices.Length?source:new WorldModel(vertices.ToArray(),indices.ToArray(),source.Page);
        }

        private static float Cross(Vector3 a,Vector3 b) => a.X*b.Y-a.Y*b.X;
        private static List<WorldModel.Vertex> Clip(List<WorldModel.Vertex> input,Func<WorldModel.Vertex,float> distance)
        {
            var output=new List<WorldModel.Vertex>();if(input.Count==0) return output;
            var previous=input[^1];float d0=distance(previous);
            foreach(var current in input)
            {
                float d1=distance(current);
                if((d0>=0)!=(d1>=0))
                {
                    float t=d0/(d0-d1);
                    output.Add(previous with { Position=Vector3.Lerp(previous.Position,current.Position,t),UV=Vector2.Lerp(previous.UV,current.UV,t) });
                }
                if(d1>=0) output.Add(current);
                previous=current;d0=d1;
            }
            return output;
        }
    }
}
