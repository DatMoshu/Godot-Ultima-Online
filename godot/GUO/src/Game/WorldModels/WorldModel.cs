// SPDX-License-Identifier: BSD-2-Clause
using System;
using GUO.Compat;
using FurniturePlacement = Uohd.WorldModels.FurniturePlacement;
using GUO.Renderer.Uohd;

namespace GUO.Game.WorldModels
{
    using Vector2 = System.Numerics.Vector2;
    using Vector3 = System.Numerics.Vector3;

    // Local coordinates are fine units in X/Y and UO height units in Z.
    internal sealed class WorldModel
    {
        public readonly record struct Vertex(Vector3 Position, Vector3 Normal, Color Color, Vector2 UV, byte Role, byte Flags);
        public Vertex[] Vertices { get; }
        public ushort[] Indices { get; }
        public ushort Page { get; }
        public bool ExactTile { get; }
        public WorldModel(Vertex[] vertices, ushort[] indices, ushort page = 0, bool exactTile = false)
        { Vertices = vertices; Indices = indices; Page = page; ExactTile = exactTile; }

        // As the views draw it: tiles, height up. Walking copies the shapes of thousands of objects, so this is worked out once.
        internal sealed record Drawn(Godot.Vector3[] Points, Godot.Vector3[] Normals, Godot.Vector2[] Uv, bool[] BothSides);

        private Drawn _drawn;

        /// <summary>The same shape with its paint on another page.</summary>
        internal WorldModel On(ushort page) => new(Vertices, Indices, page, ExactTile) { _drawn = _drawn };

        internal Drawn Ready => _drawn ??= Prepare();

        private Drawn Prepare()
        {
            int count = Vertices.Length;
            var (points, normals, uv, sides) = (new Godot.Vector3[count], new Godot.Vector3[count], new Godot.Vector2[count], new bool[count]);
            for (int i = 0; i < count; i++)
            {
                ref readonly var v = ref Vertices[i];
                points[i] = new Godot.Vector3(v.Position.X / 22, v.Position.Z * WorldView.Height, v.Position.Y / 22);
                normals[i] = new Godot.Vector3(v.Normal.X, v.Normal.Z, v.Normal.Y).Normalized();
                uv[i] = new Godot.Vector2(v.UV.X, v.UV.Y);
                sides[i] = (v.Flags & 1) != 0;
            }
            return new Drawn(points, normals, uv, sides);
        }

        // The fitted single spans about -18..21 and the four-poster -22..23
        // along the bed. Give the full-length pose ~50 fine units, transforming
        // all pieces about the same seam so the boards and bedding stay joined.
        private static void FitBed(ushort graphic, WorldModel.Vertex[] vertices)
        {
            Uohd.BedPose.BedDefinition.TryGetAxis(graphic, out bool alongX);
            Uohd.BedPose.BedDefinition.CenterOffset(graphic, out int cx, out int cy);
            bool single = cx == 0 || cy == 0;
            float scale = single ? 1.30f : 1.16f;
            float center = 11 + (alongX ? cx : cy);
            Vector3 axis = alongX ? Vector3.UnitX : Vector3.UnitY;
            Vector3 across = alongX ? Vector3.UnitY : Vector3.UnitX;
            // Remove the source meshes' off-centre fit relative to the tile grid.
            Vector3 shift = single ? -2.25f * axis : -.5f * axis - 2.5f * across;
            for (int i = 0; i < vertices.Length; i++)
            {
                var v = vertices[i];
                // The pillowless quilt is 6.608 Z at its seam. Match the
                // other slices (6.560) and keep its cap inside the skirt.
                if (FurniturePlacement.TryGetQuiltSeamCorrection(graphic, out float seamY, out float seamZ))
                    v = v with { Position = v.Position + new Vector3(0, seamY, seamZ) };
                var position = v.Position + shift + axis * ((Vector3.Dot(v.Position, axis) - center) * (scale - 1));
                var normal = v.Normal + axis * (Vector3.Dot(v.Normal, axis) * (1 / scale - 1));
                if (normal.LengthSquared() > 0) normal = Vector3.Normalize(normal);
                vertices[i] = v with { Position = position, Normal = normal };
            }
        }

        internal static bool IsFourPoster(ushort graphic) =>
            graphic is 0xA78 or 0xA79 or 0xA7B or 0xA7C or 0xA7D or 0xA7E or 0xA7F or 0xA82 or 0xA83;

        internal static bool IsFittedBed(ushort graphic) =>
            graphic is 0xA5C or 0xA5D or 0xA62 or 0xA63 or 0xA66 or 0xA68 or 0xA69 or 0xA6A or 0xA6B ||
            IsFourPoster(graphic);

        public static WorldModel FromPack(WorldModelPack pack, WorldModelPack.Graphic graphic)
        {
            var vertices = new Vertex[checked((int)graphic.VertexCount)];
            var indices = new ushort[checked((int)graphic.IndexCount)];
            for (int i = 0; i < vertices.Length; i++)
            {
                var v = pack.Vertices[graphic.FirstVertex + i];
                var position = new Vector3(v.X, v.Y, v.Z);
                var normal = new Vector3(v.NX / 127f, v.NY / 127f, v.NZ / 127f);
                for (int turn = 0; turn < graphic.QuarterTurns; turn++)
                {
                    position = new Vector3(22 - position.Y, position.X, position.Z);
                    normal = new Vector3(-normal.Y, normal.X, normal.Z);
                }
                vertices[i] = new Vertex(position, normal, Color.White,
                    new Vector2(v.U, v.V), v.Role, v.Flags);
            }
            Array.Copy(pack.Indices, graphic.FirstIndex, indices, 0, indices.Length);
            if (IsFittedBed(graphic.Id)) FitBed(graphic.Id, vertices);
            WorldModelMasonryJoins.Apply(graphic.Id, vertices);
            return new WorldModel(vertices, indices, graphic.Page, (graphic.Flags & 4) != 0);
        }
    }
}
