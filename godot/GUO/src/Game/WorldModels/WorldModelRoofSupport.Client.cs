// SPDX-License-Identifier: BSD-2-Clause
using System;
using GUO.Game.GameObjects;
using GUO.Game.Movement;
using ModelStore = GUO.Renderer.Uohd.WorldModels;

namespace GUO.Game.WorldModels;

using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

// The shared solver runs synchronously during the world gather. Keep the
// model pack scoped to that gather and use GUO's actual draw cutoffs.
internal static partial class WorldModelRoofSupport
{
    internal static bool Filling => WorldModelRenderer.Models != null;
    private static int _maxZ;
    private static (int, int, int) VisibilityFor(GameObject o) => (_maxZ, o.World.RoofPeeling.Revision, Occlusion.RoofCutaway.Revision);
    private static bool HiddenPiece(GameObject o) => o.Z >= _maxZ || !o.AllowedToDraw
        || o.World.RoofPeeling.ShouldPeel(o) || Occlusion.RoofCutaway.Hides(o);
    internal static bool HiddenRoof(GameObject o) => HiddenPiece(o) || !WorldModelRenderer.Models.Enabled(o.Graphic, true, false);

    internal static void Begin(ModelStore models, int maxZ)
    {
        if (models != null) ClientFootprintSource.EnsureShapes();
        _maxZ = maxZ;
        WorldModelRenderer.Models = models;
    }

    internal static void End() => WorldModelRenderer.Models = null;
}

internal static class WorldModelRenderer
{
    internal static ModelStore Models { get; set; }

    internal static bool TryGetGraphicGeometry(ushort graphic, out WorldModel model) =>
        Models.TryGeometry(graphic, out model);

    internal static bool TryGetLightGeometry(GameObject obj, out WorldModel model)
    {
        if (WorldModelRoofSupport.TryGetLogWall(obj, obj.Graphic, out model)) return true;
        if (!TryGetGraphicGeometry(obj.Graphic, out model)) return false;
        if (WorldModelMasonryJoins.Contains(obj.Graphic))
            model = WorldModelMasonryJoins.PlaceCourse(obj, model);
        return true;
    }

    internal static bool TriangleWeights(Vector2 p, Vector2 a, Vector2 b, Vector2 c, out Vector3 weights)
    {
        static float Cross(Vector2 u, Vector2 v) => u.X * v.Y - u.Y * v.X;
        float area = Cross(b - a, c - a);
        weights = default;
        if (!float.IsFinite(area) || Math.Abs(area) < .00001f) return false;
        float u = Cross(b - p, c - p) / area;
        float v = Cross(c - p, a - p) / area;
        weights = new Vector3(u, v, 1 - u - v);
        return u >= 0 && v >= 0 && u + v <= 1;
    }
    internal static bool TriangleContains(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        => TriangleWeights(p, a, b, c, out _);
}
