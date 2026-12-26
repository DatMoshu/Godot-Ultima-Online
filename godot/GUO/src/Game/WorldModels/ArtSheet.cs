// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;

namespace GUO.Game.WorldModels;

/// <summary>Packs the paint of shapes read from art (<see cref="ArtShapes" />) into texture sheets. No engine types.</summary>
internal static class ArtSheet
{
    internal const int Side = 1024;

    /// <summary>One piece on a sheet: its faces and where each face's paint starts.</summary>
    internal readonly record struct Piece(ushort Graphic, List<ArtShapes.Face> Faces, (int X, int Y)[] Spots);

    internal sealed record Sheet(int Width, int Height, uint[] Pixels, List<Piece> Pieces);

    /// <summary>
    ///     Fills sheets shelf by shelf, tallest piece first. All of a piece's paint lands on one sheet, and every cell
    ///     keeps a clear pixel around it. The last sheet is only as tall as it needs to be.
    /// </summary>
    internal static List<Sheet> Pack(List<(ushort Graphic, List<ArtShapes.Face> Faces)> pieces)
    {
        static int Tallest(List<ArtShapes.Face> faces)
        {
            int tallest = 0;
            foreach (var face in faces) tallest = Math.Max(tallest, face.Height);
            return tallest;
        }
        pieces.Sort((a, b) => Tallest(b.Faces) is var tall && tall.CompareTo(Tallest(a.Faces)) is not 0 and var order
            ? order : a.Graphic.CompareTo(b.Graphic));

        var sheets = new List<Sheet>();
        var open = new List<Piece>();
        int x = 0, y = 0, shelf = 0;
        foreach (var (graphic, faces) in pieces)
        {
            if (Place(faces) is not { } spots)
            {
                Close();
                spots = Place(faces);
                if (spots == null) continue;    // larger than a sheet: stays a picture
            }
            open.Add(new Piece(graphic, faces, spots));
        }
        Close();
        return sheets;

        (int, int)[] Place(List<ArtShapes.Face> faces)
        {
            var spots = new (int X, int Y)[faces.Count];
            var (atX, atY, atShelf) = (x, y, shelf);
            for (int i = 0; i < spots.Length; i++)
            {
                // A wall's face and its top share one cell.
                int same = 0;
                while (same < i && !ReferenceEquals(faces[same].Paint, faces[i].Paint)) same++;
                if (same < i)
                {
                    spots[i] = spots[same];
                    continue;
                }
                int width = faces[i].Width + 2, height = faces[i].Height + 2;
                if (width > Side || height > Side) return null;
                if (atX + width > Side) (atX, atY, atShelf) = (0, atY + atShelf, 0);
                if (atY + height > Side) return null;
                spots[i] = (atX + 1, atY + 1);
                atX += width;
                atShelf = Math.Max(atShelf, height);
            }
            (x, y, shelf) = (atX, atY, atShelf);
            return spots;
        }

        void Close()
        {
            if (open.Count == 0) return;
            int height = Math.Min(Side, y + shelf + 3 & ~3);
            var pixels = new uint[Side * height];
            foreach (var piece in open)
                for (int i = 0; i < piece.Spots.Length; i++)
                {
                    var face = piece.Faces[i];
                    var (left, top) = piece.Spots[i];
                    for (int row = 0; row < face.Height; row++)
                        Array.Copy(face.Paint, row * face.Width, pixels, (top + row) * Side + left, face.Width);
                }
            sheets.Add(new Sheet(Side, height, pixels, open));
            open = new List<Piece>();
            x = y = shelf = 0;
        }
    }
}
