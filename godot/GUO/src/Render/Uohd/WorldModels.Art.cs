// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using GUO.Game.WorldModels;

namespace GUO.Renderer.Uohd;

// Shapes read from the player's own art (ADR-0062), for every building piece the installed pack does not model. They
// are made when a piece first comes into view: art is read on the main thread in small slices, because the art file
// has one position, and a worker finds the shapes and packs their paint. Until then the piece stays a picture.
internal sealed partial class WorldModels
{
    private const ushort FirstSheet = 0x8000;           // page numbers below belong to the installed pack
    private const double ReadMilliseconds = 2;

    private readonly record struct Source(ushort Graphic, uint[] Pixels, int Width, int Height, ArtShapes.Tile Tile);

    private readonly record struct Made(Decoded Page, List<(ushort Graphic, WorldModel Model)> Pieces);

    private readonly Dictionary<ushort, WorldModel> _shapes = new();    // null: looked at, and it stays a picture
    private readonly Dictionary<ushort, List<ushort>> _sheets = new();
    private readonly Queue<ushort> _unread = new();
    private readonly HashSet<ushort> _asked = new();                    // unread, or in the batch below
    private readonly List<ushort> _batch = new();                       // read, and with the worker
    private readonly List<Source> _sources = new();
    private Task<List<Made>> _making;
    private ushort _lastSheet = FirstSheet - 1;

    /// <summary>The shape read from a piece's art. The first call only asks for it.</summary>
    internal bool TryShape(ushort id, out WorldModel shape)
    {
        if (_shapes.TryGetValue(id, out shape)) return shape != null;
        if (_graphics.ContainsKey(id) || !Buildable(id)) return false;
        if (_asked.Add(id)) _unread.Enqueue(id);
        Waited = true;
        return false;
    }

    private static bool Buildable(ushort id)
    {
        var data = Client.Game.UO.FileManager.TileData.StaticData;
        if (id >= data.Length) return false;
        ref readonly var tile = ref data[id];
        return (tile.IsWall || tile.IsWindow || tile.IsDoor || tile.IsRoof || tile.IsSurface || tile.IsBridge)
            && !tile.IsFoliage && !tile.IsAnimated && !tile.IsWet;
    }

    /// <summary>
    ///     Moves the work along. True when a batch has arrived, even while the next one is waiting: a sheet that
    ///     nothing shows is released (RetireUnused), so its pieces have to come into the picture at once.
    /// </summary>
    private bool PollShapes()
    {
        bool arrived = false;
        if (_making is { IsCompleted: true } done)
        {
            _making = null;
            arrived = true;
            if (done.Exception?.GetBaseException() is { } failure) GD.PushWarning($"[UOHD] Building shapes: {failure.Message}");
            else foreach (var made in done.Result) Take(made);
            foreach (ushort id in _batch)
            {
                _shapes.TryAdd(id, null);   // no shape came for it, so it stays a picture
                _asked.Remove(id);
            }
            _batch.Clear();
        }
        if (_unread.Count == 0 || _making != null) return arrived;
        long start = Stopwatch.GetTimestamp();
        var art = Client.Game.UO.FileManager.Arts;
        var data = Client.Game.UO.FileManager.TileData.StaticData;
        while (_unread.TryDequeue(out ushort id))
        {
            _batch.Add(id);
            var info = art.GetArt(0x4000u + id);
            ref readonly var tile = ref data[id];
            if (info.Width > 0 && info.Height > 0 && !info.Pixels.IsEmpty)
                _sources.Add(new Source(id, info.Pixels.ToArray(), info.Width, info.Height,
                    new ArtShapes.Tile(tile.IsWall || tile.IsWindow || tile.IsDoor, tile.IsRoof, tile.IsSurface || tile.IsBridge, false,
                        tile.Height, tile.IsBridge, (tile.Flags & GUO.Assets.TileFlag.StairBack) != 0, tile.IsBackground)));
            if (!Synchronous && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= ReadMilliseconds) break;
        }
        if (_unread.Count != 0) return arrived;
        var sources = _sources.ToArray();
        _sources.Clear();
        _making = Synchronous ? Task.FromResult(Make(sources)) : Task.Run(() => Make(sources));
        return Synchronous ? PollShapes() : arrived;
    }

    // Runs on a worker.
    private static List<Made> Make(Source[] sources)
    {
        var pieces = new List<(ushort, List<ArtShapes.Face>)>();
        foreach (var source in sources)
        {
            var faces = ArtShapes.Read(source.Pixels, source.Width, source.Height, source.Tile);
            if (faces.Count != 0) pieces.Add((source.Graphic, faces));
        }
        var made = new List<Made>();
        foreach (var sheet in ArtSheet.Pack(pieces))
        {
            var image = Image.CreateFromData(sheet.Width, sheet.Height, false, Image.Format.Rgba8, MemoryMarshal.AsBytes<uint>(sheet.Pixels));
            var mask = MaskOf(image);
            image.GenerateMipmaps();
            var models = new List<(ushort, WorldModel)>();
            foreach (var piece in sheet.Pieces) models.Add((piece.Graphic, Model(sheet, piece)));
            made.Add(new Made(new Decoded(image, null, mask), models));
        }
        return made;
    }

    private static WorldModel Model(ArtSheet.Sheet sheet, in ArtSheet.Piece piece)
    {
        var vertices = new List<WorldModel.Vertex>();
        var indices = new List<ushort>();
        for (int f = 0; f < piece.Faces.Count; f++)
        {
            var face = piece.Faces[f];
            int first = vertices.Count;
            byte flags = face.OneSided ? (byte)0 : (byte)1;     // 1: shows from both sides
            for (int i = 0; i < face.Corners.Length; i++)
                vertices.Add(new WorldModel.Vertex(face.Corners[i], face.Normal, GUO.Compat.Color.White,
                    new((piece.Spots[f].X + face.Pixels[i].X) / sheet.Width, (piece.Spots[f].Y + face.Pixels[i].Y) / sheet.Height), face.Role, flags));
            // The order of the corners says which side is the front.
            int turn = System.Numerics.Vector3.Dot(System.Numerics.Vector3.Cross(face.Corners[1] - face.Corners[0], face.Corners[2] - face.Corners[0]), face.Normal) < 0 ? 1 : 0;
            for (int i = 1; i + 1 < face.Corners.Length; i++)
            {
                indices.Add((ushort)first);
                indices.Add((ushort)(first + i + turn));
                indices.Add((ushort)(first + i + 1 - turn));
            }
        }
        return new WorldModel(vertices.ToArray(), indices.ToArray());
    }

    private void Take(in Made made)
    {
        do _lastSheet = _lastSheet < WorldModelPlaster.GablePage - 1 ? (ushort)(_lastSheet + 1) : FirstSheet;
        while (_sheets.ContainsKey(_lastSheet));
        ushort number = _lastSheet;
        _pages[(number, false)] = Accept(made.Page);
        var ids = new List<ushort>();
        foreach (var (id, model) in made.Pieces)
        {
            _shapes[id] = new WorldModel(model.Vertices, model.Indices, number);
            ids.Add(id);
        }
        _sheets[number] = ids;
    }

    /// <summary>True for a sheet of the player's own art, false for a page of an installed model.</summary>
    internal bool OwnArt(Texture2D page)
    {
        foreach (ushort number in _sheets.Keys)
            if (ReferenceEquals(_pages.GetValueOrDefault((number, false)), page)) return true;
        return false;
    }

    // A sheet nothing shows any more takes its shapes with it. They are read again if they come back into view.
    private void ForgetSheet(ushort number)
    {
        if (!_sheets.Remove(number, out var ids)) return;
        foreach (ushort id in ids) _shapes.Remove(id);
    }
}
