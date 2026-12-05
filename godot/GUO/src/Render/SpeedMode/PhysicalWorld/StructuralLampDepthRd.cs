// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using GUO.Renderer.SpeedMode.Shadows;
using RD = Godot.RenderingDevice;
using N3 = System.Numerics.Vector3;
using N4 = System.Numerics.Vector4;

namespace GUO.Renderer.SpeedMode.PhysicalWorld;

/// <summary>
/// Render-thread-only multi-lamp 3D structural depth atlas (up to 6 nearest lamps).
/// Six perspective faces per lamp occupy a 6 x MaxLamps D32 atlas using pure
/// hardware depth (no gl_FragDepth write, no discard, preserving Early-Z / Hi-Z),
/// per-slot dirty caching, and CPU radius/frustum culling.
/// </summary>
internal sealed class StructuralLampDepthRd : IDisposable
{
    internal const int MaxLamps = 6;
    internal const int ParameterHeaderBytes = 48 + MaxLamps * 48; // 336 bytes
    private const float ZScale = PhysicalLampProjection.ZScale;

    private struct SlotState
    {
        public bool Valid;
        public ShadowLamp Lamp;
        public int FaceResolution;
        public ulong LocalGeoHash;
        public PhysicalWorldSnapshot Snapshot;
    }

    private struct FaceSlice
    {
        public int FirstVertex;
        public int VertexCount;
    }

    private RD _rd;
    private Rid _shader, _pipeline, _clearShader, _clearPipeline, _depth, _framebuffer, _vertices, _parameters, _set;
    private uint _vertexCapacity, _parameterCapacity;
    private int _maxResolution, _vertexCount;
    private byte[] _vertexUpload = Array.Empty<byte>(), _parameterUpload = Array.Empty<byte>();
    private readonly byte[] _pushScratch = new byte[48];
    private uint[] _knownScratch = Array.Empty<uint>();
    private PhysicalWorldSnapshot _lastSnapshot, _covered;
    private readonly SlotState[] _slots = new SlotState[MaxLamps];
    private readonly int[] _slotMap = new int[MaxLamps];
    private readonly bool[] _slotDirty = new bool[MaxLamps];
    private readonly ulong[] _slotHashes = new ulong[MaxLamps];
    private readonly FaceSlice[] _faceSlices = new FaceSlice[MaxLamps * 6];
    private readonly PhysicalLampProjection[] _coveredProjections = new PhysicalLampProjection[MaxLamps];
    private readonly List<PhysicalTriangle> _candidates = new(512);
    private int _coveredLampCount;
    private bool _lastBypass;

    internal Rid DepthRid => Ready ? _depth : default;
    internal Rid ParametersRid => Ready ? _parameters : default;
    internal bool Ready { get; private set; }
    internal int KnownReceiverCellCount { get; private set; }
    internal int TriangleCount => _vertexCount / 3;
    internal int GeometryUploads { get; private set; }
    internal int DepthDraws { get; private set; }
    internal PhysicalSnapshotKey SnapshotKey { get; private set; }
    internal PhysicalLampProjection Projection { get; private set; }
    internal int SlotOf(int index) => _slotMap[index];
#if DEBUG
    internal static bool ProbeBypass;
#endif

    internal void Render(RD device, PhysicalWorldSnapshot snapshot, in PhysicalLampProjection projection)
    {
        Span<PhysicalLampProjection> single = stackalloc PhysicalLampProjection[1];
        single[0] = projection;
        Render(device, snapshot, single);
    }

    internal void Render(RD device, PhysicalWorldSnapshot snapshot, ReadOnlySpan<PhysicalLampProjection> projections)
    {
        Ready = false;
        ArgumentNullException.ThrowIfNull(snapshot);
        int lampCount = Math.Min(projections.Length, MaxLamps);
        if (lampCount <= 0) return;
        try
        {
            if (snapshot.Overflow || snapshot.Triangles.Length > PhysicalWorldBuilder.MaxTriangles)
                throw new InvalidOperationException("Structural lamp snapshot exceeds its bounded domain.");
            _rd ??= device ?? throw new NotSupportedException("Structural lamps require Depth World RenderingDevice.");
            if (_rd != device) throw new InvalidOperationException("Structural lamp device changed during a ticket.");

            int neededMaxRes = 0;
            for (int i = 0; i < lampCount; i++)
                if (projections[i].FaceResolution > neededMaxRes) neededMaxRes = projections[i].FaceResolution;

            bool atlasRecreated = EnsureResources(neededMaxRes);

            AssignSlots(projections[..lampCount]);

            bool anyNeedHash = atlasRecreated;
            for (int i = 0; i < lampCount; i++)
            {
                int s = _slotMap[i];
                if (!_slots[s].Valid || !ReferenceEquals(_slots[s].Snapshot, snapshot) || !SameLamp(_slots[s].Lamp, projections[i].Lamp))
                    anyNeedHash = true;
            }
            if (anyNeedHash)
                ComputeLocalHashes(snapshot, projections[..lampCount]);

            bool anyDirty = false;
            bool allDirty = true;
            for (int i = 0; i < lampCount; i++)
            {
                int s = _slotMap[i];
                ref readonly var p = ref projections[i];
                bool sameSnapshot = _slots[s].Valid && ReferenceEquals(_slots[s].Snapshot, snapshot);
                ulong hash = sameSnapshot ? _slots[s].LocalGeoHash : _slotHashes[i];
                bool dirty = atlasRecreated
                    || !_slots[s].Valid
                    || !SameLamp(_slots[s].Lamp, p.Lamp)
                    || _slots[s].FaceResolution != p.FaceResolution
                    || _slots[s].LocalGeoHash != hash;
                _slotDirty[i] = dirty;
                if (dirty) anyDirty = true;
                else
                {
                    allDirty = false;
                    _slots[s].Snapshot = snapshot;
                }
            }

            bool coverageChanged = !ReferenceEquals(_covered, snapshot) || _coveredLampCount != lampCount;
            if (!coverageChanged)
            {
                for (int i = 0; i < lampCount; i++)
                {
                    if (!SameLamp(_coveredProjections[i].Lamp, projections[i].Lamp)) { coverageChanged = true; break; }
                }
            }

            int cells = checked(snapshot.Bounds.Width * snapshot.Bounds.Height);
            if (coverageChanged)
            {
                int totalKnown = checked(cells * lampCount);
                if (_knownScratch.Length < totalKnown) _knownScratch = new uint[totalKnown];
                int knownTotal = 0;
                for (int i = 0; i < lampCount; i++)
                {
                    knownTotal += projections[i].BuildKnownReceiverCells(snapshot, _knownScratch.AsSpan(i * cells, cells));
                    _coveredProjections[i] = projections[i];
                }
                KnownReceiverCellCount = knownTotal;
                _covered = snapshot;
                _coveredLampCount = lampCount;
            }

            bool bypass = false;
#if DEBUG
            bypass = ProbeBypass;
#endif
            UploadParameters(snapshot, projections[..lampCount], cells, bypass);

            if (anyDirty)
            {
                BuildAndUploadCulledVertices(snapshot, projections[..lampCount]);
                EnsureSet();
                DrawDepth(projections[..lampCount], allDirty);
                for (int i = 0; i < lampCount; i++)
                {
                    if (!_slotDirty[i]) continue;
                    int s = _slotMap[i];
                    _slots[s] = new SlotState
                    {
                        Valid = true,
                        Lamp = projections[i].Lamp,
                        FaceResolution = projections[i].FaceResolution,
                        LocalGeoHash = _slotHashes[i],
                        Snapshot = snapshot
                    };
                }
            }
            else if (!_vertices.IsValid)
            {
                EnsureBuffer(ref _vertices, ref _vertexCapacity, 64);
                EnsureSet();
            }

            _lastSnapshot = snapshot;
            Projection = projections[0];
            SnapshotKey = snapshot.Key;
            Ready = true;
        }
        catch { Dispose(); throw; }
    }

    private static bool SameLamp(in ShadowLamp a, in ShadowLamp b)
        => a.Position == b.Position && a.Radius == b.Radius;

    private void AssignSlots(ReadOnlySpan<PhysicalLampProjection> projections)
    {
        Span<bool> slotUsed = stackalloc bool[MaxLamps];
        for (int i = 0; i < projections.Length; i++) _slotMap[i] = -1;

        for (int i = 0; i < projections.Length; i++)
        {
            for (int s = 0; s < MaxLamps; s++)
            {
                if (slotUsed[s] || !_slots[s].Valid) continue;
                if (SameLamp(_slots[s].Lamp, projections[i].Lamp))
                {
                    _slotMap[i] = s;
                    slotUsed[s] = true;
                    break;
                }
            }
        }

        for (int i = 0; i < projections.Length; i++)
        {
            if (_slotMap[i] >= 0) continue;
            int chosen = -1;
            for (int s = 0; s < MaxLamps; s++)
            {
                if (!slotUsed[s] && !_slots[s].Valid) { chosen = s; break; }
            }
            if (chosen < 0)
            {
                for (int s = 0; s < MaxLamps; s++)
                {
                    if (!slotUsed[s]) { chosen = s; break; }
                }
            }
            _slotMap[i] = chosen;
            slotUsed[chosen] = true;
        }
    }

    private void ComputeLocalHashes(PhysicalWorldSnapshot snapshot, ReadOnlySpan<PhysicalLampProjection> projections)
    {
        int count = projections.Length;
        for (int i = 0; i < count; i++) _slotHashes[i] = 14695981039346656037UL;

        Span<float> minX = stackalloc float[MaxLamps];
        Span<float> maxX = stackalloc float[MaxLamps];
        Span<float> minY = stackalloc float[MaxLamps];
        Span<float> maxY = stackalloc float[MaxLamps];
        for (int i = 0; i < count; i++)
        {
            var lp = projections[i].Lamp.Position;
            float r = projections[i].Far;
            minX[i] = lp.X - r; maxX[i] = lp.X + r;
            minY[i] = lp.Y - r; maxY[i] = lp.Y + r;
        }

        foreach (ref readonly PhysicalTriangle tri in snapshot.Triangles.Span)
        {
            if ((tri.Material & PhysicalMaterial.BlocksLocalLight) == 0) continue;
            float tMinX = MathF.Min(tri.A.X, MathF.Min(tri.B.X, tri.C.X));
            float tMaxX = MathF.Max(tri.A.X, MathF.Max(tri.B.X, tri.C.X));
            float tMinY = MathF.Min(tri.A.Y, MathF.Min(tri.B.Y, tri.C.Y));
            float tMaxY = MathF.Max(tri.A.Y, MathF.Max(tri.B.Y, tri.C.Y));
            ulong th = HashTriangle(in tri);
            for (int i = 0; i < count; i++)
            {
                if (tMaxX < minX[i] || tMinX > maxX[i] || tMaxY < minY[i] || tMinY > maxY[i]) continue;
                _slotHashes[i] ^= th;
                _slotHashes[i] *= 1099511628211UL;
            }
        }
    }

    private static ulong HashTriangle(in PhysicalTriangle t)
    {
        ulong h = 14695981039346656037UL;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(t.A.X)) * 1099511628211UL;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(t.A.Y)) * 1099511628211UL;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(t.A.Z)) * 1099511628211UL;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(t.B.X)) * 1099511628211UL;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(t.B.Y)) * 1099511628211UL;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(t.B.Z)) * 1099511628211UL;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(t.C.X)) * 1099511628211UL;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(t.C.Y)) * 1099511628211UL;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(t.C.Z)) * 1099511628211UL;
        return h;
    }

    private bool EnsureResources(int maxResolution)
    {
        if (!_shader.IsValid)
        {
            using var source = new RDShaderSource
            {
                Language = RD.ShaderLanguage.Glsl,
                SourceVertex = VertexGlsl,
                SourceFragment = FragmentGlsl
            };
            using var code = _rd.ShaderCompileSpirVFromSource(source);
            if (!string.IsNullOrEmpty(code.CompileErrorVertex) || !string.IsNullOrEmpty(code.CompileErrorFragment))
                throw new InvalidOperationException(code.CompileErrorVertex + code.CompileErrorFragment);
            _shader = _rd.ShaderCreateFromSpirV(code, "guo_structural_lamp_depth");
            Require(_shader, "shader");
        }
        if (!_clearShader.IsValid)
        {
            using var clearSource = new RDShaderSource
            {
                Language = RD.ShaderLanguage.Glsl,
                SourceVertex = ClearVertexGlsl,
                SourceFragment = FragmentGlsl
            };
            using var clearCode = _rd.ShaderCompileSpirVFromSource(clearSource);
            if (!string.IsNullOrEmpty(clearCode.CompileErrorVertex) || !string.IsNullOrEmpty(clearCode.CompileErrorFragment))
                throw new InvalidOperationException(clearCode.CompileErrorVertex + clearCode.CompileErrorFragment);
            _clearShader = _rd.ShaderCreateFromSpirV(clearCode, "guo_structural_lamp_clear");
            Require(_clearShader, "clear_shader");
        }

        if (_depth.IsValid && _maxResolution >= maxResolution) return false;

        Free(ref _pipeline);
        Free(ref _clearPipeline);
        Free(ref _framebuffer);
        Free(ref _depth);
        Array.Clear(_slots, 0, _slots.Length);

        var usage = RD.TextureUsageBits.DepthStencilAttachmentBit | RD.TextureUsageBits.SamplingBit | RD.TextureUsageBits.CanCopyFromBit;
        if (!_rd.TextureIsFormatSupportedForUsage(RD.DataFormat.D32Sfloat, usage))
            throw new NotSupportedException("Structural lamps require sampleable D32 depth.");

        using var format = new RDTextureFormat
        {
            Width = (uint)(maxResolution * 6),
            Height = (uint)(maxResolution * MaxLamps),
            Depth = 1,
            ArrayLayers = 1,
            Mipmaps = 1,
            TextureType = RD.TextureType.Type2D,
            Samples = RD.TextureSamples.Samples1,
            Format = RD.DataFormat.D32Sfloat,
            UsageBits = usage
        };
        using var view = new RDTextureView();
        _depth = _rd.TextureCreate(format, view);
        Require(_depth, "atlas");
        _framebuffer = _rd.FramebufferCreate(new Godot.Collections.Array<Rid> { _depth });
        Require(_framebuffer, "framebuffer");

        long fbFormat = _rd.FramebufferGetFormat(_framebuffer);
        using var raster = new RDPipelineRasterizationState { CullMode = RD.PolygonCullMode.Disabled };
        using var samples = new RDPipelineMultisampleState();
        using var depth = new RDPipelineDepthStencilState
        {
            EnableDepthTest = true,
            EnableDepthWrite = true,
            DepthCompareOperator = RD.CompareOperator.LessOrEqual
        };
        using var blend = new RDPipelineColorBlendState();
        _pipeline = _rd.RenderPipelineCreate(_shader, fbFormat, RD.InvalidId,
            RD.RenderPrimitive.Triangles, raster, samples, depth, blend);
        Require(_pipeline, "pipeline");
        if (!_rd.RenderPipelineIsValid(_pipeline)) throw new InvalidOperationException("Structural lamp pipeline is invalid.");

        using var clearDepth = new RDPipelineDepthStencilState
        {
            EnableDepthTest = true,
            EnableDepthWrite = true,
            DepthCompareOperator = RD.CompareOperator.Always
        };
        _clearPipeline = _rd.RenderPipelineCreate(_clearShader, fbFormat, RD.InvalidId,
            RD.RenderPrimitive.Triangles, raster, samples, clearDepth, blend);
        Require(_clearPipeline, "clear_pipeline");

        _maxResolution = maxResolution;
        return true;
    }

    private void BuildAndUploadCulledVertices(PhysicalWorldSnapshot snapshot, ReadOnlySpan<PhysicalLampProjection> projections)
    {
        int totalVertices = 0;
        var span = snapshot.Triangles.Span;

        for (int i = 0; i < projections.Length; i++)
        {
            if (!_slotDirty[i]) continue;
            ref readonly var p = ref projections[i];
            var lp = p.Lamp.Position;
            float far = p.Far, near = p.Near, tan = p.Tangent;
            float minX = lp.X - far, maxX = lp.X + far;
            float minY = lp.Y - far, maxY = lp.Y + far;
            float zSpan = far / ZScale;
            float minZ = lp.Z - zSpan, maxZ = lp.Z + zSpan;
            float upCutoffZ = lp.Z + near / ZScale;

            _candidates.Clear();
            bool anyAboveLamp = false;
            foreach (ref readonly PhysicalTriangle tri in span)
            {
                if ((tri.Material & PhysicalMaterial.BlocksLocalLight) == 0) continue;
                float tMinX = MathF.Min(tri.A.X, MathF.Min(tri.B.X, tri.C.X));
                float tMaxX = MathF.Max(tri.A.X, MathF.Max(tri.B.X, tri.C.X));
                if (tMaxX < minX || tMinX > maxX) continue;
                float tMinY = MathF.Min(tri.A.Y, MathF.Min(tri.B.Y, tri.C.Y));
                float tMaxY = MathF.Max(tri.A.Y, MathF.Max(tri.B.Y, tri.C.Y));
                if (tMaxY < minY || tMinY > maxY) continue;
                float tMinZ = MathF.Min(tri.A.Z, MathF.Min(tri.B.Z, tri.C.Z));
                float tMaxZ = MathF.Max(tri.A.Z, MathF.Max(tri.B.Z, tri.C.Z));
                if (tMaxZ < minZ || tMinZ > maxZ) continue;
                if (tMaxZ > upCutoffZ) anyAboveLamp = true;
                _candidates.Add(tri);
            }

            for (int face = 0; face < 6; face++)
            {
                int sliceIdx = i * 6 + face;
                if (face == 4 && !anyAboveLamp)
                {
                    _faceSlices[sliceIdx] = default;
                    continue;
                }

                PhysicalLampProjection.Basis(face, out N3 fwd, out N3 right, out N3 up);
                int startVertex = totalVertices;
                int faceVerts = 0;

                for (int c = 0; c < _candidates.Count; c++)
                {
                    var tri = _candidates[c];
                    N3 pa = tri.A - lp; pa.Z *= ZScale;
                    N3 pb = tri.B - lp; pb.Z *= ZScale;
                    N3 pc = tri.C - lp; pc.Z *= ZScale;

                    float ma = N3.Dot(fwd, pa), mb = N3.Dot(fwd, pb), mc = N3.Dot(fwd, pc);
                    if (ma < near && mb < near && mc < near) continue;
                    if (ma > far && mb > far && mc > far) continue;

                    if (ma > 0f && mb > 0f && mc > 0f)
                    {
                        float ua = N3.Dot(right, pa), ub = N3.Dot(right, pb), uc = N3.Dot(right, pc);
                        float ta = ma * tan, tb = mb * tan, tc = mc * tan;
                        if ((ua < -ta && ub < -tb && uc < -tc) || (ua > ta && ub > tb && uc > tc)) continue;
                        float wa = N3.Dot(up, pa), wb = N3.Dot(up, pb), wc = N3.Dot(up, pc);
                        if ((wa < -ta && wb < -tb && wc < -tc) || (wa > ta && wb > tb && wc > tc)) continue;
                    }

                    EnsureVertexScratch((totalVertices + 3) * 16);
                    var dst = MemoryMarshal.Cast<byte, N4>(_vertexUpload.AsSpan(totalVertices * 16, 48));
                    dst[0] = new N4(tri.A, 1f);
                    dst[1] = new N4(tri.B, 1f);
                    dst[2] = new N4(tri.C, 1f);
                    totalVertices += 3;
                    faceVerts += 3;
                }

                _faceSlices[sliceIdx] = new FaceSlice { FirstVertex = startVertex, VertexCount = faceVerts };
            }
        }

        int bytes = checked(totalVertices * 16);
        EnsureBuffer(ref _vertices, ref _vertexCapacity, Math.Max(64, bytes));
        if (bytes > 0 && _rd.BufferUpdate(_vertices, 0, (uint)bytes, _vertexUpload.AsSpan(0, bytes)) != Error.Ok)
            throw new InvalidOperationException("Structural lamp geometry upload failed.");
        _vertexCount = totalVertices;
        GeometryUploads++;
    }

    private void EnsureVertexScratch(int minBytes)
    {
        if (_vertexUpload.Length >= minBytes) return;
        int next = Math.Max(4096, _vertexUpload.Length);
        while (next < minBytes) next = checked(next * 2);
        Array.Resize(ref _vertexUpload, next);
    }

    private void UploadParameters(PhysicalWorldSnapshot snapshot, ReadOnlySpan<PhysicalLampProjection> projections, int cells, bool bypass)
    {
        var b = snapshot.Bounds;
        int lampCount = projections.Length;
        int totalCells = checked(cells * lampCount);
        int bytes = checked(ParameterHeaderBytes + totalCells * sizeof(uint));
        EnsureBuffer(ref _parameters, ref _parameterCapacity, bytes);
        if (_parameterUpload.Length < bytes) _parameterUpload = new byte[_parameterCapacity];
        Span<N4> header = MemoryMarshal.Cast<byte, N4>(_parameterUpload.AsSpan(0, ParameterHeaderBytes));
        ref readonly var p0 = ref projections[0];
        header[0] = new(lampCount, _maxResolution, b.Width, b.Height);
        header[1] = new(b.X - p0.Origin.X, b.Y - p0.Origin.Y, b.Right - p0.Origin.X, b.Bottom - p0.Origin.Y);
        header[2] = new(p0.Origin.X, p0.Origin.Y, bypass ? 0 : 1, MaxLamps);
        for (int s = 0; s < MaxLamps; s++)
        {
            header[3 + s] = default;
            header[3 + MaxLamps + s] = default;
            header[3 + MaxLamps * 2 + s] = new(-1, 0, _maxResolution, 0);
        }
        for (int i = 0; i < lampCount; i++)
        {
            int s = _slotMap[i];
            ref readonly var p = ref projections[i];
            header[3 + s] = new(p.Lamp.Position.X - p.Origin.X, p.Lamp.Position.Y - p.Origin.Y, p.Lamp.Position.Z, p.Lamp.Radius);
            header[3 + MaxLamps + s] = new(p.Near, p.Far, p.Tangent, p.Bias);
            header[3 + MaxLamps * 2 + s] = new(p.OfferIndex, i * cells, p.FaceResolution, 0);
        }
        MemoryMarshal.AsBytes(_knownScratch.AsSpan(0, totalCells)).CopyTo(_parameterUpload.AsSpan(ParameterHeaderBytes));
        if (_rd.BufferUpdate(_parameters, 0, (uint)bytes, _parameterUpload.AsSpan(0, bytes)) != Error.Ok)
            throw new InvalidOperationException("Structural lamp parameter upload failed.");
        _lastBypass = bypass;
    }

    private void EnsureBuffer(ref Rid buffer, ref uint capacity, int bytes)
    {
        if (buffer.IsValid && capacity >= bytes) return;
        FreeSet();
        Free(ref buffer);
        uint next = Math.Max(4096u, capacity);
        while (next < bytes) next = checked(next * 2);
        buffer = _rd.StorageBufferCreate(next, ReadOnlySpan<byte>.Empty, (RD.StorageBufferUsage)0, (RD.BufferCreationBits)0);
        Require(buffer, "buffer");
        capacity = next;
    }

    private void EnsureSet()
    {
        if (_set.IsValid && _rd.UniformSetIsValid(_set)) return;
        using var vertices = new RDUniform { UniformType = RD.UniformType.StorageBuffer, Binding = 0 };
        vertices.AddId(_vertices);
        _set = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform> { vertices }, _shader, 0);
        Require(_set, "set");
    }

    private void DrawDepth(ReadOnlySpan<PhysicalLampProjection> projections, bool allDirty)
    {
        _rd.CaptureTimestamp("speed.structural-lamp.begin");
        RD.DrawFlags flags = allDirty ? RD.DrawFlags.ClearDepth : (RD.DrawFlags)0;
        long list = _rd.DrawListBegin(_framebuffer, flags, null, 1.0f);
        if (list == RD.InvalidId) throw new InvalidOperationException("Structural lamp draw list failed.");
        try
        {
            float atlasW = 6f * _maxResolution;
            float atlasH = MaxLamps * _maxResolution;
            if (!allDirty)
            {
                _rd.DrawListBindRenderPipeline(list, _clearPipeline);
                for (int i = 0; i < projections.Length; i++)
                {
                    if (!_slotDirty[i]) continue;
                    int s = _slotMap[i];
                    int slotRes = projections[i].FaceResolution;
                    var rect = new Rect2(0, s * _maxResolution, 6 * slotRes, slotRes);
                    _rd.DrawListEnableScissor(list, rect);
                    _rd.DrawListDraw(list, false, 1, 3);
                }
            }

            if (_vertexCount > 0)
            {
                _rd.DrawListBindRenderPipeline(list, _pipeline);
                _rd.DrawListBindUniformSet(list, _set, 0);
                Span<N4> push = MemoryMarshal.Cast<byte, N4>(_pushScratch.AsSpan());
                for (int i = 0; i < projections.Length; i++)
                {
                    if (!_slotDirty[i]) continue;
                    int s = _slotMap[i];
                    ref readonly var p = ref projections[i];
                    int slotRes = p.FaceResolution;
                    float scaleX = slotRes / atlasW;
                    float scaleY = slotRes / atlasH;
                    float offsetY = (s * _maxResolution * 2f + slotRes) / atlasH - 1f;
                    push[0] = new N4(p.Lamp.Position.X, p.Lamp.Position.Y, p.Lamp.Position.Z, p.Near);
                    for (int face = 0; face < 6; face++)
                    {
                        var slice = _faceSlices[i * 6 + face];
                        if (slice.VertexCount <= 0) continue;
                        var rect = new Rect2(face * slotRes, s * _maxResolution, slotRes, slotRes);
                        _rd.DrawListEnableScissor(list, rect);
                        float offsetX = (face * slotRes * 2f + slotRes) / atlasW - 1f;
                        push[1] = new N4(p.Far, p.Tangent, face, slice.FirstVertex);
                        push[2] = new N4(scaleX, scaleY, offsetX, offsetY);
                        _rd.DrawListSetPushConstant(list, _pushScratch, 48);
                        _rd.DrawListDraw(list, false, 1, (uint)slice.VertexCount);
                    }
                }
            }
            _rd.DrawListDisableScissor(list);
        }
        finally { _rd.DrawListEnd(); }
        _rd.CaptureTimestamp("speed.structural-lamp.end");
        DepthDraws++;
    }

    private static void Require(Rid rid, string name) { if (!rid.IsValid) throw new InvalidOperationException("Could not create structural lamp " + name + "."); }
    private void Free(ref Rid rid) { if (rid.IsValid) _rd.FreeRid(rid); rid = default; }
    private void FreeSet() { if (_set.IsValid && _rd.UniformSetIsValid(_set)) _rd.FreeRid(_set); _set = default; }
    public void Dispose()
    {
        Ready = false; SnapshotKey = default;
        if (_rd != null)
        {
            FreeSet();
            Free(ref _pipeline); Free(ref _clearPipeline);
            Free(ref _framebuffer); Free(ref _depth);
            Free(ref _vertices); Free(ref _parameters);
            Free(ref _shader); Free(ref _clearShader);
        }
        _rd = null; _maxResolution = _vertexCount = _coveredLampCount = 0;
        _vertexCapacity = _parameterCapacity = 0;
        _lastSnapshot = _covered = null;
        Array.Clear(_slots, 0, _slots.Length);
        KnownReceiverCellCount = 0;
        _knownScratch = Array.Empty<uint>();
        _vertexUpload = _parameterUpload = Array.Empty<byte>();
    }

    private const string BasisGlsl = """
        const vec3 forward_axes[6]=vec3[6](vec3(1,0,0),vec3(-1,0,0),vec3(0,1,0),vec3(0,-1,0),vec3(0,0,1),vec3(0,0,-1));
        const vec3 right_axes[6]=vec3[6](vec3(0,-1,0),vec3(0,1,0),vec3(1,0,0),vec3(-1,0,0),vec3(1,0,0),vec3(1,0,0));
        const vec3 up_axes[6]=vec3[6](vec3(0,0,1),vec3(0,0,1),vec3(0,0,1),vec3(0,0,1),vec3(0,-1,0),vec3(0,1,0));
        """;
    internal const string ParameterGlsl = """
        layout(set=0,binding=1,std430) readonly buffer Parameters {
            vec4 meta; vec4 bounds; vec4 origin;
            vec4 slot_lamp[6]; vec4 slot_info[6]; vec4 slot_offer[6];
            uint known[];
        } physical_lamp;
        """;
    private const string VertexGlsl = "#version 450\n" + BasisGlsl + "\n" + """
        layout(set=0,binding=0,std430) readonly buffer Vertices { vec4 vertices[]; };
        layout(push_constant,std430) uniform Push {
            vec4 lamp_near;
            vec4 far_tan_face_base;
            vec4 atlas_scale_offset;
        } pc;
        void main() {
            int face=int(pc.far_tan_face_base.z+0.5);
            int base=int(pc.far_tan_face_base.w+0.5);
            vec3 p=vertices[gl_VertexIndex+base].xyz-pc.lamp_near.xyz;
            p.z*=0.12856487;
            float major=dot(forward_axes[face],p),near_z=pc.lamp_near.w,far_z=pc.far_tan_face_base.x;
            vec2 clip=vec2(dot(right_axes[face],p),dot(up_axes[face],p))/pc.far_tan_face_base.y;
            gl_Position=vec4(clip*pc.atlas_scale_offset.xy+major*pc.atlas_scale_offset.zw,
                far_z/(far_z-near_z)*major-near_z*far_z/(far_z-near_z),major);
        }
        """;
    private const string ClearVertexGlsl = """
        #version 450
        const vec2 tri[3]=vec2[3](vec2(-1.0,-1.0),vec2(3.0,-1.0),vec2(-1.0,3.0));
        void main() { gl_Position=vec4(tri[gl_VertexIndex],1.0,1.0); }
        """;
    private const string FragmentGlsl = "#version 450\nvoid main() {}\n";

    // Multi-lamp 3D structural sampling with hardware depth and per-slot atlas resolution.
    // -1 unknown, 0 complete clear segment, 1 qualified opaque hit.
    internal const string SamplingGlsl = """
        int structural_lamp_status(vec3 position,int packed,int offer) {
            if((packed&256)==0 || physical_lamp.origin.z<0.5 || any(isnan(position)) || any(isinf(position))) return -1;
            int slot=-1;
            for(int s=0;s<6;s++) {
                if(int(physical_lamp.slot_offer[s].x+0.5)==offer) { slot=s; break; }
            }
            if(slot<0) return -1;
            if(any(lessThan(position.xy,physical_lamp.bounds.xy)) || any(greaterThanEqual(position.xy,physical_lamp.bounds.zw))) return -1;
            vec3 p=position-physical_lamp.slot_lamp[slot].xyz; p.z*=0.12856487;
            vec3 a=abs(p);
            int face=a.x>=a.y && a.x>=a.z ? (p.x>=0.0 ? 0:1) : a.y>=a.z ? (p.y>=0.0 ? 2:3) : (p.z>=0.0 ? 4:5);
            float major=max(a.x,max(a.y,a.z));
            float near_z=physical_lamp.slot_info[slot].x, far_z=physical_lamp.slot_info[slot].y;
            if(major<near_z || major>=far_z) return -1;
            vec2 side=face==0 ? vec2(-p.y,p.z) : face==1 ? vec2(p.y,p.z) : face==2 ? vec2(p.x,p.z)
                : face==3 ? vec2(-p.x,p.z) : face==4 ? vec2(p.x,-p.y) : vec2(p.x,p.y);
            float slotRes=physical_lamp.slot_offer[slot].z;
            float maxRes=physical_lamp.meta.y;
            vec2 uv=side/(major*physical_lamp.slot_info[slot].z)*0.5+0.5;
            float inset=0.5/slotRes;
            vec2 uv_cell=clamp(uv,vec2(inset),vec2(1.0-inset));
            uv=vec2((float(face)+uv_cell.x)*slotRes, float(slot)*maxRes+uv_cell.y*slotRes)
                /vec2(6.0*maxRes, physical_lamp.origin.w*maxRes);
            float blocker=textureLod(structural_lamp_depth,uv,0.0).r;
            float bias=physical_lamp.slot_info[slot].w;
            int kind=packed&15;
            if(kind==1 || kind==5 || kind==6) {
                float grazing=(major*major)/(slotRes*max(abs(p.z),0.25*major));
                bias+=clamp(grazing*1.5,0.0,0.35);
            }
            float m=max(near_z,major-bias);
            float hw_depth=far_z*(m-near_z)/((far_z-near_z)*m);
            if(blocker<hw_depth) return 1;
            ivec2 cell=ivec2(floor(position.xy-physical_lamp.bounds.xy));
            int knownOffset=int(physical_lamp.slot_offer[slot].y+0.5);
            uint known=physical_lamp.known[knownOffset+cell.y*int(physical_lamp.meta.z)+cell.x];
            return known!=0u ? 0 : -1;
        }
        """;
}
