// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Runtime.InteropServices;
using Godot;
using RD = Godot.RenderingDevice;
using N4 = System.Numerics.Vector4;

namespace GUO.Renderer.SpeedMode.PhysicalWorld;

/// <summary>
/// Render-thread-only multi-lamp 3D structural depth atlas (up to 6 nearest lamps).
/// Six perspective faces per lamp occupy a 6 x MaxLamps D32 atlas using pure
/// hardware depth (no gl_FragDepth write, preserving Early-Z / Hi-Z).
/// </summary>
internal sealed class StructuralLampDepthRd : IDisposable
{
    internal const int MaxLamps = 6;
    internal const int ParameterHeaderBytes = 48 + MaxLamps * 48; // 336 bytes
    private RD _rd;
    private Rid _shader, _pipeline, _depth, _framebuffer, _vertices, _parameters, _set;
    private uint _vertexCapacity, _parameterCapacity;
    private int _resolution, _vertexCount, _drawnLampCount;
    private byte[] _vertexUpload = Array.Empty<byte>(), _parameterUpload = Array.Empty<byte>();
    private uint[] _knownScratch = Array.Empty<uint>();
    private PhysicalWorldSnapshot _uploaded, _covered;
    private readonly PhysicalLampProjection[] _drawnProjections = new PhysicalLampProjection[MaxLamps];
    private readonly PhysicalLampProjection[] _coveredProjections = new PhysicalLampProjection[MaxLamps];
    private int _coveredLampCount;
    private bool _hasDraw, _lastBypass;

    internal Rid DepthRid => Ready ? _depth : default;
    internal Rid ParametersRid => Ready ? _parameters : default;
    internal bool Ready { get; private set; }
    internal int KnownReceiverCellCount { get; private set; }
    internal int TriangleCount => _vertexCount / 3;
    internal int GeometryUploads { get; private set; }
    internal int DepthDraws { get; private set; }
    internal PhysicalSnapshotKey SnapshotKey { get; private set; }
    internal PhysicalLampProjection Projection => _drawnLampCount > 0 ? _drawnProjections[0] : default;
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
            int faceResolution = projections[0].FaceResolution;
            EnsureResources(faceResolution);
            bool geometryChanged = !ReferenceEquals(_uploaded, snapshot);
            if (geometryChanged) UploadGeometry(snapshot);

            bool coverageChanged = !ReferenceEquals(_covered, snapshot) || _coveredLampCount != lampCount;
            if (!coverageChanged)
            {
                for (int i = 0; i < lampCount; i++)
                {
                    if (_coveredProjections[i].Lamp != projections[i].Lamp) { coverageChanged = true; break; }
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
            bool projectionsChanged = !_hasDraw || _drawnLampCount != lampCount;
            if (!projectionsChanged)
            {
                for (int i = 0; i < lampCount; i++)
                {
                    if (_drawnProjections[i] != projections[i]) { projectionsChanged = true; break; }
                }
            }
            if (projectionsChanged || geometryChanged || coverageChanged || bypass != _lastBypass)
                UploadParameters(snapshot, projections[..lampCount], cells, bypass);

            EnsureSet();
            if (projectionsChanged || geometryChanged)
            {
                DrawDepth(lampCount);
                for (int i = 0; i < lampCount; i++) _drawnProjections[i] = projections[i];
                _drawnLampCount = lampCount;
                _hasDraw = true;
            }
            SnapshotKey = snapshot.Key;
            Ready = true;
        }
        catch { Dispose(); throw; }
    }

    private void EnsureResources(int resolution)
    {
        if (!_shader.IsValid)
        {
            using var source = new RDShaderSource { Language = RD.ShaderLanguage.Glsl,
                SourceVertex = VertexGlsl, SourceFragment = FragmentGlsl };
            using var code = _rd.ShaderCompileSpirVFromSource(source);
            if (!string.IsNullOrEmpty(code.CompileErrorVertex) || !string.IsNullOrEmpty(code.CompileErrorFragment))
                throw new InvalidOperationException(code.CompileErrorVertex + code.CompileErrorFragment);
            _shader = _rd.ShaderCreateFromSpirV(code, "guo_structural_lamp_depth"); Require(_shader, "shader");
        }
        if (_depth.IsValid && _resolution == resolution) return;
        Free(ref _pipeline); Free(ref _framebuffer); Free(ref _depth); _hasDraw = false;
        var usage = RD.TextureUsageBits.DepthStencilAttachmentBit | RD.TextureUsageBits.SamplingBit | RD.TextureUsageBits.CanCopyFromBit;
        if (!_rd.TextureIsFormatSupportedForUsage(RD.DataFormat.D32Sfloat, usage))
            throw new NotSupportedException("Structural lamps require sampleable D32 depth.");
        using var format = new RDTextureFormat { Width = (uint)(resolution * 6), Height = (uint)(resolution * MaxLamps),
            Depth = 1, ArrayLayers = 1, Mipmaps = 1, TextureType = RD.TextureType.Type2D,
            Samples = RD.TextureSamples.Samples1, Format = RD.DataFormat.D32Sfloat, UsageBits = usage };
        using var view = new RDTextureView();
        _depth = _rd.TextureCreate(format, view); Require(_depth, "atlas");
        _framebuffer = _rd.FramebufferCreate(new Godot.Collections.Array<Rid> { _depth }); Require(_framebuffer, "framebuffer");
        using var raster = new RDPipelineRasterizationState { CullMode = RD.PolygonCullMode.Disabled };
        using var samples = new RDPipelineMultisampleState();
        using var depth = new RDPipelineDepthStencilState { EnableDepthTest = true, EnableDepthWrite = true,
            DepthCompareOperator = RD.CompareOperator.LessOrEqual };
        using var blend = new RDPipelineColorBlendState();
        _pipeline = _rd.RenderPipelineCreate(_shader, _rd.FramebufferGetFormat(_framebuffer), RD.InvalidId,
            RD.RenderPrimitive.Triangles, raster, samples, depth, blend); Require(_pipeline, "pipeline");
        if (!_rd.RenderPipelineIsValid(_pipeline)) throw new InvalidOperationException("Structural lamp pipeline is invalid.");
        _resolution = resolution;
    }

    private void UploadGeometry(PhysicalWorldSnapshot snapshot)
    {
        int count = 0;
        foreach (ref readonly PhysicalTriangle triangle in snapshot.Triangles.Span)
            if ((triangle.Material & PhysicalMaterial.BlocksLocalLight) != 0) count += 3;
        int bytes = checked(count * 16);
        EnsureBuffer(ref _vertices, ref _vertexCapacity, Math.Max(16, bytes));
        if (_vertexUpload.Length < bytes) _vertexUpload = new byte[_vertexCapacity];
        Span<N4> vertices = MemoryMarshal.Cast<byte, N4>(_vertexUpload.AsSpan(0, bytes));
        int i = 0;
        foreach (ref readonly PhysicalTriangle triangle in snapshot.Triangles.Span)
        {
            if ((triangle.Material & PhysicalMaterial.BlocksLocalLight) == 0) continue;
            vertices[i++] = new N4(triangle.A, 1); vertices[i++] = new N4(triangle.B, 1); vertices[i++] = new N4(triangle.C, 1);
        }
        if (bytes > 0 && _rd.BufferUpdate(_vertices, 0, (uint)bytes, _vertexUpload.AsSpan(0, bytes)) != Error.Ok)
            throw new InvalidOperationException("Structural lamp geometry upload failed.");
        _vertexCount = count; _uploaded = snapshot; GeometryUploads++;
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
        header[0] = new(lampCount, p0.FaceResolution, b.Width, b.Height);
        header[1] = new(b.X - p0.Origin.X, b.Y - p0.Origin.Y, b.Right - p0.Origin.X, b.Bottom - p0.Origin.Y);
        header[2] = new(p0.Origin.X, p0.Origin.Y, bypass ? 0 : 1, MaxLamps);
        for (int s = 0; s < MaxLamps; s++)
        {
            if (s < lampCount)
            {
                ref readonly var p = ref projections[s];
                header[3 + s] = new(p.Lamp.Position.X - p.Origin.X, p.Lamp.Position.Y - p.Origin.Y, p.Lamp.Position.Z, p.Lamp.Radius);
                header[3 + MaxLamps + s] = new(p.Near, p.Far, p.Tangent, p.Bias);
                header[3 + MaxLamps * 2 + s] = new(p.OfferIndex, s * cells, 0, 0);
            }
            else
            {
                header[3 + s] = default;
                header[3 + MaxLamps + s] = default;
                header[3 + MaxLamps * 2 + s] = new(-1, 0, 0, 0);
            }
        }
        MemoryMarshal.AsBytes(_knownScratch.AsSpan(0, totalCells)).CopyTo(_parameterUpload.AsSpan(ParameterHeaderBytes));
        if (_rd.BufferUpdate(_parameters, 0, (uint)bytes, _parameterUpload.AsSpan(0, bytes)) != Error.Ok)
            throw new InvalidOperationException("Structural lamp parameter upload failed.");
        _lastBypass = bypass;
    }

    private void EnsureBuffer(ref Rid buffer, ref uint capacity, int bytes)
    {
        if (buffer.IsValid && capacity >= bytes) return;
        FreeSet(); Free(ref buffer);
        uint next = Math.Max(4096u, capacity);
        while (next < bytes) next = checked(next * 2);
        buffer = _rd.StorageBufferCreate(next, ReadOnlySpan<byte>.Empty, (RD.StorageBufferUsage)0, (RD.BufferCreationBits)0);
        Require(buffer, "buffer"); capacity = next;
    }

    private void EnsureSet()
    {
        if (_set.IsValid && _rd.UniformSetIsValid(_set)) return;
        using var vertices = new RDUniform { UniformType = RD.UniformType.StorageBuffer, Binding = 0 };
        using var parameters = new RDUniform { UniformType = RD.UniformType.StorageBuffer, Binding = 1 };
        vertices.AddId(_vertices); parameters.AddId(_parameters);
        _set = _rd.UniformSetCreate(new Godot.Collections.Array<RDUniform> { vertices, parameters }, _shader, 0);
        Require(_set, "set");
    }

    private void DrawDepth(int lampCount)
    {
        _rd.CaptureTimestamp("speed.structural-lamp.begin");
        long list = _rd.DrawListBegin(_framebuffer, RD.DrawFlags.ClearDepth, null, 1.0f);
        if (list == RD.InvalidId) throw new InvalidOperationException("Structural lamp draw list failed.");
        try
        {
            if (_vertexCount > 0)
            {
                _rd.DrawListBindRenderPipeline(list, _pipeline); _rd.DrawListBindUniformSet(list, _set, 0);
                _rd.DrawListDraw(list, false, (uint)(lampCount * 6), (uint)_vertexCount);
            }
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
            FreeSet(); Free(ref _pipeline); Free(ref _framebuffer); Free(ref _depth);
            Free(ref _vertices); Free(ref _parameters); Free(ref _shader);
        }
        _rd = null; _resolution = _vertexCount = _drawnLampCount = _coveredLampCount = 0;
        _vertexCapacity = _parameterCapacity = 0;
        _uploaded = _covered = null; _hasDraw = false; KnownReceiverCellCount = 0;
        _knownScratch = Array.Empty<uint>(); _vertexUpload = _parameterUpload = Array.Empty<byte>();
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
    private const string VertexGlsl = "#version 450\n" + BasisGlsl + "\n" + ParameterGlsl + "\n" + """
        layout(set=0,binding=0,std430) readonly buffer Vertices { vec4 vertices[]; };
        layout(location=0) flat out int face;
        layout(location=1) flat out int slot;
        void main() {
            face=gl_InstanceIndex%6;
            slot=gl_InstanceIndex/6;
            vec3 p=vertices[gl_VertexIndex].xyz;
            p.xy-=physical_lamp.origin.xy;
            p-=physical_lamp.slot_lamp[slot].xyz; p.z*=0.12856487;
            float major=dot(forward_axes[face],p),near_z=physical_lamp.slot_info[slot].x,far_z=physical_lamp.slot_info[slot].y;
            vec2 clip=vec2(dot(right_axes[face],p),dot(up_axes[face],p))/physical_lamp.slot_info[slot].z;
            vec2 offset=(vec2(face,slot)*2.0+1.0)/vec2(6.0,physical_lamp.origin.w)-1.0;
            gl_Position=vec4(clip/vec2(6.0,physical_lamp.origin.w)+major*offset,
                far_z/(far_z-near_z)*major-near_z*far_z/(far_z-near_z),major);
        }
        """;
    private const string FragmentGlsl = "#version 450\n" + ParameterGlsl + "\n" + """
        layout(location=0) flat in int face;
        layout(location=1) flat in int slot;
        void main() {
            // Hardware depth + Early-Z: no gl_FragDepth write; clip only to this (face, slot) cell.
            vec2 low=vec2(face,slot)*physical_lamp.meta.y;
            if(any(lessThan(gl_FragCoord.xy,low)) || any(greaterThanEqual(gl_FragCoord.xy,low+physical_lamp.meta.y))) discard;
        }
        """;

    // Multi-lamp 3D structural sampling with hardware depth.
    // -1 unknown, 0 complete clear segment, 1 qualified opaque hit.
    internal const string SamplingGlsl = """
        int structural_lamp_status(vec3 position,int packed,int offer) {
            if((packed&256)==0 || physical_lamp.origin.z<0.5 || any(isnan(position)) || any(isinf(position))) return -1;
            int count=min(int(physical_lamp.meta.x+0.5),6);
            int slot=-1;
            for(int s=0;s<count;s++) {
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
            vec2 uv=side/(major*physical_lamp.slot_info[slot].z)*0.5+0.5;
            float inset=0.5/physical_lamp.meta.y;
            uv=(vec2(face,slot)+clamp(uv,vec2(inset),vec2(1.0-inset)))/vec2(6.0,physical_lamp.origin.w);
            float blocker=textureLod(structural_lamp_depth,uv,0.0).r;
            float bias=physical_lamp.slot_info[slot].w;
            int kind=packed&15;
            if(kind==1 || kind==5 || kind==6) {
                float grazing=(major*major)/(physical_lamp.meta.y*max(abs(p.z),0.25*major));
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
