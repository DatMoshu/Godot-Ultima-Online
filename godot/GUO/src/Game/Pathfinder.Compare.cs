// SPDX-License-Identifier: BSD-2-Clause
#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using GUO.Game.Data;
using Uohd.Movement;

namespace GUO.Game
{
    /// <summary>
    ///     PORT DEVIATION (GUO): Debug only. Asks ClassicUO's walk and the shared solver's ClientStock
    ///     profile the same questions over the loaded map and counts the answers that differ. Ordinary
    ///     shards use ClassicUO's (Pathfinder.cs); the solver may only replace it once this reads zero.
    /// </summary>
    internal sealed partial class Pathfinder
    {
        internal readonly record struct WalkComparison(int Steps, int Passed, int Different, double ClassicNs, double SolverNs,
            long ClassicBytes, long SolverBytes, IReadOnlyList<string> Examples);

        internal WalkComparison CompareStockWalk(int radius)
        {
            if (UsesUohdRules) throw new InvalidOperationException("Compare on an ordinary connection.");

            int steps = 0, passed = 0, different = 0;
            var examples = new List<string>();
            var starts = new List<(int X, int Y, sbyte Z)>();

            // Every height a walker can stand at in each column: from the player's own height, the
            // land's, and just above each of the column's surfaces.
            for (int x = _world.Player.X - radius; x <= _world.Player.X + radius; x++)
            for (int y = _world.Player.Y - radius; y <= _world.Player.Y + radius; y++)
            {
                if (_world.Map.GetTile(x, y, false) is not { } top) continue;
                starts.Add((x, y, _world.Player.Z));
                for (var obj = top; obj != null; obj = obj.TNext)
                {
                    int height = obj is GameObjects.Static s ? s.ItemData.Height : obj is GameObjects.Multi m ? m.ItemData.Height : 0;
                    starts.Add((x, y, obj.Z));
                    if (height != 0 && obj.Z + height <= sbyte.MaxValue) starts.Add((x, y, (sbyte)(obj.Z + height)));
                }
            }

            foreach (var (sx, sy, sz) in starts)
            for (int d = 0; d < 8; d++)
            {
                Direction classicDir = (Direction)d, solverDir = (Direction)d;
                int cx = sx, cy = sy, nx = sx, ny = sy;
                sbyte cz = sz, nz = sz;
                bool classic = CanWalk(ref classicDir, ref cx, ref cy, ref cz);
                bool solver = CanWalkUohd(ref solverDir, ref nx, ref ny, ref nz, MoveProfile.ClientStock);
                steps++;
                if (classic) passed++;
                if (classic == solver && (!classic || cx == nx && cy == ny && cz == nz && classicDir == solverDir)) continue;
                different++;
                if (examples.Count < 12)
                    examples.Add($"({sx},{sy},{sz}) {(Direction)d}: ClassicUO {(classic ? $"{cx},{cy},{cz} {classicDir}" : "blocked")}, " +
                        $"solver {(solver ? $"{nx},{ny},{nz} {solverDir}" : "blocked")}");
            }

            // Cost of the same questions, interleaved so a busy machine slows both alike.
            long classicTicks = 0, solverTicks = 0, classicBytes = 0, solverBytes = 0;
            for (int round = 0; round < 6; round++)
            foreach (bool solver in round % 2 == 0 ? new[] { false, true } : new[] { true, false })
            {
                long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
                foreach (var (sx, sy, sz) in starts)
                for (int d = 0; d < 8; d++)
                {
                    Direction dir = (Direction)d;
                    int x = sx, y = sy;
                    sbyte z = sz;
                    if (solver) CanWalkUohd(ref dir, ref x, ref y, ref z, MoveProfile.ClientStock);
                    else CanWalk(ref dir, ref x, ref y, ref z);
                }
                long ticks = Stopwatch.GetTimestamp() - start;
                bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                if (round == 0) continue; // warm-up
                if (solver) (solverTicks, solverBytes) = (solverTicks + ticks, solverBytes + bytes);
                else (classicTicks, classicBytes) = (classicTicks + ticks, classicBytes + bytes);
            }

            double calls = 5.0 * Math.Max(1, steps);
            double Ns(long ticks) => ticks * 1e9 / Stopwatch.Frequency / calls;
            return new WalkComparison(steps, passed, different, Ns(classicTicks), Ns(solverTicks),
                (long)(classicBytes / calls), (long)(solverBytes / calls), examples);
        }
    }
}
#endif
