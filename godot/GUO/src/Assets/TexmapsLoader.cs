// SPDX-License-Identifier: BSD-2-Clause

using GUO.IO;
using GUO.Utility;
using GUO.Utility.Buffers;
using System;
using System.IO;
using System.Threading.Tasks;

namespace GUO.Assets
{
    public sealed class TexmapsLoader : UOFileLoader
    {
        private UOFile _file;

        public const int MAX_LAND_TEXTURES_DATA_INDEX_COUNT = 0x4000;

        public TexmapsLoader(UOFileManager fileManager) : base(fileManager) { }

        public UOFile File => _file;

        public override void Load()
        {
            string path = FileManager.GetUOFilePath("texmaps.mul");
            string pathidx = FileManager.GetUOFilePath("texidx.mul");

            FileSystemHelper.EnsureFileExists(path);
            FileSystemHelper.EnsureFileExists(pathidx);

            _file = new UOFileMul(path, pathidx);
            _file.FillEntries();
            string pathdef = FileManager.GetUOFilePath("TexTerr.def");

            if (System.IO.File.Exists(pathdef))
            {
                using (DefReader defReader = new DefReader(pathdef))
                {
                    while (defReader.Next())
                    {
                        int index = defReader.ReadInt();

                        if (index < 0 || index >= _file.Entries.Length)
                        {
                            continue;
                        }

                        int[] group = defReader.ReadGroup();

                        if (group == null)
                        {
                            continue;
                        }

                        for (int i = 0; i < group.Length; i++)
                        {
                            int checkindex = group[i];

                            if (checkindex < 0 || checkindex >= _file.Entries.Length)
                            {
                                continue;
                            }

                            _file.Entries[index] = _file.Entries[checkindex];
                        }
                    }
                }
            }
        }

        public TexmapInfo GetTexmap(uint idx) => GetTexmap(idx, pooled: false);

        internal TexmapInfo GetTexmap(uint idx, bool pooled)
        {
            // PORT DEVIATION (GUO): verified pack overlay for sloped terrain.
            if (FileManager.Content != null && FileManager.Content.TryImage("texmap", (int)idx, out var packed))
                return new TexmapInfo { Pixels = packed.Data, Width = packed.Width, Height = packed.Height };
            ref UOFileIndex entry = ref _file.GetValidRefEntry((int)idx);

            if (entry.Length <= 0)
            {
                return default;
            }

            _file.Seek(entry.Offset, SeekOrigin.Begin);
            int size = entry.Length == 0x2000 ? 64 : 128;
            int count = size * size;
            int byteLen = count * 2;
            uint[] rented = pooled && BufferPool.Enabled ? BufferPool.Rent<uint>(count) : null;
            Span<uint> data = rented != null ? rented.AsSpan(0, count) : new uint[count];

            byte[] raw = BufferPool.Rent<byte>(byteLen);
            try
            {
                Span<byte> rawSpan = raw.AsSpan(0, byteLen);
                int read = _file.Read(rawSpan);
                if (read < rawSpan.Length)
                {
                    rawSpan.Slice(read).Clear();
                }

                for (int i = 0, at = 0; i < count; i++, at += 2)
                {
                    ushort c16 = (ushort)(rawSpan[at] | (rawSpan[at + 1] << 8));
                    data[i] = HuesHelper.Color16To32(c16) | 0xFF_00_00_00;
                }
            }
            finally
            {
                BufferPool.Return(raw);
            }

            return new TexmapInfo()
            {
                Pixels = data,
                Width = size,
                Height = size,
                RentedPixels = rented
            };
        }
    }

    public ref struct TexmapInfo
    {
        public Span<uint> Pixels;
        public int Width;
        public int Height;
        internal uint[] RentedPixels;

        public void Dispose()
        {
            if (RentedPixels != null)
            {
                BufferPool.Return(RentedPixels);
                RentedPixels = null;
            }
        }
    }
}
