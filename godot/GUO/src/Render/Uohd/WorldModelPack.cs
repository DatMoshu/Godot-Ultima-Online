// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace GUO.Renderer.Uohd
{
    // CPU representation of the version 1 pack. Page textures are deliberately loaded by
    // the renderer, which owns the graphics device and their lifetime.
    internal sealed class WorldModelPack
    {
        public readonly record struct Vertex(float X, float Y, float Z, float U, float V,
            sbyte NX, sbyte NY, sbyte NZ, byte Role, byte Flags);
        public readonly record struct Graphic(ushort Id, ushort Page, uint FirstVertex, uint VertexCount,
            uint FirstIndex, uint IndexCount, float MinX, float MinY, float MinZ,
            float MaxX, float MaxY, float MaxZ, uint Flags)
        {
            public int QuarterTurns => (int)((Flags >> 3) & 3);
        }
        public readonly record struct Boundary(ushort Graphic, byte Plane, float A0, float A1,
            float Z0, float Z1, uint FirstIndex, uint IndexCount);

        public Graphic[] Graphics { get; private set; }
        public Vertex[] Vertices { get; private set; }
        public ushort[] Indices { get; private set; }
        public Boundary[] Boundaries { get; private set; }
        public uint PageCount { get; private set; }

        private WorldModelPack() { }

        public static WorldModelPack Load(Stream stream)
        {
            // Magic, version, counts and the exact file length are validated by the shared reader before
            // any array is allocated; it throws InvalidDataException like the old inline checks.
            var header = global::Uohd.WorldModels.WorldModelPack.ReadHeader(stream);
            uint graphics = header.GraphicCount, vertices = header.VertexCount, indices = header.IndexCount;
            uint pages = header.PageCount, boundaries = header.BoundaryCount;
            using var reader = new BinaryReader(stream, Encoding.UTF8, true);
            var pack = new WorldModelPack { Graphics = new Graphic[checked((int)graphics)], Vertices = new Vertex[checked((int)vertices)],
                Indices = new ushort[checked((int)indices)], Boundaries = new Boundary[checked((int)boundaries)], PageCount = pages };
            for (int i = 0; i < pack.Graphics.Length; i++)
            {
                var g = new Graphic(reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt32(), reader.ReadUInt32(),
                    reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadUInt32());
                if (!global::Uohd.WorldModels.WorldModelPack.IsValidGraphicRecord(header, i, i > 0 ? pack.Graphics[i - 1].Id : (ushort)0,
                        g.Id, g.Page, g.FirstVertex, g.VertexCount, g.FirstIndex, g.IndexCount))
                    throw new InvalidDataException("Invalid graphic table");
                pack.Graphics[i] = g;
            }
            for (int i = 0; i < pack.Vertices.Length; i++)
            {
                pack.Vertices[i] = new Vertex(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSByte(), reader.ReadSByte(), reader.ReadSByte(), reader.ReadByte(), reader.ReadByte());
                stream.Seek(7, SeekOrigin.Current);
            }
            for (int i = 0; i < pack.Indices.Length; i++) pack.Indices[i] = reader.ReadUInt16();
            foreach (var g in pack.Graphics)
                if (!global::Uohd.WorldModels.WorldModelPack.AreValidRelativeIndices(pack.Indices, g.FirstIndex, g.IndexCount, g.VertexCount))
                    throw new InvalidDataException("Invalid relative index");
            var lookup = new Dictionary<ushort, Graphic>();
            foreach (var g in pack.Graphics) lookup.Add(g.Id, g);
            for (int i = 0; i < pack.Boundaries.Length; i++)
            {
                ushort id = reader.ReadUInt16(); byte plane = reader.ReadByte(); reader.ReadByte();
                var b = new Boundary(id, plane, reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadUInt32(), reader.ReadUInt32());
                if (!lookup.TryGetValue(id, out var g) || !global::Uohd.WorldModels.WorldModelPack.IsValidBoundaryRecord(plane, b.FirstIndex, b.IndexCount, g.IndexCount))
                    throw new InvalidDataException("Invalid boundary table");
                pack.Boundaries[i] = b;
            }
            return pack;
        }
    }
}
