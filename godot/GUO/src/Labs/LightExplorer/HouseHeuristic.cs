// SPDX-License-Identifier: BSD-2-Clause
#if GUO_LABS
// GUO Labs (L4): proposes interior lights for the rooms of a LightProxy. Deterministic:
// the same proxy and the same existing lights give the same proposals with the same ids,
// so a second preview or apply never duplicates. Engine-free.
using System;
using System.Collections.Generic;
using System.Linq;

namespace GUO.Labs.LightExplorer;

internal static class HouseHeuristic
{
    internal sealed record Options(int MinArea = 6, int MaxArea = 600, int TilesPerLight = 36,
        int MaxPerRoom = 4, bool IncludePorches = true, float Energy = 1.4f);

    internal readonly record struct Existing(float X, float Y, float Z, int Radius);

    internal sealed record Proposal(AuthoredLight Light, int Room, float Score, string Why);

    /// <summary>Tiledata names that mark a place a light belongs, lit or not.</summary>
    internal static bool IsFixtureName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        foreach (string hint in FixtureHints)
            if (name.Contains(hint, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    private static readonly string[] FixtureHints =
        { "candle", "candelabra", "lamp", "lantern", "sconce", "torch", "brazier", "fireplace", "chandelier", "forge", "oven" };

    /// <summary>The room and every room reached from it through doors (open or shut): one building.</summary>
    internal static HashSet<int> Building(LightProxy proxy, int room)
    {
        var found = new HashSet<int>();
        if (proxy is not { Sealed: true } || room < 0 || room >= proxy.Rooms.Count) return found;
        var open = new Stack<int>(); open.Push(room); found.Add(room);
        while (open.Count > 0)
            foreach (int id in proxy.Rooms[open.Pop()].Apertures)
            {
                var aperture = proxy.Apertures[id];
                if (aperture.Kind == ProxyEdge.Window) continue;
                foreach (int next in new[] { aperture.RoomA, aperture.RoomB })
                    if (next >= 0 && found.Add(next)) open.Push(next);
            }
        return found;
    }

    internal static List<Proposal> Propose(LightProxy proxy, IReadOnlyList<Existing> existing, Options options = null,
        IReadOnlySet<int> onlyRooms = null)
    {
        options ??= new Options();
        var result = new List<Proposal>();
        if (proxy is not { Sealed: true }) return result;
        foreach (var room in proxy.Rooms)
        {
            // A clipped room has no stable identity: its bounds move with the camera.
            if (onlyRooms != null && !onlyRooms.Contains(room.Id)) continue;
            if (room.Clipped || room.Area < options.MinArea || room.Area > options.MaxArea) continue;
            bool porch = room.OpenSides > 0;
            if (porch && !options.IncludePorches) continue;
            int want = Math.Clamp((int)MathF.Ceiling(room.Area / (float)options.TilesPerLight), 1, options.MaxPerRoom);
            var lights = new List<Existing>();
            foreach (var light in existing)
                if (proxy.RoomAt((int)MathF.Floor(light.X), (int)MathF.Floor(light.Y)) == room.Id
                    && MathF.Abs(light.Z - proxy.FloorZ) < 20f) lights.Add(light);
            int need = want - lights.Count;
            if (need <= 0) continue;

            int radius = porch ? 3 : Math.Clamp((int)MathF.Round(MathF.Sqrt(room.Area / (float)want) * 0.5f) + 2, 3, 6);
            var apertures = room.Apertures.Select(id => proxy.Apertures[id]).ToList();
            int windows = apertures.Count(a => a.Kind == ProxyEdge.Window), doors = apertures.Count - windows;
            var tiles = room.Tiles.OrderBy(t => t.Y).ThenBy(t => t.X).ToList();
            var clearance = Clearance(proxy, room, tiles);

            for (int n = 0; n < need; n++)
            {
                float best = float.NegativeInfinity; int bestIndex = -1; string bestWhy = ""; int bestZ = 0;
                for (int i = 0; i < tiles.Count; i++)
                {
                    var (x, y) = tiles[i];
                    float cx = x + 0.5f, cy = y + 0.5f, score = MathF.Min(clearance[i], 3) * 1.5f;
                    int z = (int)proxy.FloorZ; string why = "open floor";
                    float surface = proxy.SurfaceTop(x, y);
                    if (surface > LightProxy.NoWall && surface - proxy.FloorZ is > 2f and < 12f)
                    { score += 6f; z = (int)surface; why = "usable surface"; }
                    foreach (var fixture in room.Fixtures)
                        if (fixture.X == x && fixture.Y == y)
                        { score += 100f; z = fixture.Z; why = $"fixture 0x{fixture.Graphic:X4} {fixture.Name}".TrimEnd(); break; }
                    int seen = 0;
                    foreach (var aperture in apertures)
                    {
                        float d = MathF.Sqrt(Sq(aperture.CentreX - cx) + Sq(aperture.CentreY - cy));
                        if (aperture.Kind != ProxyEdge.Window) { if (d < 1.6f) score -= 8f; continue; }
                        if (d < 1.2f) score -= 3f; // on the glass: the pane would blow out
                        else if (d <= 5f && seen < 2 && SeesWindow(proxy, aperture, cx, cy, z)) { score += 2f; seen++; }
                    }
                    bool taken = false;
                    foreach (var light in lights)
                    {
                        if (MathF.Abs(light.X - cx) < 1f && MathF.Abs(light.Y - cy) < 1f) { taken = true; break; }
                        float separation = MathF.Max(2f, MathF.Max(radius, light.Radius) * 0.9f);
                        float d = MathF.Sqrt(Sq(light.X - cx) + Sq(light.Y - cy));
                        if (d < separation) score -= (separation - d) * 4f;
                    }
                    // One light a tile: a fixture that is already lit is not lit twice.
                    if (!taken && score > best) { best = score; bestIndex = i; bestWhy = why; bestZ = z; }
                }
                if (bestIndex < 0) break;
                var (tx, ty) = tiles[bestIndex];
                lights.Add(new Existing(tx + 0.5f, ty + 0.5f, bestZ, radius));
                var authored = new AuthoredLight
                {
                    Id = $"he:{room.MinX},{room.MinY},{(int)proxy.FloorZ}:{tx},{ty}", Origin = "heuristic",
                    X = tx, Y = ty, Z = bestZ, Radius = radius, Energy = porch ? options.Energy * 0.8f : options.Energy,
                    R = 1f, G = 0.74f, B = 0.42f,
                    Note = $"{(porch ? "porch" : "room")} {room.Width}x{room.Height} area {room.Area}, {windows} window(s), {doors} door(s); {bestWhy}"
                };
                result.Add(new Proposal(authored, room.Id, best, bestWhy));
            }
        }
        return result;
    }

    private static float Sq(float value) => value * value;

    private static bool SeesWindow(LightProxy proxy, ProxyAperture aperture, float x, float y, int z)
    {
        // Aim just past the opening, at its mid height, from lamp height.
        float mid = (aperture.ZBase + aperture.ZTop) * 0.5f;
        float ax = aperture.CentreX, ay = aperture.CentreY;
        if (aperture.AlongX) ay += y < ay ? 0.4f : -0.4f; else ax += x < ax ? 0.4f : -0.4f;
        return proxy.Visible(x, y, z + 10, ax, ay, mid) == ProxyVisibility.ThroughAperture;
    }

    // Steps (4-neighbour) from each room tile to the nearest tile with a wall line or a room edge.
    private static int[] Clearance(LightProxy proxy, ProxyRoom room, List<(int X, int Y)> tiles)
    {
        var index = new Dictionary<(int, int), int>(tiles.Count);
        for (int i = 0; i < tiles.Count; i++) index[tiles[i]] = i;
        var distance = new int[tiles.Count]; Array.Fill(distance, int.MaxValue);
        var queue = new Queue<int>();
        for (int i = 0; i < tiles.Count; i++)
        {
            var (x, y) = tiles[i];
            bool edge = proxy.EdgeAlongX(x, y) != ProxyEdge.None || proxy.EdgeAlongX(x, y + 1) != ProxyEdge.None
                || proxy.EdgeAlongY(x, y) != ProxyEdge.None || proxy.EdgeAlongY(x + 1, y) != ProxyEdge.None
                || !index.ContainsKey((x - 1, y)) || !index.ContainsKey((x + 1, y))
                || !index.ContainsKey((x, y - 1)) || !index.ContainsKey((x, y + 1));
            if (edge) { distance[i] = 0; queue.Enqueue(i); }
        }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue(); var (x, y) = tiles[i];
            foreach (var next in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
                if (index.TryGetValue(next, out int j) && distance[j] > distance[i] + 1)
                { distance[j] = distance[i] + 1; queue.Enqueue(j); }
        }
        return distance;
    }
}
#endif
