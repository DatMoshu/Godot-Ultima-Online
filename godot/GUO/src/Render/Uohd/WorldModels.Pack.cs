// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using GUO.Game.WorldModels;

namespace GUO.Renderer.Uohd;

// The downloaded models (ModelPack). They take the same way as the shapes read from art: the main thread copies the
// player's art in small slices, and a worker paints. What the pack lacks, or was made for other art, keeps the shape
// read from its art, else its picture. Walls and roofs keep that shape as well, because gables are fitted to it.
internal sealed partial class WorldModels
{
    private const int Downloaded = 0x10000;     // added to a graphic: its shape from the pack

    private ModelPack _library;
    private Task<ModelPack> _opening;
    private bool _useLibrary;
    private int _libraryRevision = -1;

    /// <summary>
    ///     Follows the player's choice and the installed file. True when everything on screen has to be built again.
    /// </summary>
    internal bool FollowLibrary(bool use)
    {
        bool changed = false;
        if (use != _useLibrary || use && _libraryRevision != ModelPackFile.Revision)
        {
            (_useLibrary, _libraryRevision) = (use, ModelPackFile.Revision);
            _opening = null;
            changed = Forget();
            string path = ModelPackFile.Installed;
            if (use && File.Exists(path))
                _opening = Synchronous ? Task.FromResult(Try(() => Open(path))) : Task.Run(() => Open(path));
        }
        // Not while a worker paints from the pack it was given.
        if (_opening is not { IsCompleted: true } opened || _making != null) return changed;
        _opening = null;
        if (opened.Exception?.GetBaseException() is { } failure) ModelPackFile.Reject(failure);
        else if (opened.Result is { } pack)
        {
            Forget();       // what a worker still had of the pack before
            _library = pack;
            ModelPackFile.Accept();
            int objects = 0;
            foreach (var source in pack.Sources) objects += source.Objects;
            GD.Print($"[UOHD] Downloaded models: {pack.Name}, {objects} shapes, painted from your own UO art.");
            changed = true;
        }
        return changed;

        static ModelPack Open(string path)
        {
            try { return ModelPack.Load(path); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                ModelPackFile.Reject(ex);
                return null;
            }
        }
    }

    // Drops the pack and every shape made from it. Their sheets go when nothing shows them any more.
    private bool Forget()
    {
        bool had = _library != null;
        _library = null;
        var pieces = new List<int>();
        foreach (int piece in _shapes.Keys)
            if (piece >= Downloaded) pieces.Add(piece);
        foreach (int piece in pieces) _shapes.Remove(piece);
        foreach (var ids in _sheets.Values) ids.RemoveAll(id => id >= Downloaded);
        // What waits, or was read and is not with the worker yet.
        for (int i = _unread.Count; i > 0; i--)
            if (_unread.Dequeue() is var piece && piece < Downloaded) _unread.Enqueue(piece);
            else _asked.Remove(piece);
        if (_making == null)
        {
            _sources.RemoveAll(source => source.Pack != null);
            foreach (int piece in _batch)
                if (piece >= Downloaded) _asked.Remove(piece);
            _batch.RemoveAll(piece => piece >= Downloaded);
        }
        return had;
    }

    internal bool HasLibrary => _library != null;

    /// <summary>Whether the pack has a shape for this graphic. Moving pictures (flames, water) stay pictures.</summary>
    internal bool InLibrary(ushort id)
    {
        if (_library == null || _graphics.ContainsKey(id) || !_library.Has(id)) return false;
        var data = Client.Game.UO.FileManager.TileData.StaticData;
        return id < data.Length && !data[id].IsAnimated && !data[id].IsWet
            && !(_shapes.TryGetValue(id + Downloaded, out var shape) && shape == null);
    }

    /// <summary>The pack's shape for a graphic. The first call only asks for it.</summary>
    internal bool TryModel(ushort id, out WorldModel shape)
    {
        shape = null;
        if (!InLibrary(id)) return false;
        int piece = id + Downloaded;
        if (_shapes.TryGetValue(piece, out shape)) return true;
        if (_asked.Add(piece)) _unread.Enqueue(piece);
        Waited = true;
        return false;
    }

    internal bool IsProp(ushort id) => _library?.IsProp(id) == true;

    private void ReadModel(int piece)
    {
        if (_library == null) return;
        ushort id = (ushort)piece;
        var art = Client.Game.UO.FileManager.Arts;
        ref readonly var tile = ref Client.Game.UO.FileManager.TileData.StaticData[id];
        var arts = new Dictionary<ushort, ModelPack.Art>();
        foreach (var shape in _library.Candidates(id))
        {
            if (!_library.Gather(shape, Read, arts)) continue;
            _sources.Add(new Source(piece, null, 0, 0, new ArtShapes.Tile(false, tile.IsRoof, false, false, tile.Height), _library, shape, arts));
            return;
        }

        ModelPack.Art Read(ushort graphic)
        {
            var info = art.GetArt(0x4000u + graphic);
            return info.Width > 0 && info.Height > 0 && !info.Pixels.IsEmpty ? new(info.Pixels.ToArray(), info.Width, info.Height) : default;
        }
    }
}
