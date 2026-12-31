// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using GUO.Game.WorldModels;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldModels
{
    /// <summary>
    ///     Offline case "model-pack": installs a small pack made here for the client's own art, and checks which shape
    ///     each object gets, what a damaged file does, and that turning the models off or removing them leaves nothing.
    /// </summary>
    internal static List<string> CheckModelPack(string folder)
    {
        var wrong = new List<string>();
        bool synchronous = Synchronous;
        string source = Path.Combine(folder, "new.zip"), before = ModelPackFile.Folder;
        void Check(bool ok, string what) { if (!ok) wrong.Add(what); }
        try
        {
            ModelPackFile.Folder = Path.Combine(folder, "installed");
            Synchronous = true;
            ushort[] ids;
            using (var all = new WorldModels())
            {
                var some = Enumerable.Range(1, 400).Select(id => (ushort)id).ToArray();
                foreach (ushort id in some) all.TryShape(id, out _);
                all.Poll();
                ids = some.Where(id => all.TryShape(id, out _)).Take(5).ToArray();
            }
            if (ids.Length < 5) return ["this art gives no five shapes to check with"];
            var (plain, resized, second, art, only) = (ids[0], ids[1], ids[2], ids[3], ids[4]);

            // Set "a" has 3 faces an object and set "b" has 4, so a shape tells which set it came from.
            byte[] a = Shapes(3, resized, plain, resized, second, art), b = Shapes(4, 0, plain, second, only);
            string choices = $"{{\"version\":1,\"use\":{{\"0x{second:X4}\":\"b\",\"0x{art:X4}\":\"art\"}}}}";
            byte[] good = Zip(a, b, choices);

            using var models = new WorldModels();
            Check(!models.FollowLibrary(true) && models._library == null && ModelPackFile.Describe()[0].StartsWith("No downloaded", StringComparison.Ordinal), "without a pack something is there");
            File.WriteAllBytes(source, good);
            Check(ModelPackFile.Install(source).StartsWith("Installed", StringComparison.Ordinal), "a good pack does not install");
            Check(models.FollowLibrary(true) && models._library != null, "the open view does not see the new pack");
            Check(Faces(models, plain) == 3, "an object does not get the first set's shape");
            Check(Faces(models, second) == 4, "the choice list is not followed");
            Check(Faces(models, only) == 4, "an object only the second set has gets no shape");
            Check(Faces(models, resized) == -1, "a shape made for art of another size is used");
            Check(Faces(models, art) == -1, "an object that should keep its art shape does not");
            Check(models.TryGeometry(resized, out _) && models.TryGeometry(art, out _), "an object the pack cannot give has no shape at all");
            Check(ModelPackFile.Describe() is { Length: 3 } lines && lines[1].Contains("Credit a", StringComparison.Ordinal) && lines[1].Contains("Licence a", StringComparison.Ordinal), "the page does not name who made the models");

            // A damaged file is refused in words, and the pack before it stays.
            foreach (byte[] bad in new byte[][] { [], good[..(good.Length / 2)], Encoding.ASCII.GetBytes("not a zip"), Zip(a[..^1], b, choices), Zip(a, b, "[]") })
            {
                File.WriteAllBytes(source, bad);
                Check(ModelPackFile.Install(source).StartsWith("Not installed", StringComparison.Ordinal), $"a damaged file of {bad.Length} bytes installs");
            }
            Check(File.ReadAllBytes(ModelPackFile.Installed).AsSpan().SequenceEqual(good) && Directory.GetFiles(ModelPackFile.Folder).Length == 1, "a failed install changed what was installed");
            // A character ZIP cannot replace scenery or supply its own untrusted file list.
            using (var output = File.Create(source))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(archive.CreateEntry("models.sha256.json").Open());
                writer.Write("{}");
            }
            Check(ModelPackFile.Install(source).Contains("Unrecognized character pack", StringComparison.Ordinal)
                && !CharacterPack.Installed && File.ReadAllBytes(ModelPackFile.Installed).AsSpan().SequenceEqual(good),
                "an unknown character inventory was accepted or changed scenery");

            // Every byte of a shape file, set to its extremes: read or refused, never another error.
            for (int i = 0; i < a.Length; i++)
                foreach (byte value in new byte[] { 0, 0x7F, 0xFF })
                {
                    var copy = (byte[])a.Clone();
                    copy[i] = value;
                    try
                    {
                        var pack = ModelPack.Load(new MemoryStream(Zip(copy, b, choices)));
                        foreach (var shape in pack.Candidates(plain)) Paint(pack, shape);
                    }
                    catch (InvalidDataException) { }
                    catch (Exception ex) { wrong.Add($"byte {i} set to {value} gives {ex.GetType().Name}"); }
                }

            // Turned off, swapped and removed, also while a batch is half read or with the worker.
            Check(models.FollowLibrary(false) && Faces(models, plain) == -1 && models.TryGeometry(plain, out _), "turned off, a downloaded shape stays");
            Synchronous = false;
            foreach (bool halfRead in new[] { true, false })
            {
                Settle(models, true);
                Check(models._library != null, "the pack does not come back when turned on again");
                models.TryModel(only, out _);
                if (halfRead) { models._batch.Add(models._unread.Dequeue()); models.ReadModel(only + Downloaded); }
                else models.Poll();
                File.WriteAllBytes(source, Zip(Shapes(5, 0, plain), Shapes(6, 0, only), choices));
                ModelPackFile.Install(source);
                Settle(models, true);
                Check(Faces(models, only) == 6, $"after a swap an object keeps the old pack's shape or loses its own (half read: {halfRead})");
                File.WriteAllBytes(source, good);
                ModelPackFile.Install(source);
            }
            Settle(models, true);
            ModelPackFile.Remove();
            Settle(models, true);
            Check(!File.Exists(ModelPackFile.Installed) && models._library == null && Faces(models, plain) == -1, "a removed pack stays in use");
            Check(!models._shapes.Keys.Any(piece => piece >= Downloaded) && models._asked.Count == 0, "a removed pack leaves shapes behind");
            Check(models.TryGeometry(plain, out _), "after removing the pack a wall has no shape");
        }
        finally { (Synchronous, ModelPackFile.Folder) = (synchronous, before); }
        return wrong;

        // The number of faces of the pack's shape, or -1 when the pack gives none.
        static int Faces(WorldModels models, ushort id)
        {
            models.TryModel(id, out _);
            models.TryShape(id, out _);
            Settle(models, models._useLibrary);
            return models.TryModel(id, out var shape) && shape != null ? shape.Indices.Length / 3 : -1;
        }

        static void Settle(WorldModels models, bool use)
        {
            for (int round = 0; round < 50; round++)
            {
                models.FollowLibrary(use);
                models._loading?.Wait();
                models._opening?.Wait();
                models._making?.Wait();
                models.Poll();
                if (models._opening == null && models._making == null && models._unread.Count == 0 && models._batch.Count == 0) return;
            }
        }

        static void Paint(ModelPack pack, in ModelPack.Shape shape)
        {
            var arts = new Dictionary<ushort, ModelPack.Art>();
            if (pack.Gather(shape, Art, arts)) pack.Paint(shape, false, arts);
        }

        static ModelPack.Art Art(ushort graphic)
        {
            var info = Client.Game.UO.FileManager.Arts.GetArt(0x4000u + graphic);
            return info.Width > 0 ? new(info.Pixels.ToArray(), info.Width, info.Height) : default;
        }

        // A shape file with triangles up the middle of each object. The art of one of them is one pixel wider than here.
        static byte[] Shapes(int faces, ushort resized, params ushort[] ids)
        {
            Array.Sort(ids);
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            w.Write("GSHP"u8);
            w.Write((ushort)1); w.Write((ushort)0);
            foreach (int count in new[] { ids.Length, ids.Length, ids.Length * faces, ids.Length * faces * 3 }) w.Write(count);
            foreach (ushort id in ids)
            {
                var art = Art(id);
                w.Write(id); w.Write((ushort)(art.Width + (id == resized ? 1 : 0))); w.Write((ushort)art.Height);
            }
            for (int i = 0; i < ids.Length; i++)
            {
                w.Write(ids[i]); w.Write((ushort)0); w.Write(i * faces);
                w.Write((ushort)faces); w.Write((ushort)0); w.Write(i * faces * 3);
            }
            for (int i = 0; i < ids.Length * faces; i++)
            {
                w.Write([(byte)0, (byte)3, (byte)3, (byte)0]);
                w.Write((ushort)(i / faces));
            }
            for (int i = 0; i < ids.Length * faces; i++)
                foreach (var (x, z, u, v) in new[] { (0, 0, 0, 20), (22, 0, 20, 20), (0, 20, 0, 0) })
                    foreach (int value in new[] { x * 256, (i % faces + 1) * 256, z * 256, u * 16, v * 16 }) w.Write((short)value);
            w.Flush();
            return stream.ToArray();
        }

        static byte[] Zip(byte[] a, byte[] b, string choices)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                string sets = string.Join(",", new[] { "a", "b" }.Select(id =>
                    $"{{\"id\":\"{id}\",\"title\":\"Set {id}\",\"credit\":\"Credit {id}\",\"licence\":\"Licence {id}\",\"file\":\"{id}.shapes\"}}"));
                Add("pack.json", Encoding.UTF8.GetBytes($"{{\"format\":\"{ModelPack.Format}\",\"version\":1,\"name\":\"Check\",\"sets\":[{sets}]}}"));
                Add("a.shapes", a);
                Add("b.shapes", b);
                Add("choices.json", Encoding.UTF8.GetBytes(choices));

                void Add(string name, byte[] data)
                {
                    using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                    entry.Write(data);
                }
            }
            return stream.ToArray();
        }
    }
}
#endif
