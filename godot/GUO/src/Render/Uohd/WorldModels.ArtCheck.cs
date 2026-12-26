// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldModels
{
    /// <summary>
    ///     Offline case "late-shapes": a piece is asked for while others are still with the worker, as when a server
    ///     sends the doors of a street. What is finished has to be reported at once, and a sheet that was released unused
    ///     may cost a second reading and no more.
    /// </summary>
    internal static List<string> CheckLateShapes()
    {
        var wrong = new List<string>();
        bool synchronous = Synchronous;
        try
        {
            // Any two pieces the client's own art gives a shape.
            Synchronous = true;
            ushort[] walls;
            using (var all = new WorldModels())
            {
                var ids = Enumerable.Range(1, 400).Select(id => (ushort)id).ToArray();
                foreach (ushort id in ids) all.TryShape(id, out _);
                all.Poll();
                walls = ids.Where(id => all.TryShape(id, out _)).Take(2).ToArray();
            }
            if (walls.Length < 2) return new List<string> { "this art gives no two shapes to check with" };

            Synchronous = false;
            using var models = new WorldModels();
            models._loading?.Wait();
            models.Poll();
            models.TryShape(walls[0], out _);
            Finish(models, () => models.TryShape(walls[1], out _));
            if (!models.TryShape(walls[0], out _)) wrong.Add("a finished piece is not there");
            // Nothing shows its sheet yet, and the check for unused sheets comes round every 120 frames.
            models.RetireUnused(new HashSet<Texture2D>());
            Finish(models);
            for (int round = 0; round < 3 && !models.TryShape(walls[0], out _); round++) Finish(models);
            if (!models.TryShape(walls[0], out _)) wrong.Add("a piece whose sheet was released stays a picture for good");
            if (!models.TryShape(walls[1], out _)) wrong.Add("the piece asked for later never came");
        }
        finally { Synchronous = synchronous; }
        return wrong;

        // Reads what was asked for, lets something happen while the worker has it, and takes it in.
        void Finish(WorldModels models, Action meanwhile = null)
        {
            if (models._making == null) models.Poll();
            meanwhile?.Invoke();
            models._making?.Wait();
            if (models._making != null && !models.Poll()) wrong.Add("a finished batch waits for the one after it");
        }
    }
}
#endif
