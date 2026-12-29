#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using GUO.Assets;
using GUO.IO;

/// <summary>
/// A generated map in place of Felucca, for looking only: the block table points at the map's own files, so any size opens at once and
/// nothing is written. The install's table comes back when it closes.
/// </summary>
internal sealed partial class WorldHost
{
    private IndexMap[] _installBlocks;
    private readonly List<UOFile> _generatedFiles = new();

    public bool ShowingGenerated => _installBlocks != null;

    /// <summary>Shows map0.mul, staidx0.mul and statics0.mul of <paramref name="folder"/>. Any open project closes first.</summary>
    public void OpenGenerated(string folder, int width, int height)
    {
        CloseGenerated();
        CloseProject();
        if (Facet != 0) GoTo(0, X, Y);
        MapLoader maps = _game.UO.FileManager.Maps;
        if (maps.BlockData[0] == null) maps.LoadMap(0);
        int rows = maps.MapBlocksSize[0, 1], w = width / 8, h = height / 8;
        if (w > maps.MapBlocksSize[0, 0] || h > rows) throw new InvalidOperationException($"a {width} x {height} map does not fit the client's first map");
        byte[] index = File.ReadAllBytes(Path.Combine(folder, "staidx0.mul"));
        if (index.Length != w * h * 12 || new FileInfo(Path.Combine(folder, "map0.mul")).Length != w * h * 196L) throw new InvalidDataException("the map files do not have the map's size");
        var land = new UOFileMul(Path.Combine(folder, "map0.mul"));
        _generatedFiles.Add(land);
        UOFile statics = null;
        if (new FileInfo(Path.Combine(folder, "statics0.mul")).Length > 0) _generatedFiles.Add(statics = new UOFileMul(Path.Combine(folder, "statics0.mul")));

        _installBlocks = maps.BlockData[0];
        var blocks = new IndexMap[_installBlocks.Length];
        Array.Fill(blocks, IndexMap.Invalid);
        for (int x = 0; x < w; x++)
        for (int y = 0; y < h; y++)
        {
            int n = x * h + y;
            uint at = BitConverter.ToUInt32(index, n * 12), length = BitConverter.ToUInt32(index, n * 12 + 4);
            bool any = statics != null && at != uint.MaxValue && length is > 0 and not uint.MaxValue;
            ulong address = (ulong)n * 196;
            uint count = any ? Math.Min(1024, length / 7) : 0;
            blocks[x * rows + y] = new IndexMap
            {
                MapFile = land, MapAddress = address, OriginalMapAddress = address, StaticFile = statics,
                StaticAddress = any ? at : 0, OriginalStaticAddress = any ? at : 0, StaticCount = count, OriginalStaticCount = count,
            };
        }
        Swap(maps, blocks);
    }

    public void CloseGenerated()
    {
        if (_installBlocks == null) return;
        if (_game?.UO.FileManager?.Maps is { } maps) Swap(maps, _installBlocks);
        _installBlocks = null;
        foreach (UOFile file in _generatedFiles) file.Dispose();
        _generatedFiles.Clear();
    }

    private void Swap(MapLoader maps, IndexMap[] blocks)
    {
        maps.BlockData[0] = blocks;
        maps.NotifyDataChanged();
        Invalidate();
        if (Facet != 0) return;
        var all = new List<int>(blocks.Length);
        for (int i = 0; i < blocks.Length; i++) all.Add(i);
        ReloadBlocks(0, all);   // only chunks that are loaded do any work
    }
}
#endif
