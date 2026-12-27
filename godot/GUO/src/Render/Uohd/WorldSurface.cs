// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using GUO.Game.GameObjects;
using GUO.Game.Managers;

namespace GUO.Renderer.Uohd;

// One indexed surface per atlas and chunk. Keep CPU positions and indices for
// ray selection, with one bounds test per object before visiting triangles.
internal sealed class WorldSurface : IDisposable
{
    private readonly List<Vector3> _points, _normals;
    private readonly List<Vector2> _uv, _hues;
    private readonly List<Color> _colors;
    private readonly List<int> _indices;
    private readonly List<Part> _parts;
    private readonly record struct Part(GameObject Owner, Aabb Bounds, int Start, int End, ushort? Art, float DepthOffset);

    // These lists grow to thousands of entries, and walking builds chunks again all the time. A new surface goes on with
    // the lists of one that was let go.
    private sealed class Lists
    {
        internal readonly List<Vector3> Points = new(), Normals = new();
        internal readonly List<Vector2> Uv = new(), Hues = new();
        internal readonly List<Color> Colors = new();
        internal readonly List<int> Indices = new();
        internal readonly List<Part> Parts = new();
    }
    private const int MaxSpare = 64;
    private static readonly Stack<Lists> Spare = new();
    private Lists _lists;
    internal static void ForgetSpare() => Spare.Clear();

    private readonly MeshInstance3D _instance;
    private readonly ArrayMesh _mesh = new();
    private Aabb _bounds;
    private int _firstVertex, _firstIndex;
    private bool _dynamic;
    internal int Count => _points.Count;
    // A surface batches one atlas. Avoid a native call for every billboard
    // while still picking up atlas changes on the next frame.
    private Vector2? _atlasSize;
    internal Vector2 AtlasSize(Texture2D atlas) => _atlasSize ??= atlas.GetSize();
    internal const int SingleSided = 16;
    // Low seven bits and the fraction of UV2.y belong to the material.
    // Keep this encoding in sync with world.gdshader.
    private const int DepthCode = 128;
    private const float DepthStep = .0001f;
    private const int MaxRank = 50;
    // ClassicUO's CanopyLead. Foliage must win even on maps where the
    // trunk follows the leaves in the tile chain.
    private const int CanopyRank = 200;
    internal const int CanopyLead = CanopyRank * DepthCode;
    // Above the hue in UV2.x: what UO blends. Nothing here does, so the shader leaves pixels out instead.
    internal const int SeeThrough = 1 << 15, LightOnly = 1 << 16;

    internal static int DepthLayer(GameObject owner, bool slab)
    {
        int layer = 0;
        for (var prev = owner.TPrevious; prev != null && layer < 10; prev = prev.TPrevious)
            if (prev is Static or Multi or Item) layer++;
        // Coprime strides keep all four tile parities distinct. Limit
        // displacement to .005 tiles, below the gap between floor layers.
        int parity = (owner.X & 1) + 2 * (owner.Y & 1);
        int rank = 1 + 3 * parity + 4 * layer;
        return (slab ? rank - MaxRank : rank) * DepthCode;
    }

    private readonly Bitmap _mask;

    internal WorldSurface(Node parent, ShaderMaterial material, Bitmap mask, bool emitter, bool actor)
    {
        _mask = mask;
        _lists = Spare.TryPop(out var spare) ? spare : new Lists();
        (_points, _normals, _uv, _hues) = (_lists.Points, _lists.Normals, _lists.Uv, _lists.Hues);
        (_colors, _indices, _parts) = (_lists.Colors, _lists.Indices, _lists.Parts);
        _instance = new MeshInstance3D
        {
            Mesh = _mesh, MaterialOverride = material,
            Layers = actor ? 2u : 1u,
            CastShadow = emitter ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.DoubleSided
        };
        parent.AddChild(_instance);
    }

    internal void Vertex(Vector3 p, Vector3 normal, Vector2 uv, Vector2 hue)
    {
        _points.Add(p);
        _normals.Add(normal);
        _uv.Add(uv);
        _hues.Add(hue);
    }

    /// <summary>Adds a whole shape: what a call of Vertex and Index for each of its corners would give.</summary>
    internal void Model(GUO.Game.WorldModels.WorldModel model, Vector3 at, Vector2 hue, Basis? rotation)
    {
        var ready = model.Ready;
        int start = Count, count = ready.Points.Length, first = _indices.Count;
        var points = Room(_points, count);
        var normals = Room(_normals, count);
        if (rotation is { } turn)
        {
            var center = new Vector3(.5f, 0, .5f);
            for (int i = 0; i < count; i++)
            {
                points[i] = at + (center + turn * (ready.Points[i] - center));
                normals[i] = (turn * ready.Normals[i]).Normalized();
            }
        }
        else
        {
            for (int i = 0; i < count; i++) points[i] = at + ready.Points[i];
            ready.Normals.CopyTo(normals);
        }
        ready.Uv.CopyTo(Room(_uv, count));
        var hues = Room(_hues, count);
        var single = new Vector2(hue.X, hue.Y + SingleSided);
        for (int i = 0; i < count; i++) hues[i] = ready.BothSides[i] ? hue : single;
        var indices = Room(_indices, model.Indices.Length);
        for (int i = 0; i < indices.Length; i++) indices[i] = start + model.Indices[i];

        static Span<T> Room<T>(List<T> list, int more)
        {
            int from = list.Count;
            CollectionsMarshal.SetCount(list, from + more);
            return CollectionsMarshal.AsSpan(list)[from..];
        }
    }

    internal void Tint(Color color) => _colors.Add(color);

#if DEBUG
    // Inspect the actual submitted mobile vertices, including cached frames.
    internal bool CheckPixels(out bool edge, out bool solid)
    {
        edge = solid = false;
        if (Count == 0) return _mesh.GetSurfaceCount() == 0;
        if (_mesh.GetSurfaceCount() != 1) return false;
        if (Count % 4 != 0 || _indices.Count != Count / 4 * 6 || _modes?.Length != Count) return false;
        for (int i = 0; i < Count; i += 4)
        {
            float coverage = (_modes[i].Y - MathF.Floor(_modes[i].Y)) * 4;
            if (coverage < .0624f || coverage > 1.001f) return false;
            edge |= coverage < .65f;
            solid |= coverage > .99f;
            for (int j = 1; j < 4; j++)
                if (_modes[i] != _modes[i + j] || _tints[i] != _tints[i + j] || _uv[i] != _uv[i + j]) return false;
        }
        return true;
    }
#endif

    internal void Index(int index) => _indices.Add(index);

    internal void Quad(int start, int stride = 2)
    {
        Index(start); Index(start + 1); Index(start + stride);
        Index(start + 1); Index(start + stride + 1); Index(start + stride);
    }

    internal void Finish(GameObject owner, ushort? art = null)
    {
        if (_firstVertex == Count) return;
        var min = _points[_firstVertex];
        var max = min;
        foreach (ref readonly var p in CollectionsMarshal.AsSpan(_points)[(_firstVertex + 1)..])
        {
            if (p.X < min.X) min.X = p.X; else if (p.X > max.X) max.X = p.X;
            if (p.Y < min.Y) min.Y = p.Y; else if (p.Y > max.Y) max.Y = p.Y;
            if (p.Z < min.Z) min.Z = p.Z; else if (p.Z > max.Z) max.Z = p.Z;
        }
        var box = new Aabb(min, max - min).Grow(.001f);
        _bounds = _parts.Count == 0 ? box : _bounds.Merge(box);
        float offset = MathF.Floor(_hues[_firstVertex].Y / DepthCode) * DepthStep;
        _parts.Add(new Part(owner, box, _firstIndex, _indices.Count, art, offset));
        _firstVertex = Count;
        _firstIndex = _indices.Count;
    }

    internal void Reset()
    {
        _dynamic = true;
        _atlasSize = null;
        if (!_localMesh) _mesh.ClearSurfaces();
        Clear();
        _firstIndex = _firstVertex = 0;
    }

    private void Clear()
    {
        _points.Clear(); _colors.Clear(); _normals.Clear(); _hues.Clear(); _uv.Clear(); _indices.Clear(); _parts.Clear();
    }

    // Godot copies the lists on submission. Animated meshes, whose topology usually stays
    // fixed across frames, keep what they sent to compare it with the next frame's.
    private bool Kept => _dynamic || _colors.Count != 0;
    private static Vector3[] _rebased = new Vector3[4096];
    private Vector3[] _vertices, _directions;
    private Vector2[] _texcoords, _modes;
    private Color[] _tints;
    private int[] _triangles;
    private bool _localMesh;

    // Skinned vertices are already relative to the camera target. Compare
    // the exact bytes Godot received, without allocating a second snapshot.
    private static bool Unchanged<T>(List<T> current, T[] submitted) where T : unmanaged =>
        MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(current)).SequenceEqual(
            MemoryMarshal.AsBytes(submitted.AsSpan()));

    private Span<T> Stage<T>(List<T> values, ref T[] buffer)
    {
        if (!Kept) return CollectionsMarshal.AsSpan(values);
        if (buffer?.Length != values.Count) buffer = new T[values.Count];
        values.CopyTo(buffer);
        return buffer;
    }

    internal void Upload(Vector3? localOrigin = null)
    {
        // Picking data was rebuilt even on a pose-cache hit. Reuse only the
        // GPU mesh, and clear it when the last mobile leaves this atlas.
        if (_localMesh)
        {
            if (localOrigin is { } position && Unchanged(_points, _vertices) &&
                Unchanged(_normals, _directions) && Unchanged(_uv, _texcoords) &&
                Unchanged(_hues, _modes) && Unchanged(_colors, _tints) &&
                Unchanged(_indices, _triangles))
            {
                _instance.Position = position;
                return;
            }
            _mesh.ClearSurfaces();
            _localMesh = false;
        }
        if (_indices.Count == 0) return;
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        // Rotate small coordinates on the GPU. Directly transforming map
        // coordinates thousands of tiles out loses the separation at joints.
        var vertices = Stage(_points, ref _vertices);
        if (localOrigin is { } origin) _instance.Position = origin;
        else
        {
            var anchor = vertices[0].Floor();
            _instance.Position = anchor;
            if (!Kept)      // picking needs the list as it is
            {
                if (_rebased.Length < vertices.Length) _rebased = new Vector3[Math.Max(vertices.Length, 2 * _rebased.Length)];
                vertices = _rebased.AsSpan(0, vertices.Length);
            }
            var points = CollectionsMarshal.AsSpan(_points);
            for (int i = 0; i < vertices.Length; ++i) vertices[i] = points[i] - anchor;
        }
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        if (_colors.Count > 0) arrays[(int)Mesh.ArrayType.Color] = Stage(_colors, ref _tints);
        arrays[(int)Mesh.ArrayType.Normal] = Stage(_normals, ref _directions);
        arrays[(int)Mesh.ArrayType.TexUV] = Stage(_uv, ref _texcoords);
        arrays[(int)Mesh.ArrayType.TexUV2] = Stage(_hues, ref _modes);
        arrays[(int)Mesh.ArrayType.Index] = Stage(_indices, ref _triangles);
        _mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _localMesh = localOrigin.HasValue;
        _colors.Clear();
        _normals.Clear();
        if (_mask == null) _hues.Clear();
    }

    // The original's CheckMouseSelection rules: the mouse goes through effects and through a house that is being placed.
    private static bool Ignored(GameObject owner) => owner switch
    {
        GameEffect => true,
        Multi piece => piece.IsHousePreview || (piece.State & CUSTOM_HOUSE_MULTI_OBJECT_FLAGS.CHMOF_PREVIEW) != 0,
        Item item => item.World.TargetManager.TargetingState == CursorTarget.MultiPlacement,
        _ => false
    };

    internal void Pick(Vector3 origin, Vector3 ray, ref float nearest, ref GameObject hit, float rayScale = 1)
    {
        var end = origin + ray * MathF.Min(320, nearest + (CanopyRank + MaxRank) * DepthStep * rayScale);
        if (!_bounds.IntersectsSegment(origin, end)) return;
        foreach (var part in _parts)
        {
            if (!part.Bounds.IntersectsSegment(origin, end) || Ignored(part.Owner)) continue;
            for (int i = part.Start; i < part.End; i += 3)
            {
                int a = _indices[i], b = _indices[i + 1], c = _indices[i + 2];
                var e = _points[b] - _points[a];
                var f = _points[c] - _points[a];
                var h = ray.Cross(f);
                float det = e.Dot(h);
                // Godot uses clockwise front faces. Match the page shader
                // when picking through an opening in a single-sided mesh.
                if (_mask != null && ((int)_hues[a].Y & SingleSided) != 0 && det > 0) continue;
                if (MathF.Abs(det) < 1e-8f) continue;
                var s = origin - _points[a];
                float u = s.Dot(h) / det, v = ray.Dot(s.Cross(e)) / det;
                if (u < 0 || v < 0 || u + v > 1) continue;
                float t = f.Dot(s.Cross(e)) / det - part.DepthOffset * rayScale;
                if (t <= 0 || t > nearest) continue;
                if (_mask != null)
                {
                    var uv = _uv[a] * (1 - u - v) + _uv[b] * u + _uv[c] * v;
                    var size = _mask.GetSize();
                    if (!_mask.GetBitv(((Vector2I)(uv * size)).Clamp(Vector2I.Zero, size - Vector2I.One))) continue;
                }
                else if (part.Art is ushort id)
                {
                    var sprite = Client.Game.UO.Arts.GetArt(id);
                    var uv = _uv[a] * (1 - u - v) + _uv[b] * u + _uv[c] * v;
                    var pixel = (Vector2I)(uv * sprite.Texture.GetSize());
                    if (!Client.Game.UO.Arts.PixelCheck(id, pixel.X - sprite.UV.X, pixel.Y - sprite.UV.Y)) continue;
                }
                hit = part.Owner;
                nearest = t;
            }
        }
    }

    public void Dispose()
    {
        if (GodotObject.IsInstanceValid(_instance)) _instance.QueueFree();
        _mesh.Dispose();
        if (_lists == null) return;
        Clear();
        if (Spare.Count < MaxSpare) Spare.Push(_lists);
        _lists = null;
    }
}
