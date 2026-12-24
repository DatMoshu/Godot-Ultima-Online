// SPDX-License-Identifier: BSD-2-Clause
using System;
using GUO.Compat;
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
            WorldModelMasonryJoins.Apply(graphic.Id, vertices);
            return new WorldModel(vertices, indices, graphic.Page, (graphic.Flags & 4) != 0);
        }
    }
}
