// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using GUO.Renderer;

namespace GUO.Renderer.DepthWorld;

/// <summary>
/// ADR-0044 spike: chunk land and statics resident on the GPU. Each chunk
/// layer is split into groups of at most four textures (its quads are
/// texture-sorted, so a group is a contiguous range). A group's quads are
/// packed once per content change; its visible-index list is rebuilt only
/// when the layer's visibility flags change, as upstream's MeshLayer does.
/// A warm standing frame packs and uploads nothing per static.
/// </summary>
internal sealed class DepthWorldResident
{
    // 4 corners of 48 bytes, then depth, art slot, object Z (or -128) and a pad.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Quad
    {
        public OrderedWorldDevice.Vertex A, B, C, D;
        public OrderedWorldDevice.Float4 Aux;
    }
    internal const int QuadBytes = 208;

    internal struct Draw
    {
        public uint VisibleBase, Count;
        public OrderedWorldDevice.TextureSet Textures;
        public bool Land;
    }

    private sealed class Group
    {
        public int Start, End, Base, VisibleBase, VisibleCount;
        public bool[] Previous;
        public OrderedWorldDevice.Textures[] Arts;
        public int ArtCount;
        public OrderedWorldDevice.TextureSet Set;
        public bool Land;
    }

    private sealed class Layer
    {
        public int Stamp = int.MinValue, Geometry, Count = -1, LastFrame, VisibilityStamp = int.MinValue;
        // Each quad's colour as last packed; see Recolour.
        public Vector3[] Hues = Array.Empty<Vector3>();
        // The quad and visible-index ranges this layer owns; a repack that
        // fits reuses them, so a fade's repeated repacks leave no waste.
        public int QuadBase, VisibleBase, Reserved;
        public readonly List<Group> Groups = new();
        // HD land packed with each texture's HD filter. A zoom or filter-setting
        // change (HdKey) re-checks those filters; only a changed one repacks.
        public bool HasHd;
        public int HdKey;
        public readonly List<(Texture2D Texture, byte Filter)> HdFilters = new();
    }

    private readonly Dictionary<MeshLayer, Layer> _layers = new(ReferenceEqualityComparer.Instance);
    private readonly List<MeshLayer> _stale = new();
    internal Quad[] Quads = new Quad[16384];
    internal uint[] Visible = new uint[16384];
    internal int QuadCount, VisibleCount;
    internal readonly List<(int Start, int Count)> DirtyQuads = new(), DirtyVisible = new();
    internal bool AllDirty = true;
    // One draw per contiguous texture run within each category. Nonadjacent
    // runs cannot be regrouped: equal-depth primitives use submission order.
    internal readonly List<Draw> Draws = new(512);
    internal uint[] Merged = new uint[16384];
    internal int MergedCount;
    internal bool MergedDirty = true;
    private List<Group> _frameGroups = new(), _lastGroups = new();
    private bool _mergeNeeded = true;
    private Rid[] _rids = new Rid[1024];
    private int _frame;
    internal static long Packed, VisibleRebuilds, ResidentDraws, Resets;

    /// <summary>A layer whose colours alone changed is recoloured in place. GUO_DW_RECOLOUR=0 packs all of it again, as before.</summary>
    internal static bool Recolouring = System.Environment.GetEnvironmentVariable("GUO_DW_RECOLOUR") != "0";
    /// <summary>GUO_DW_RECOLOUR_VERIFY=1 compares every quad of a recoloured layer with a fresh one.</summary>
    internal static bool RecolourVerify = System.Environment.GetEnvironmentVariable("GUO_DW_RECOLOUR_VERIFY") == "1";
    internal static long Recoloured, RecolourChecks, RecolourMismatches;

    internal void BeginFrame()
    {
        _frameGroups.Clear();
        _frame++;
        _hdKeyFrame = -1;
        if (_frame % 600 == 0) Collect();
    }

    private int _hdKey, _hdKeyFrame = -1;

    // What Art.HdSampler depends on besides the texture: zoom and the HD filter setting.
    // A change only prompts a re-check (HdFiltersChanged), not a repack.
    private int HdKey()
    {
        if (_hdKeyFrame == _frame) return _hdKey;
        _hdKeyFrame = _frame;
        double zoom = GUO.Client.Game?.GetScene<GUO.Game.Scenes.GameScene>()?.Camera.Zoom ?? 1f;
        var mode = GUO.Configuration.ProfileManager.CurrentProfile?.HdFilter ?? GUO.Configuration.HdFilterMode.Auto;
        return _hdKey = HashCode.Combine(zoom, mode);
    }

    /// <summary>Queues one layer's visible groups. False when a texture cannot be drawn here.</summary>
    internal bool Add(MeshLayer layer, bool land, Rid hue, Rid light, out string reason)
    {
        reason = null;
        if (layer.Count == 0) return true;
        if (!_layers.TryGetValue(layer, out var entry))
            _layers.Add(layer, entry = new Layer());
        entry.LastFrame = _frame;
        bool stale = entry.Stamp != layer.ContentStamp || entry.Count != layer.Count;
        if (stale && Recolouring && entry.Count == layer.Count && entry.Geometry == layer.GeometryStamp)
        {
            Recolour(layer, land, entry);
            stale = false;
        }
        if (stale || (entry.HasHd && HdFiltersChanged(entry)))
        {
            if (!Pack(layer, land, entry, hue, light, out reason)) return false;
        }
        // A layer not reset since it was last read (its chunk's walk was reused) is unchanged.
        bool same = entry.VisibilityStamp == layer.VisibilityStamp;
        entry.VisibilityStamp = layer.VisibilityStamp;
        foreach (var group in entry.Groups)
        {
            var visible = layer.Visible.AsSpan(group.Start, group.End - group.Start);
            if (!same && !visible.SequenceEqual(group.Previous))
            {
                int n = 0;
                for (int i = 0; i < visible.Length; i++)
                    if (visible[i]) Visible[group.VisibleBase + n++] = (uint)(group.Base + i);
                group.VisibleCount = n;
                visible.CopyTo(group.Previous);
                _mergeNeeded = true;
                VisibleRebuilds++;
            }
            if (group.VisibleCount == 0) continue;
            _frameGroups.Add(group);
        }
        return true;
    }

    // A smooth zoom changes HdKey every frame, but the filter an HD texture gets
    // changes only at a few zoom steps: repack on the filter, not on the zoom.
    private bool HdFiltersChanged(Layer entry)
    {
        int key = HdKey();
        if (entry.HdKey == key) return false;
        entry.HdKey = key;
        foreach (var (texture, filter) in entry.HdFilters)
            if (OrderedWorldDevice.Filters.ForTexture(texture) != filter) return true;
        return false;
    }

    private bool Pack(MeshLayer layer, bool land, Layer entry, Rid hue, Rid light, out string reason)
    {
        reason = null;
        entry.Groups.Clear();
        entry.HasHd = false;
        entry.HdFilters.Clear();
        entry.Count = -1; // until it is complete
        int count = layer.Count;
        if (entry.Hues.Length < count) entry.Hues = new Vector3[count];
        if (entry.Reserved < count) Allocate(entry, count);
        // One interop call per texture run (the layer is texture-sorted), not two per quad.
        if (_rids.Length < count) _rids = new Rid[Math.Max(count, _rids.Length * 2)];
        Texture2D last = null;
        Rid lastRid = default;
        byte lastFilter = OrderedWorldDevice.Filters.Nearest;
        int i = 0;
        while (i < count)
        {
            var group = new Group { Start = i, Arts = new OrderedWorldDevice.Textures[OrderedWorldDevice.ArtSlots] };
            int start = i;
            while (i < count)
            {
                Texture2D texture = layer.Textures[i];
                if (texture == null) { reason = "missing resident texture"; return false; }
                if (!ReferenceEquals(texture, last))
                {
                    // HD land is admitted with its HD filter (the canvas's
                    // DrawMeshLayer choice) instead of rejecting.
                    last = texture;
                    lastRid = texture.GetRid();
                    lastFilter = OrderedWorldDevice.Filters.ForTexture(texture);
                    if (GUO.Renderer.Arts.Art.IsHdTexture(texture))
                    {
                        entry.HasHd = true;
                        entry.HdFilters.Add((texture, lastFilter));
                    }
                }
                Rid rid = _rids[i] = lastRid;
                int slot = -1;
                for (int a = 0; a < group.ArtCount; a++) if (group.Arts[a].ArtRs == rid) { slot = a; break; }
                if (slot < 0)
                {
                    if (group.ArtCount == OrderedWorldDevice.ArtSlots) break;
                    slot = group.ArtCount++;
                    group.Arts[slot] = new OrderedWorldDevice.Textures(rid, hue, light, lastFilter);
                }
                i++;
            }
            group.End = i;
            group.Land = land;
            // Canonical art order, so groups on the same pages share one set and one draw.
            Array.Sort(group.Arts, 0, group.ArtCount, ArtOrder);
            group.Set = new OrderedWorldDevice.TextureSet(group.Arts[0]);
            for (int a = 1; a < group.ArtCount; a++) group.Set = group.Set.WithArt(a, group.Arts[a].ArtRs, group.Arts[a].Filter);
            int size = group.End - start;
            group.Base = entry.QuadBase + start;
            group.VisibleBase = entry.VisibleBase + start;
            group.Previous = new bool[size];
            group.VisibleCount = 0;
            for (int q = 0; q < size; q++)
            {
                int index = start + q;
                ref readonly MeshQuad m = ref layer.Vertices[index];
                Rid rid = _rids[index];
                int slot = 0;
                for (int a = 0; a < group.ArtCount; a++) if (group.Arts[a].ArtRs == rid) { slot = a; break; }
                int selector = (int)OrderedWorldDevice.Selector(slot, group.Arts[slot].Filter);
                entry.Hues[index] = m.Hue0;
                Quads[group.Base + q] = PackQuad(m, land, layer.Depths[index], selector, land ? (sbyte)-128 : layer.ObjectZ[index]);
                Quads[group.Base + q].Aux.W = BitConverter.UInt32BitsToSingle(layer.SurfaceData[index]);
            }
            DirtyQuads.Add((group.Base, size));
            Packed += size;
            entry.Groups.Add(group);
        }
        _mergeNeeded = true;
        entry.Stamp = layer.ContentStamp;
        entry.Geometry = layer.GeometryStamp;
        entry.Count = count;
        if (entry.HasHd) entry.HdKey = HdKey();
        entry.VisibilityStamp = int.MinValue; // fresh groups: compare once
        return true;
    }

    /// <summary>
    /// Fades and hues leave the geometry alone, and the walk of a moving view
    /// writes every fade again, mostly with the value it had. Only the quads whose
    /// colour differs from the packed one are sent; the groups and their visible
    /// lists stay. Every writer gives a quad's four corners one colour.
    /// </summary>
    private void Recolour(MeshLayer layer, bool land, Layer entry)
    {
        int from = -1, to = -1;
        for (int i = 0; i < entry.Count; i++)
        {
            Vector3 hue = layer.Vertices[i].Hue0;
            if (hue == entry.Hues[i]) continue;
            entry.Hues[i] = hue;
            ref Quad quad = ref Quads[entry.QuadBase + i];
            quad.A.PackedHue = quad.B.PackedHue = quad.C.PackedHue = quad.D.PackedHue =
                OrderedWorldCapture.PackHue(UltimaBatcher2D.Encode(hue), land);
            Recoloured++;
            // Quads close to each other go in one update: a call costs more than a few unchanged quads.
            if (from >= 0 && i - to > 16)
            {
                DirtyQuads.Add((entry.QuadBase + from, to - from + 1));
                from = -1;
            }
            if (from < 0) from = i;
            to = i;
        }
        if (from >= 0) DirtyQuads.Add((entry.QuadBase + from, to - from + 1));
        entry.Stamp = layer.ContentStamp;
        if (RecolourVerify) VerifyRecolour(layer, land, entry);
    }

    private void VerifyRecolour(MeshLayer layer, bool land, Layer entry)
    {
        for (int i = 0; i < entry.Count; i++)
        {
            ref Quad quad = ref Quads[entry.QuadBase + i];
            Quad fresh = PackQuad(layer.Vertices[i], land, layer.Depths[i], (int)quad.Aux.Y, land ? (sbyte)-128 : layer.ObjectZ[i]);
            fresh.Aux.W = BitConverter.UInt32BitsToSingle(layer.SurfaceData[i]);
            RecolourChecks++;
            if (!MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref fresh, 1))
                .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref quad, 1)))) RecolourMismatches++;
        }
    }

    private static readonly Comparer<OrderedWorldDevice.Textures> ArtOrder =
        Comparer<OrderedWorldDevice.Textures>.Create((a, b) => a.ArtRs.Id.CompareTo(b.ArtRs.Id));

    /// <summary>After the frame's Adds: the merged draws, rebuilt when a group's visibility or the group list changed.</summary>
    internal void Merge()
    {
        bool same = !_mergeNeeded && _frameGroups.Count == _lastGroups.Count;
        for (int i = 0; same && i < _frameGroups.Count; i++) same = ReferenceEquals(_frameGroups[i], _lastGroups[i]);
        (_lastGroups, _frameGroups) = (_frameGroups, _lastGroups);
        ResidentDraws += Draws.Count;
        if (same) return;
        _mergeNeeded = false;
        Draws.Clear();
        MergedCount = 0;
        // ADR-0044: land before statics, preserving traversal within each.
        // Only adjacent runs with identical bindings may share a draw. A global
        // texture bucket changes A,B,A into A,A,B and changes equal-depth cover.
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var group in _lastGroups)
            {
                if (group.Land != (pass == 0)) continue;
                int at = Reserve(ref Merged, ref MergedCount, group.VisibleCount);
                Array.Copy(Visible, group.VisibleBase, Merged, at, group.VisibleCount);
                int previous = Draws.Count - 1;
                if (previous >= 0 && Draws[previous].Land == group.Land
                    && Draws[previous].Textures == group.Set)
                {
                    var draw = Draws[previous];
                    draw.Count += (uint)group.VisibleCount;
                    Draws[previous] = draw;
                }
                else
                {
                    Draws.Add(new Draw { VisibleBase = (uint)at,
                        Count = (uint)group.VisibleCount, Textures = group.Set, Land = group.Land });
                }
            }
        }
        MergedDirty = true;
    }

    private static Quad PackQuad(in MeshQuad m, bool land, float depth, int slot, sbyte z)
    {
        // Land is the canvas mesh path (UNORM8 colours, mesh diagonal); a
        // meshed static is the rect sprite path (float colours, rect diagonal).
        bool mesh = land, rect = !land;
        Color c0 = UltimaBatcher2D.Encode(m.Hue0), c1 = UltimaBatcher2D.Encode(m.Hue1);
        Color c2 = UltimaBatcher2D.Encode(m.Hue2), c3 = UltimaBatcher2D.Encode(m.Hue3);
        return new Quad
        {
            A = OrderedWorldCapture.PackVertex(m.Position0, m.TextureCoordinate0, c0, m.Normal0, mesh, rect),
            B = OrderedWorldCapture.PackVertex(m.Position1, m.TextureCoordinate1, c1, m.Normal1, mesh, rect),
            C = OrderedWorldCapture.PackVertex(m.Position2, m.TextureCoordinate2, c2, m.Normal2, mesh, rect),
            D = OrderedWorldCapture.PackVertex(m.Position3, m.TextureCoordinate3, c3, m.Normal3, mesh, rect),
            Aux = new OrderedWorldDevice.Float4(depth, slot, z, 0),
        };
    }

    /// <summary>
    /// A layer's quad and visible-index ranges (the same size, reserved
    /// together): first fit from the ranges dropped or outgrown layers left,
    /// else fresh at the end. Without reuse a long walk filled the buffers
    /// with waste until Collect repacked everything in one frame.
    /// </summary>
    private void Allocate(Layer entry, int count)
    {
        if (entry.Reserved > 0) Free(entry);
        for (int i = 0; i < _free.Count; i++)
        {
            var f = _free[i];
            if (f.Size < count) continue;
            entry.QuadBase = f.Quad; entry.VisibleBase = f.Visible; entry.Reserved = count;
            if (f.Size > count) _free[i] = (f.Quad + count, f.Visible + count, f.Size - count);
            else _free.RemoveAt(i);
            return;
        }
        entry.QuadBase = Reserve(ref Quads, ref QuadCount, count);
        entry.VisibleBase = Reserve(ref Visible, ref VisibleCount, count);
        entry.Reserved = count;
    }

    private void Free(Layer entry)
    {
        if (entry.Reserved > 0 && _free.Count < 4096) _free.Add((entry.QuadBase, entry.VisibleBase, entry.Reserved));
        entry.Reserved = 0;
    }

    private readonly List<(int Quad, int Visible, int Size)> _free = new();

    /// <summary>
    /// Room for this many quads at once. Growing later copies them all, and the
    /// device sends them all again, in a frame that is travelling.
    /// </summary>
    internal void Reserve(int quads)
    {
        if (quads > Quads.Length) Array.Resize(ref Quads, quads);
        if (quads > Visible.Length) Array.Resize(ref Visible, quads);
        if (quads > Merged.Length) Array.Resize(ref Merged, quads);
    }

    private static int Reserve<T>(ref T[] array, ref int used, int size)
    {
        int at = used;
        used += size;
        if (used > array.Length)
        {
            int next = array.Length;
            while (next < used) next *= 2;
            Array.Resize(ref array, next);
        }
        return at;
    }

    /// <summary>Drops layers not drawn for a while; compacts by rebuilding from scratch.</summary>
    private void Collect()
    {
        // Forget layers not drawn for ten seconds; their ranges become waste.
        // Compact only when waste outweighs live quads: a reset repacks and
        // re-uploads everything visible on the next frame.
        _stale.Clear();
        int live = 0;
        foreach (var pair in _layers)
        {
            if (_frame - pair.Value.LastFrame > 600) { _stale.Add(pair.Key); continue; }
            live += pair.Value.Reserved;
        }
        foreach (var layer in _stale) { Free(_layers[layer]); _layers.Remove(layer); }
        if (QuadCount <= 2 * live + 65536) return;
        _layers.Clear();
        _free.Clear();
        QuadCount = VisibleCount = 0;
        DirtyQuads.Clear(); DirtyVisible.Clear();
        AllDirty = true;
        _mergeNeeded = true;
        Resets++;
    }

    internal void Uploaded()
    {
        MergedDirty = false;
        DirtyQuads.Clear();
        DirtyVisible.Clear();
        AllDirty = false;
    }

    internal void Invalidate() => AllDirty = true;
}
