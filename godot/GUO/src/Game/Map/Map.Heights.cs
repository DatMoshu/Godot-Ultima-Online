// SPDX-License-Identifier: BSD-2-Clause

using System;
using GUO.Assets;
using GUO.IO;

namespace GUO.Game.Map
{
    /// <summary>
    /// PORT DEVIATION (GUO): a block that loads asks for the heights around each of its 64 tiles: some 700 questions about nine
    /// blocks, and upstream reads the whole block from the map file for each. While one block loads (Chunk.Load) the blocks it
    /// asks about are kept here. Nothing is kept beyond that, because UltimaLive and the editor change the map between loads.
    /// </summary>
    internal sealed partial class Map
    {
        private const int KeptBlocks = 4; // each way, a power of two: a block and its neighbours never share a place

        private readonly sbyte[] _heights = new sbyte[KeptBlocks * KeptBlocks * 64];
        private readonly long[] _heightsOf = new long[KeptBlocks * KeptBlocks];
        private bool _heightsKept;

        internal readonly ref struct KeptHeights
        {
            private readonly Map _map;

            internal KeptHeights(Map map) => _map = map;

            public void Dispose() => _map._heightsKept = false;
        }

        /// <summary>From here until the result is disposed the map must not change.</summary>
        internal KeptHeights KeepHeights()
        {
            Array.Fill(_heightsOf, -1);
            _heightsKept = true;

            return new KeptHeights(this);
        }

        // GetTileZ for a tile that is not left of or above the map.
        private sbyte KeptHeight(int x, int y)
        {
            int blockX = x >> 3, blockY = y >> 3;
            int place = (blockX & (KeptBlocks - 1)) * KeptBlocks + (blockY & (KeptBlocks - 1));
            long block = ((long)blockX << 32) | (uint)blockY;

            if (_heightsOf[place] != block)
            {
                ReadHeights(blockX, blockY, _heights.AsSpan(place * 64, 64));
                _heightsOf[place] = block;
            }

            return _heights[place * 64 + ((y & 7) << 3) + (x & 7)];
        }

        private void ReadHeights(int blockX, int blockY, Span<sbyte> heights)
        {
            ref IndexMap index = ref GetIndex(blockX, blockY);

            if (!index.IsValid())
            {
                heights.Fill(-125);

                return;
            }

            index.MapFile.Seek((long)index.MapAddress, System.IO.SeekOrigin.Begin);
            var cells = index.MapFile.Read<MapBlock>().Cells;

            for (int i = 0; i < 64; i++)
            {
                heights[i] = cells[i].Z;
            }
        }
    }
}
