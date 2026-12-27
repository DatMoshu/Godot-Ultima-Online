// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector4 = System.Numerics.Vector4;
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;
    internal sealed partial class CpuSkinnedMesh
    {
        public string Name;
        public Vector3[] Positions;
        public Vector3[] Normals;
        public float[] Ao;              // 1 = unoccluded
        public byte[] Region;           // palette region per vertex
        public Vector3[] BaseColor;     // per vertex, for meshes without palettes
        public Vector3[] Albedo;        // per vertex surface colour (_ALBEDO, v9+ items), or null
        public CpuSurfaceDetail SurfaceDetail; // explicitly opted-in UV texture; absent on legacy assets
        public CpuBaseColorTexture BaseColorTexture;
        internal BodySkinDetail SkinDetail;
        internal SeatedClothGeometry SeatedCloth;
        internal float SkirtSideRelease;
        internal Vector2[] CloakRunPitch;
        internal CloakTrailDepth CloakTrailDepth;
        internal bool CloakBakedMotion;
        internal float[] PaintedLight;
        public Vector3[] Color;         // per vertex display colour of an unlit mesh (_COLOR), or null
        public Dictionary<string, Vector3[]> Colors; // every _COLOR* attribute (family variants), or null
        public bool Unlit;
        // Opt-in for rigs with a nonuniform ancestor normalization (Animals V3).
        public bool InverseTransposeNormals;
        private Matrix4x4[] _normalSkin;
        public ushort[] Joints;         // Influences per vertex
        public float[] Weights;
        public int Influences;
        public int[] Indices;
        public string[] JointNames;
        public int[] JointNodes;        // in the owning file's skeleton
        public Matrix4x4[] InverseBind;

        public int Node;                // the mesh's node in its file (morph weight channels target it)
        public MorphTarget[] Morphs;    // null if none

        public ShadingParameters Shading = ShadingParameters.Default;
        public Palette[] Palettes;      // by region; null entries fall back to region 0
        // Optional native Blinn finish; profile 0 inherits Shading unchanged.
        private byte[] _finishIds;
        private Vector2[] _finishProfiles; // X = specular strength, Y = exponent

        // How equipment holds out the body while worn: hide it entirely (complete suits with their
        // own skin), or push these body vertices along their normal (metres, negative = inward) so
        // skin can't poke through the garment.
        public bool HidesBody;
        internal bool[] SourceTrimFaces;
        internal Vector3 SourceTrimTint = Vector3.One;
        internal bool OpaqueCoverage;
        internal bool[] Culled;
        public List<(int Start, int Count, float Meters)> BodyInset = new List<(int, int, float)>();
        internal string BodyInsetWearerDigest;
        internal readonly record struct InsetRun(int Start, int Count, float Metres);
        internal sealed record CoveredInset(int SourceLayer, int TargetLayer, string TargetDigest, InsetRun[] Runs)
        {
            internal bool Matches(int sourceLayer, int targetLayer, CpuSkinnedMesh target)
            {
                if (SourceLayer != sourceLayer || TargetLayer != targetLayer ||
                    !string.Equals(TargetDigest, target.InsetGeometryDigest, StringComparison.OrdinalIgnoreCase))
                    return false;
                float limit = targetLayer == 0 ? .008001f : .035001f;
                foreach (var (start, count, metres) in Runs)
                    if (!ValidInsetRun(target.VertexCount, start, count, metres, limit))
                        return false;
                return true;
            }
        }
        internal List<CoveredInset> CoveredInsets;
        internal bool InvalidCoveredInsets;
        internal List<CoveredPoseInset> CoveredPoseInsets;
        internal bool InvalidCoveredPoseInsets;
        internal string SeatedClothPoseDigest;
        internal bool HasSeatedClothOutfitSamples;
        internal static bool ValidInsetRun(int vertexCount, int start, int count, float metres, float limit) =>
            start >= 0 && count > 0 && start <= vertexCount - count && float.IsFinite(metres) && metres < 0f && metres >= -limit;
        private string _insetGeometryDigest;
        internal string InsetGeometryDigest => _insetGeometryDigest ??= ComputeInsetGeometryDigest();

        private string ComputeInsetGeometryDigest()
        {
            byte[] bytes = new byte[8 + Positions.Length * 12 + Indices.Length * 4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, Positions.Length);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), Indices.Length);
            int offset = 8;
            foreach (Vector3 point in Positions)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), point.X);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 4), point.Y);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 8), point.Z);
                offset += 12;
            }
            foreach (int index in Indices)
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), index);
                offset += 4;
            }
            return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }

        // Body triangles this item covers ([start, count] runs, extras "body_cover"): left out while
        // it is worn, as the V17 bake culls them, so skin never shows through the garment.
        public List<(int Start, int Count)> BodyCover = new List<(int, int)>();

        // Equipment below this mesh in the paperdoll stack may be hidden by semantic joint
        // ownership. This is deliberately independent of body_cover: the body has one canonical
        // topology, while pants/skirts/leg armour have asset-specific topology but share the rig.
        public readonly record struct StackCoverBox(float MinX, float MinY, float MinZ, float MaxX, float MaxY, float MaxZ)
        {
            public bool Contains(Vector3 p) =>
                p.X >= MinX && p.X <= MaxX && p.Y >= MinY && p.Y <= MaxY && p.Z >= MinZ && p.Z <= MaxZ;
        }

        public sealed class StackCoverContract
        {
            public int TargetLayer;
            public float MinimumWeight;
            public string[] Joints;
            public int SourceLayer;
            public StackCoverGroup Group;
            public StackCoverMatchMode MatchMode;
            public StackCoverBox[] IdleBoxes;
            public StackCoverBox[] ExcludeIdleBoxes;
        }

        public List<StackCoverContract> StackCover = new List<StackCoverContract>();

        // Sparse per-vertex deltas applied before skinning.
        internal sealed class MorphTarget
        {
            public int[] Vertices;
            public Vector3[] Positions;
            public Vector3[] Normals;   // null: the target doesn't change normals
        }

        /// <summary>
        ///     The same mesh drawn with another of its _COLOR* attributes (a family variant sharing the
        ///     geometry, e.g. a horse coat); this mesh if it has no such attribute.
        /// </summary>
        public CpuSkinnedMesh WithColor(string attribute)
        {
            if (Colors == null || !Colors.TryGetValue(attribute, out Vector3[] color))
            {
                return this;
            }

            var variant = (CpuSkinnedMesh)MemberwiseClone();
            variant.Color = color;
            variant._morphedPositions = null;
            variant._morphedNormals = null;

            return variant;
        }

        internal CpuSkinnedMesh WithBaseColorGain(Vector3 gain, IReadOnlyDictionary<string, Vector3> palette = null)
        {
            if (BaseColorTexture == null)
                return this;

            var variant = (CpuSkinnedMesh)MemberwiseClone();
            variant.BaseColorTexture = BaseColorTexture.WithColorGain(gain, palette);
            return variant;
        }

        private Skeleton _mappedSkeleton;
        private int[] _bodyJointMap;
        internal struct ShadingParameters
        {
            public float LightAzimuth, LightElevation, AmbientFloor, Specular, SpecularExponent;
            public float AoStrength, HemisphericalFill, Gloss, GlossExponent;
            public int GlossRegion;

            // shading.model "gouraud_v16" (humans_v16 render_profile.json, human_v16.light): a fixed
            // screen-space fill light, a floor, and colour = albedo * light^(1 / Gamma), no palettes.
            public bool Gouraud16;
            public float Fill, FillAzimuth, FillElevation, Gamma;
            // Opt-in uohd.native-material.v1 (absent = exact legacy path): metallic reflections are
            // tinted by the albedo hue and dielectric ones are white; both are added after the
            // diffuse term instead of being multiplied by albedo. Diffuse scales the light that the
            // albedo diffusely reflects (metal: dim rough reflection; dielectric: 1).
            public bool Material;
            public float Metallic, MaterialDiffuse, MaterialSpecular, MaterialExponent;

            public static ShadingParameters Default => new ShadingParameters
            {
                LightAzimuth = -30f, LightElevation = 35f, AmbientFloor = 0.14f, Specular = 0f,
                SpecularExponent = 20f, AoStrength = 0.28f, HemisphericalFill = 0.12f, GlossRegion = -1
            };
        }

        internal sealed class Palette
        {
            public float[] Source, Target;  // monotonic luminance -> classic grey
            public Vector3 Chroma;
            public bool Grey;               // no chroma: the part a UO hue recolors

            public float Map(float value)
            {
                if (value <= Source[0])
                {
                    return Target[0];
                }

                if (value >= Source[^1])
                {
                    return Target[^1];
                }

                int i = Array.BinarySearch(Source, value);

                if (i >= 0)
                {
                    return Target[i];
                }

                i = ~i;
                float f = (value - Source[i - 1]) / (Source[i] - Source[i - 1]);

                return Target[i - 1] + (Target[i] - Target[i - 1]) * f;
            }
        }
        internal Vector3[] ShadedRgb;
        internal byte[] ShadedGrey;
        public int VertexCount => Positions.Length;

        // Mesh joint index -> node index in `body`'s skeleton (-1: not in it), cached per skeleton.
        public int[] BodyJointMap(Skeleton body)
        {
            if (!ReferenceEquals(_mappedSkeleton, body))
            {
                _bodyJointMap = new int[JointNames.Length];

                for (int j = 0; j < JointNames.Length; j++)
                {
                    _bodyJointMap[j] = body.Index.TryGetValue(JointNames[j], out int index) ? index : -1;
                }

                _mappedSkeleton = body;
            }

            return _bodyJointMap;
        }

        public static CpuSkinnedMesh FromPrimitive(Node node, MeshPrimitive primitive, Skeleton skeleton)
        {
            var mesh = new CpuSkinnedMesh
            {
                Name = node.Mesh.Name ?? node.Name,
                OpaqueCoverage = primitive.Material == null || primitive.Material.Alpha == AlphaMode.OPAQUE,
                Node = node.LogicalIndex
            };
            mesh.Positions = ReadVector3(primitive, "POSITION");
            mesh.Normals = primitive.GetVertexAccessor("NORMAL") != null ? ReadVector3(primitive, "NORMAL") : null;
            int count = mesh.Positions.Length;

            var indices = primitive.GetIndices();
            if (count == 0 || indices.Count == 0 || indices.Count % 3 != 0)
                throw new ArgumentException("Expected indexed mobile triangles.");
            mesh.Indices = new int[indices.Count];

            for (int i = 0; i < indices.Count; i++)
            {
                mesh.Indices[i] = (int)indices[i];
                if ((uint)mesh.Indices[i] >= count) throw new ArgumentException("Mobile index outside vertex array.");
            }

            mesh.Normals ??= ComputeNormals(mesh.Positions, mesh.Indices);
            mesh.Ao = Scalars(primitive, "_AO", count, 1f);

            if (primitive.GetVertexAccessor("_ALBEDO") != null)
            {
                mesh.Albedo = ReadVector3(primitive, "_ALBEDO");
            }

            foreach (string attribute in primitive.VertexAccessors.Keys)
            {
                if (attribute.StartsWith("_COLOR", StringComparison.Ordinal))
                {
                    mesh.Colors ??= new Dictionary<string, Vector3[]>(StringComparer.Ordinal);
                    mesh.Colors[attribute] = ReadVector3(primitive, attribute);
                }
            }

            mesh.Color = mesh.Colors?.GetValueOrDefault("_COLOR");
            float[] region = Scalars(primitive, "_REGION", count, 0f);
            mesh.Region = new byte[count];

            for (int i = 0; i < count; i++)
            {
                mesh.Region[i] = (byte)Math.Clamp((int)MathF.Round(region[i]), 0, 255);
            }

            if (node.Skin != null)
            {
                Skin skin = node.Skin;
                mesh.JointNames = new string[skin.JointsCount];
                mesh.JointNodes = new int[skin.JointsCount];
                mesh.InverseBind = new Matrix4x4[skin.JointsCount];

                for (int j = 0; j < skin.JointsCount; j++)
                {
                    var (joint, inverseBind) = skin.GetJoint(j);
                    mesh.JointNames[j] = joint.Name ?? $"node_{joint.LogicalIndex}";
                    mesh.JointNodes[j] = joint.LogicalIndex;
                    mesh.InverseBind[j] = inverseBind;
                }

                bool second = primitive.GetVertexAccessor("JOINTS_1") != null && primitive.GetVertexAccessor("WEIGHTS_1") != null;
                mesh.Influences = second ? 8 : 4;
                mesh.Joints = new ushort[count * mesh.Influences];
                mesh.Weights = new float[count * mesh.Influences];
                ReadInfluences(primitive, "JOINTS_0", "WEIGHTS_0", mesh, 0);

                if (second)
                {
                    ReadInfluences(primitive, "JOINTS_1", "WEIGHTS_1", mesh, 4);
                }
            }
            else
            {
                // Rigid: carried by its parent node (matched by name to the body's joint when
                // worn), or by itself. Vertices are moved into the file's rest space here.
                int attach = node.VisualParent?.LogicalIndex ?? node.LogicalIndex;
                Matrix4x4 toRest = skeleton.RestGlobal[node.LogicalIndex];

                for (int i = 0; i < count; i++)
                {
                    mesh.Positions[i] = Vector3.Transform(mesh.Positions[i], toRest);
                    mesh.Normals[i] = Vector3.Normalize(Vector3.TransformNormal(mesh.Normals[i], toRest));
                }

                Matrix4x4.Invert(skeleton.RestGlobal[attach], out Matrix4x4 inverse);
                mesh.JointNames = new[] { skeleton.Names[attach] };
                mesh.JointNodes = new[] { attach };
                mesh.InverseBind = new[] { inverse };
                mesh.Influences = 4;
                mesh.Joints = new ushort[count * 4];
                mesh.Weights = new float[count * 4];

                for (int i = 0; i < count; i++)
                {
                    mesh.Weights[i * 4] = 1f;
                }
            }

            ReadMorphs(primitive, mesh);
            ReadExtras(node.Mesh.Extras?["uohd"], mesh);
            ReadFinish(primitive, node.Mesh.Extras?["uohd"]?["finish_v1"], mesh, count);
            ReadMaterial(node.Mesh.Extras?["uohd"]?["material_v1"], mesh);
            if (node.Mesh.Extras?["uohd"]?["shading"]?["base_color_texture"]?.GetValue<bool>() == true)
            {
                if (!mesh.Shading.Gouraud16 || mesh.Unlit || mesh.Shading.Material ||
                    node.Mesh.Extras?["uohd"]?["surface_detail_v1"] != null)
                    throw new ArgumentException("base_color_texture requires lit Gouraud16 without a custom material or surface detail");
                mesh.BaseColorTexture = CpuBaseColorTexture.FromPrimitive(primitive, count,
                    node.Mesh.Extras["uohd"]["palette_regions"]?.AsArray());
            }
            if (node.Mesh.Extras?["uohd"]?["surface_detail_v1"] is JsonNode detail)
            {
                if (!mesh.Shading.Gouraud16 || mesh.Albedo == null || mesh.Unlit)
                    throw new ArgumentException("surface_detail_v1 requires lit gouraud_v16 displayRGB albedo");
                var accessor = primitive.GetVertexAccessor("TEXCOORD_0");
                if (accessor == null || primitive.GetVertexAccessor("_SURFACE_MASK") == null)
                    throw new ArgumentException("surface_detail_v1 requires TEXCOORD_0 and _SURFACE_MASK");
                var sourceUv = accessor.AsVector2Array();
                if (primitive.GetVertexAccessor("_SURFACE_MASK").AsScalarArray().Count != count)
                    throw new ArgumentException("surface_detail_v1 material mask count must match vertices");
                var uv = new Vector2[sourceUv.Count];
                for (int i = 0; i < uv.Length; i++) uv[i] = sourceUv[i];
                mesh.SurfaceDetail = new CpuSurfaceDetail(detail, uv, Scalars(primitive, "_SURFACE_MASK", count, 0), count);
            }

            if (mesh.BaseColorTexture == null && mesh.Palettes == null && !mesh.Unlit &&
                !(mesh.Shading.Gouraud16 && mesh.Albedo != null))
            {
                Vector4 factor = primitive.Material?.FindChannel("BaseColor")?.Color ?? Vector4.One;
                var colors = primitive.GetVertexAccessor("COLOR_0")?.AsColorArray();
                mesh.BaseColor = new Vector3[count];

                for (int i = 0; i < count; i++)
                {
                    Vector4 c = colors != null ? colors[i] * factor : factor;
                    mesh.BaseColor[i] = new Vector3(c.X, c.Y, c.Z);
                }
            }

            for (int i = 0; i < mesh.Joints.Length; ++i)
                if (mesh.Weights[i] > 0 && mesh.Joints[i] >= mesh.JointNames.Length)
                    throw new ArgumentException("Mobile joint outside skin.");
            return mesh;
        }

        private static Vector3[] ReadVector3(MeshPrimitive primitive, string attribute)
        {
            var values = primitive.GetVertexAccessor(attribute).AsVector3Array();
            var result = new Vector3[values.Count];
            values.CopyTo(result, 0);

            return result;
        }

        private static float[] Scalars(MeshPrimitive primitive, string attribute, int count, float fallback)
        {
            var result = new float[count];
            var accessor = primitive.GetVertexAccessor(attribute);

            if (accessor == null)
            {
                Array.Fill(result, fallback);

                return result;
            }

            accessor.AsScalarArray().CopyTo(result, 0);

            return result;
        }

        private static void ReadInfluences(MeshPrimitive primitive, string joints, string weights, CpuSkinnedMesh mesh, int offset)
        {
            var j = primitive.GetVertexAccessor(joints).AsVector4Array();
            var w = primitive.GetVertexAccessor(weights).AsVector4Array();
            int stride = mesh.Influences;

            for (int i = 0; i < j.Count; i++)
            {
                Vector4 jj = j[i], ww = w[i];
                int b = i * stride + offset;
                mesh.Joints[b] = (ushort)jj.X;
                mesh.Joints[b + 1] = (ushort)jj.Y;
                mesh.Joints[b + 2] = (ushort)jj.Z;
                mesh.Joints[b + 3] = (ushort)jj.W;
                mesh.Weights[b] = ww.X;
                mesh.Weights[b + 1] = ww.Y;
                mesh.Weights[b + 2] = ww.Z;
                mesh.Weights[b + 3] = ww.W;
            }
        }

        private static void ReadMorphs(MeshPrimitive primitive, CpuSkinnedMesh mesh)
        {
            int count = primitive.MorphTargetsCount;

            if (count == 0)
            {
                return;
            }

            mesh.Morphs = new MorphTarget[count];

            for (int t = 0; t < count; t++)
            {
                var accessors = primitive.GetMorphTargetAccessors(t);
                var positions = accessors.TryGetValue("POSITION", out var p) ? p.AsVector3Array() : null;
                var normals = accessors.TryGetValue("NORMAL", out var n) ? n.AsVector3Array() : null;
                var vertices = new List<int>();

                for (int i = 0; positions != null && i < positions.Count; i++)
                {
                    if (positions[i] != Vector3.Zero || (normals != null && normals[i] != Vector3.Zero))
                    {
                        vertices.Add(i);
                    }
                }

                var target = new MorphTarget
                {
                    Vertices = vertices.ToArray(),
                    Positions = new Vector3[vertices.Count],
                    Normals = normals != null ? new Vector3[vertices.Count] : null
                };

                for (int k = 0; k < vertices.Count; k++)
                {
                    target.Positions[k] = positions[vertices[k]];

                    if (normals != null)
                    {
                        target.Normals[k] = normals[vertices[k]];
                    }
                }

                mesh.Morphs[t] = target;
            }
        }

        private static Vector3[] ComputeNormals(Vector3[] positions, int[] indices)
        {
            var normals = new Vector3[positions.Length];

            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = positions[indices[i]], b = positions[indices[i + 1]], c = positions[indices[i + 2]];
                Vector3 n = Vector3.Cross(b - a, c - a);
                normals[indices[i]] += n;
                normals[indices[i + 1]] += n;
                normals[indices[i + 2]] += n;
            }

            for (int i = 0; i < normals.Length; i++)
            {
                normals[i] = normals[i] == Vector3.Zero ? Vector3.UnitY : Vector3.Normalize(normals[i]);
            }

            return normals;
        }

        // An absent attribute and table take the exact legacy shading path. An opt-in
        // requires both, with finite integer vertex IDs and a bounded explicit table.
        private static void ReadFinish(MeshPrimitive primitive, JsonNode finish, CpuSkinnedMesh mesh, int count)
        {
            var accessor = primitive.GetVertexAccessor("_UOHD_FINISH");
            if (accessor == null && finish == null)
                return;
            if (accessor == null || finish is not JsonObject table
                || table["schema"]?.GetValue<string>() != "uohd.native-part-finish.v1"
                || table["profiles"] is not JsonArray profiles
                || profiles.Count < 2 || profiles.Count > 16)
                throw new ArgumentException("invalid native finish attribute/table");
            var raw = accessor.AsScalarArray();
            if (raw.Count != count)
                throw new ArgumentException("native finish vertex count mismatch");
            if (profiles[0] is not JsonObject inherited || inherited.Count != 2
                || inherited["id"]?.GetValue<int>() != 0
                || inherited["inherit"]?.GetValue<bool>() != true)
                throw new ArgumentException("native finish profile 0 must inherit shading");
            var values = new Vector2[profiles.Count];
            for (int p = 1; p < profiles.Count; p++)
            {
                if (profiles[p] is not JsonObject profile || profile.Count != 3
                    || profile["id"]?.GetValue<int>() != p
                    || profile["specular"] == null || profile["exponent"] == null)
                    throw new ArgumentException("invalid native finish profile");
                float strength = (float)profile["specular"].GetValue<double>();
                float exponent = (float)profile["exponent"].GetValue<double>();
                if (!float.IsFinite(strength) || !float.IsFinite(exponent)
                    || strength < 0f || strength > 2f || exponent < 1f || exponent > 256f)
                    throw new ArgumentException("native finish profile out of range");
                values[p] = new Vector2(strength, exponent);
            }
            var ids = new byte[count];
            for (int i = 0; i < count; i++)
            {
                float id = raw[i];
                if (!float.IsFinite(id) || id < 0f || id >= profiles.Count || id != MathF.Truncate(id))
                    throw new ArgumentException("invalid native finish vertex ID");
                ids[i] = (byte)id;
            }
            if (!mesh.Shading.Gouraud16 || mesh.Albedo == null || mesh.Unlit)
                throw new ArgumentException("native finish requires lit Gouraud16 albedo");
            mesh._finishIds = ids;
            mesh._finishProfiles = values;
        }

        // uohd.native-material.v1: {schema, metallic 0..1, diffuse 0..1, specular 0..4, exponent 1..256}.
        // Absent keeps the legacy scalar Blinn. It replaces, never combines with, finish_v1.
        private static void ReadMaterial(JsonNode material, CpuSkinnedMesh mesh)
        {
            if (material == null)
                return;
            if (material is not JsonObject m || m.Count != 5
                || m["schema"]?.GetValue<string>() != "uohd.native-material.v1"
                || m["metallic"] == null || m["diffuse"] == null || m["specular"] == null || m["exponent"] == null)
                throw new ArgumentException("invalid native material");
            float metallic = (float)m["metallic"].GetValue<double>();
            float diffuse = (float)m["diffuse"].GetValue<double>();
            float specular = (float)m["specular"].GetValue<double>();
            float exponent = (float)m["exponent"].GetValue<double>();
            if (!float.IsFinite(metallic) || metallic < 0f || metallic > 1f
                || !float.IsFinite(diffuse) || diffuse < 0f || diffuse > 1f
                || !float.IsFinite(specular) || specular < 0f || specular > 4f
                || !float.IsFinite(exponent) || exponent < 1f || exponent > 256f)
                throw new ArgumentException("native material out of range");
            if (!mesh.Shading.Gouraud16 || mesh.Albedo == null || mesh.Unlit || mesh._finishIds != null)
                throw new ArgumentException("native material requires lit Gouraud16 albedo without finish_v1");
            mesh.Shading.Material = true;
            mesh.Shading.Metallic = metallic;
            mesh.Shading.MaterialDiffuse = diffuse;
            mesh.Shading.MaterialSpecular = specular;
            mesh.Shading.MaterialExponent = exponent;
        }

        private static void ReadExtras(JsonNode uohd, CpuSkinnedMesh mesh)
        {
            if (uohd == null)
            {
                return;
            }
            mesh.SeatedCloth = SeatedClothGeometry.Parse(uohd["seated_geometry_v1"], mesh.VertexCount);
            mesh.CloakRunPitch = CloakBillow.ReadPitchTrack(uohd["cloak_run_pitch_v1"]);
            mesh.CloakTrailDepth = CloakBillow.ReadDepthProfile(uohd["cloak_trail_depth_v1"]);
            mesh.CloakBakedMotion = uohd["cloak_baked_motion_v1"]?.GetValue<bool>() == true;
            mesh.SkirtSideRelease = Math.Clamp(uohd["skirt_side_release_v1"]?.GetValue<float>() ?? 0, 0, 1);
            if (uohd["shading"] is JsonObject s)
            {
                mesh.InverseTransposeNormals = s["normal_transform"]?.GetValue<string>() == "inverse_transpose";
                mesh.Unlit = s["unlit"]?.GetValue<bool>() == true;

                float F(string key, float fallback) => s[key] != null ? (float)s[key].GetValue<double>() : fallback;

                mesh.Shading = new ShadingParameters
                {
                    LightAzimuth = F("light_azimuth", -30f),
                    LightElevation = F("light_elevation", 35f),
                    AmbientFloor = F("ambient_floor", 0.14f),
                    Specular = F("specular", 0f),
                    SpecularExponent = F("specular_exponent", 20f),
                    AoStrength = F("ao_strength", 0.28f),
                    HemisphericalFill = F("hemispherical_fill", 0.12f),
                    Gloss = F("gloss", 0f),
                    GlossExponent = F("gloss_exponent", 14f),
                    GlossRegion = (int)F("gloss_region", -1f),
                    Gouraud16 = s["model"]?.GetValue<string>() == "gouraud_v16",
                    Fill = F("fill", 0f),
                    FillAzimuth = F("fill_azimuth", 55f),
                    FillElevation = F("fill_elevation", 30f),
                    Gamma = F("gamma", 2.2f)
                };
            }

            if (uohd["palettes"] is JsonObject palettes)
            {
                int max = 0;

                foreach (var pair in palettes)
                {
                    max = Math.Max(max, int.Parse(pair.Key));
                }

                mesh.Palettes = new Palette[max + 1];

                foreach (var pair in palettes)
                {
                    JsonArray source = pair.Value["source"].AsArray(), target = pair.Value["target"].AsArray();
                    JsonArray chroma = pair.Value["chroma"]?.AsArray();
                    var palette = new Palette { Source = new float[source.Count], Target = new float[target.Count] };

                    for (int i = 0; i < source.Count; i++)
                    {
                        palette.Source[i] = (float)source[i].GetValue<double>();
                        palette.Target[i] = (float)target[i].GetValue<double>();
                    }

                    if (chroma != null)
                    {
                        palette.Chroma = new Vector3((float)chroma[0].GetValue<double>(), (float)chroma[1].GetValue<double>(), (float)chroma[2].GetValue<double>());
                    }

                    palette.Grey = palette.Chroma.LengthSquared() < 1e-6f;
                    mesh.Palettes[int.Parse(pair.Key)] = palette;
                }
            }

            mesh.HidesBody = uohd["hides_body"]?.GetValue<bool>() == true;

            if (uohd["body_cover"] is JsonArray cover)
            {
                foreach (JsonNode run in cover)
                {
                    mesh.BodyCover.Add((run[0].GetValue<int>(), run[1].GetValue<int>()));
                }
            }

            if (uohd["body_inset"] is JsonArray inset)
            {
                foreach (JsonNode run in inset)
                {
                    mesh.BodyInset.Add((run[0].GetValue<int>(), run[1].GetValue<int>(), (float)run[2].GetValue<double>()));
                }
                if (uohd["body_inset_wearer_sha256"] is JsonValue digest && digest.TryGetValue(out string wearerDigest))
                    mesh.BodyInsetWearerDigest = wearerDigest;
            }

            if (uohd is JsonObject metadata && metadata.TryGetPropertyValue("covered_insets_v1", out JsonNode insetNode))
            {
                if (insetNode is JsonArray coveredInsets)
                {
                    foreach (JsonNode node in coveredInsets)
                        if (ParseCoveredInset(node) is CoveredInset covered)
                            (mesh.CoveredInsets ??= new()).Add(covered);
                        else
                            mesh.InvalidCoveredInsets = true;
                }
                else
                    mesh.InvalidCoveredInsets = true;
            }

            if (uohd is JsonObject poseMetadata && poseMetadata.TryGetPropertyValue("covered_pose_insets_v1", out JsonNode poseInsetNode))
            {
                if (poseInsetNode is JsonArray entries && entries.Count is > 0 and <= 25)
                {
                    foreach (JsonNode entry in entries)
                        if (CoveredPoseInset.Parse(entry) is CoveredPoseInset poseInset)
                            (mesh.CoveredPoseInsets ??= new()).Add(poseInset);
                        else
                            mesh.InvalidCoveredPoseInsets = true;
                }
                else
                    mesh.InvalidCoveredPoseInsets = true;
            }

            if (uohd["seated_geometry_v1"] is JsonObject)
            {
                mesh.SeatedClothPoseDigest = CoveredPoseInset.DigestClothPose((JsonObject)uohd["seated_geometry_v1"]);
                mesh.HasSeatedClothOutfitSamples = uohd["seated_geometry_v1"]["outfit_samples"] is JsonArray { Count: > 0 };
            }
            if (uohd["source_trim_v1"] is JsonObject trim)
            {
                if (trim["schema"]?.GetValue<string>() != "uohd.source-trim.v1" ||
                    trim["faces"] is not JsonArray faces || trim["tint"] is not JsonArray tint || tint.Count != 3)
                    throw new ArgumentException("source_trim_v1 requires schema, triangle face IDs, and RGB tint");
                int triangleCount = mesh.Indices.Length / 3;
                var faceIds = new bool[triangleCount];
                foreach (JsonNode entry in faces)
                {
                    int face = entry?.GetValue<int>() ?? -1;
                    if ((uint)face >= (uint)triangleCount || faceIds[face])
                        throw new ArgumentException("source_trim_v1 face IDs must be unique and within the mesh");
                    faceIds[face] = true;
                }
                mesh.SourceTrimTint = new Vector3(
                    ReadTrimTint(tint[0]), ReadTrimTint(tint[1]), ReadTrimTint(tint[2]));
                mesh.SourceTrimFaces = faceIds;
            }

            // A fitted crown displaces hair above its opening. Hair below the
            // brim (and the beard layer) must survive. Use a separate optional
            // key so older clients can still load the mesh and draw both layers.
            if (uohd["hat_hair_cover_v1"] is JsonNode crown)
            {
                mesh.StackCover.Add(new StackCoverContract
                {
                    SourceLayer = (int)GUO.Game.Data.Layer.Helmet,
                    TargetLayer = (int)GUO.Game.Data.Layer.Hair,
                    Joints = new[] { "Head" },
                    MinimumWeight = 0.5f,
                    MatchMode = StackCoverMatchMode.Centroid,
                    IdleBoxes = ReadStackCoverBoxes(crown, "invalid hat crown boxes")
                });
            }

            if (uohd["stack_cover_v1"] is JsonArray stackCover)
            {
                foreach (JsonNode node in stackCover)
                {
                    if (node is not JsonObject entry || entry["target_layer"] is not JsonValue target ||
                        !target.TryGetValue(out int layer) || layer < 1 || layer > 25 ||
                        entry["joints"] is not JsonArray joints || joints.Count == 0 || joints.Count > 64)
                    {
                        throw new ArgumentException("invalid equipment stack cover contract");
                    }

                    float minimum = entry["minimum_weight"] is JsonValue weight && weight.TryGetValue(out float value)
                        ? value : 0.5f;

                    if (!float.IsFinite(minimum) || minimum <= 0f || minimum > 1f)
                    {
                        throw new ArgumentException("invalid equipment stack cover minimum weight");
                    }

                    var names = new string[joints.Count];
                    for (int i = 0; i < names.Length; i++)
                    {
                        names[i] = joints[i]?.GetValue<string>();
                        if (string.IsNullOrWhiteSpace(names[i]))
                            throw new ArgumentException("invalid equipment stack cover joint");
                    }

                    int sourceLayer = 0;
                    if (entry["source_layer"] is JsonNode srcNode)
                    {
                        if (srcNode is not JsonValue srcVal || !srcVal.TryGetValue(out sourceLayer) || sourceLayer < 1 || sourceLayer > 25)
                            throw new ArgumentException("invalid equipment stack cover source layer");
                    }

                    StackCoverGroup group = StackCoverGroup.None;
                    if (entry["coverage_group"] is JsonNode groupNode)
                    {
                        string groupName = groupNode is JsonValue gv && gv.TryGetValue(out string groupStr) ? groupStr : null;
                        if (!StackCoverGroups.TryParseGroup(groupName, out group))
                            throw new ArgumentException("invalid equipment stack cover group");
                        int expectedSource = StackCoverGroups.SourceLayer(group);
                        if (sourceLayer == 0)
                            sourceLayer = expectedSource;
                        else if (sourceLayer != expectedSource)
                            throw new ArgumentException("equipment stack cover source layer does not match coverage group");
                        if (!StackCoverGroups.ContainsTargetLayer(group, layer))
                            throw new ArgumentException("equipment stack cover target layer is not in coverage group");
                    }
                    else if (sourceLayer == (int)GUO.Game.Data.Layer.Cloak &&
                        entry["idle_boxes"] != null &&
                        StackCoverGroups.ContainsTargetLayer(StackCoverGroup.CloakShoulder, layer))
                    {
                        group = StackCoverGroup.CloakShoulder;
                    }

                    StackCoverBox[] idleBoxes = null;
                    if (entry["idle_boxes"] is JsonNode boxNode)
                    {
                        // Pre-group cloak contracts carried idle boxes for any target layer;
                        // they keep loading and apply by plain stack order.
                        if (!StackCoverGroups.SupportsIdleSpatialMask(group) &&
                            sourceLayer != (int)GUO.Game.Data.Layer.Cloak)
                            throw new ArgumentException("invalid equipment stack cover idle boxes");
                        idleBoxes = ReadStackCoverBoxes(boxNode, "invalid equipment stack cover idle boxes");
                    }
                    else if (entry["coverage_group"] != null && StackCoverGroups.SupportsIdleSpatialMask(group))
                    {
                        // A named shoulder group is tied to the area its outer garment covers;
                        // without that mask it would cull whole joint regions in every facing.
                        throw new ArgumentException("equipment stack cover group requires idle boxes");
                    }

                    StackCoverBox[] excludeIdleBoxes = null;
                    if (entry["exclude_idle_boxes"] is JsonNode excludeNode)
                    {
                        if (idleBoxes == null)
                            throw new ArgumentException("invalid equipment stack cover exclude idle boxes");
                        excludeIdleBoxes = ReadStackCoverBoxes(excludeNode, "invalid equipment stack cover exclude idle boxes");
                    }

                    StackCoverMatchMode matchMode = StackCoverMatchMode.AllVertices;
                    if (entry["match_mode"] is JsonNode modeNode)
                    {
                        string modeName = modeNode is JsonValue mv && mv.TryGetValue(out string ms) ? ms : null;
                        if (!StackCoverGroups.TryParseMatchMode(modeName, out matchMode))
                            throw new ArgumentException("invalid equipment stack cover match mode");
                        if (matchMode == StackCoverMatchMode.Centroid && (group == StackCoverGroup.None || idleBoxes == null))
                            throw new ArgumentException("centroid stack cover match mode requires a spatial coverage group");
                    }

                    mesh.StackCover.Add(new StackCoverContract
                    {
                        TargetLayer = layer,
                        MinimumWeight = minimum,
                        Joints = names,
                        SourceLayer = sourceLayer,
                        Group = group,
                        MatchMode = matchMode,
                        IdleBoxes = idleBoxes,
                        ExcludeIdleBoxes = excludeIdleBoxes
                    });
                }
            }
        }

        private static StackCoverBox[] ReadStackCoverBoxes(JsonNode boxNode, string errorMessage)
        {
            if (boxNode is not JsonArray boxArray || boxArray.Count == 0 || boxArray.Count > 8)
                throw new ArgumentException(errorMessage);

            var boxes = new StackCoverBox[boxArray.Count];
            for (int i = 0; i < boxArray.Count; i++)
            {
                if (boxArray[i] is not JsonArray b || b.Count != 6)
                    throw new ArgumentException("invalid equipment stack cover idle box");
                float minX = (float)b[0].GetValue<double>(), minY = (float)b[1].GetValue<double>(), minZ = (float)b[2].GetValue<double>();
                float maxX = (float)b[3].GetValue<double>(), maxY = (float)b[4].GetValue<double>(), maxZ = (float)b[5].GetValue<double>();
                if (!float.IsFinite(minX) || !float.IsFinite(minY) || !float.IsFinite(minZ) ||
                    !float.IsFinite(maxX) || !float.IsFinite(maxY) || !float.IsFinite(maxZ) ||
                    minX > maxX || minY > maxY || minZ > maxZ)
                    throw new ArgumentException("invalid equipment stack cover idle box bounds");
                boxes[i] = new StackCoverBox(minX, minY, minZ, maxX, maxY, maxZ);
            }
            return boxes;
        }


        private static float ReadTrimTint(JsonNode value)
        {
            float tint = value?.GetValue<float>() ?? float.NaN;
            if (!float.IsFinite(tint) || tint < 0f || tint > 4f)
                throw new ArgumentException("source_trim_v1 tint values must be finite and between 0 and 4");
            return tint;
        }

        private static CoveredInset ParseCoveredInset(JsonNode node)
        {
            if (node is not JsonObject entry ||
                entry["source_layer"] is not JsonValue source || !source.TryGetValue(out int sourceLayer) ||
                entry["target_layer"] is not JsonValue target || !target.TryGetValue(out int targetLayer) ||
                sourceLayer < 1 || sourceLayer > 25 || targetLayer < 0 || targetLayer > 25 || sourceLayer == targetLayer ||
                entry["target_geometry_sha256"] is not JsonValue hash || !hash.TryGetValue(out string digest) ||
                digest?.Length != 64 || entry["runs"] is not JsonArray rows || rows.Count == 0 || rows.Count > 16384)
                return null;

            var runs = new InsetRun[rows.Count];
            for (int i = 0; i < runs.Length; i++)
            {
                if (rows[i] is not JsonArray row || row.Count != 3 ||
                    row[0] is not JsonValue start || !start.TryGetValue(out int first) ||
                    row[1] is not JsonValue length || !length.TryGetValue(out int count) ||
                    row[2] is not JsonValue offset || !offset.TryGetValue(out float metres))
                    return null;
                runs[i] = new InsetRun(first, count, metres);
            }
            return new CoveredInset(sourceLayer, targetLayer, digest, runs);
        }

        // Keep geometry in model space. Only the authored palette lighting needs
        // a view transform. Godot projects, depth-tests and lights the scene.
        internal Vector3[] Posed, PosedNormals;

        internal void Skin(ReadOnlySpan<Matrix4x4> skin, float[] morphWeights, float[] inset,
            Vector3[] points, Vector3[] directions)
        {
            int stride = Influences;
            ReadOnlySpan<Matrix4x4> normalSkin = skin;
            if (InverseTransposeNormals)
            {
                if (_normalSkin == null || _normalSkin.Length != skin.Length)
                {
                    _normalSkin = new Matrix4x4[skin.Length];
                }
                for (int j = 0; j < skin.Length; j++)
                {
                    _normalSkin[j] = AffineNormalMatrix(skin[j]);
                }
                normalSkin = _normalSkin;
            }
            Vector3[] positions = Positions, normals = Normals;

            if ((morphWeights != null && Morphs != null) || inset != null)
            {
                positions = Morphed(morphWeights, inset, out normals);
            }

            for (int i = 0; i < positions.Length; i++)
            {
                SkinVertex(i, stride, positions, normals, skin, normalSkin, out points[i], out Vector3 n);
                directions[i] = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
            }
        }

        private MobileSelfShadow _selfShadow;
        private Vector3[] _cameraPoints;
        internal float[] Gloss;
        internal Vector3 LightHalf;

        internal void Light(Matrix4x4 view, Vector3[] directions, bool folds)
        {
            var positions = Positions;
            ShadingParameters sh = Shading;
            float az = sh.LightAzimuth * MathF.PI / 180f, el = sh.LightElevation * MathF.PI / 180f;
            var light = new Vector3(MathF.Sin(az) * MathF.Cos(el), MathF.Sin(el), MathF.Cos(az) * MathF.Cos(el));
            Vector3 half = Vector3.Normalize(light + Vector3.UnitZ);
            if (BaseColorTexture != null)
            {
                _cameraPoints ??= new Vector3[positions.Length];
                for (int i = 0; i < positions.Length; ++i)
                    _cameraPoints[i] = Vector3.TransformNormal(Posed[i], view);
                (_selfShadow ??= new()).Build(_cameraPoints, positions.Length, Indices, light);
                if (BaseColorTexture.Specular != null)
                {
                    Gloss ??= new float[positions.Length];
                    LightHalf = half;
                }
            }
            float faz = sh.FillAzimuth * MathF.PI / 180f, fel = sh.FillElevation * MathF.PI / 180f;
            _fill = new Vector3(MathF.Sin(faz) * MathF.Cos(fel), MathF.Sin(fel), MathF.Cos(faz) * MathF.Cos(fel));
            if (ShadedRgb == null || ShadedRgb.Length < positions.Length)
            {
                ShadedRgb = new Vector3[positions.Length];
                ShadedGrey = new byte[positions.Length];
            }
            if (SkinDetail?.Painted == true && (PaintedLight == null || PaintedLight.Length < positions.Length))
                PaintedLight = new float[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                Shade(i, Vector3.TransformNormal(directions[i], view), light, half, sh);
            }
            if (folds) ShadeFolds(view, directions, light, half);
        }

        private void SkinVertex(
            int vertex, int stride, Vector3[] positions, Vector3[] normals,
            ReadOnlySpan<Matrix4x4> skin, ReadOnlySpan<Matrix4x4> normalSkin,
            out Vector3 position, out Vector3 normal)
        {
            position = normal = Vector3.Zero;
            int offset = vertex * stride;
            for (int k = 0; k < stride; k++)
            {
                float w = Weights[offset + k];
                if (w <= 0f)
                    continue;

                int joint = Joints[offset + k];
                position += Vector3.Transform(positions[vertex], skin[joint]) * w;
                normal += Vector3.TransformNormal(normals[vertex], normalSkin[joint]) * w;
            }
        }

        // A normal must remain perpendicular to the transformed surface under
        // nonuniform scale/shear. Rigid matrices produce the same direction.
        internal static Matrix4x4 AffineNormalMatrix(Matrix4x4 transform)
        {
            return Matrix4x4.Invert(transform, out Matrix4x4 inverse)
                ? Matrix4x4.Transpose(inverse) : transform;
        }

        private static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

        private Vector3[] _morphedPositions, _morphedNormals;

        // The gouraud_v16 fill light in camera space, for the pose being shaded.
        private Vector3 _fill;

        // Rest positions and normals with the pose's morph targets and holdout inset applied.
        private Vector3[] Morphed(float[] weights, float[] inset, out Vector3[] normals)
        {
            int count = Positions.Length;
            _morphedPositions ??= new Vector3[count];
            _morphedNormals ??= new Vector3[count];
            Array.Copy(Positions, _morphedPositions, count);
            Array.Copy(Normals, _morphedNormals, count);

            if (weights != null && Morphs != null)
            {
                for (int t = 0; t < Math.Min(weights.Length, Morphs.Length); t++)
                {
                    float w = weights[t];

                    if (w == 0f)
                    {
                        continue;
                    }

                    MorphTarget target = Morphs[t];

                    for (int k = 0; k < target.Vertices.Length; k++)
                    {
                        int v = target.Vertices[k];
                        _morphedPositions[v] += target.Positions[k] * w;

                        if (target.Normals != null)
                        {
                            _morphedNormals[v] += target.Normals[k] * w;
                        }
                    }
                }

                for (int i = 0; i < count; i++)
                {
                    float length = _morphedNormals[i].Length();
                    _morphedNormals[i] = length > 1e-8f ? _morphedNormals[i] / length : Vector3.UnitY;
                }
            }

            if (inset != null)
            {
                for (int i = 0; i < Math.Min(count, inset.Length); i++)
                {
                    _morphedPositions[i] += _morphedNormals[i] * inset[i];
                }
            }

            normals = _morphedNormals;

            return _morphedPositions;
        }

        private void Shade(int i, Vector3 normal, Vector3 light, Vector3 half, in ShadingParameters sh)
        {
            float dot = Math.Clamp(Vector3.Dot(normal, light), -1f, 1f);
            Vector3 rgb;
            bool grey;

            if (sh.Gouraud16 && Albedo != null && sh.Material)
            {
                float diffuse = (1f - sh.HemisphericalFill) * MathF.Max(dot, 0f) + sh.HemisphericalFill * (dot * 0.5f + 0.5f);
                float fill = sh.Fill * MathF.Max(Vector3.Dot(normal, _fill), 0f);
                float occlusion = 1f - sh.AoStrength * (1f - Ao[i]);
                float lit = MathF.Max(0.025f, sh.MaterialDiffuse * (sh.AmbientFloor + (1f - sh.AmbientFloor) * (diffuse + fill)) * occlusion);
                float spec = sh.MaterialSpecular * MathF.Pow(MathF.Max(Vector3.Dot(normal, half), 0f), sh.MaterialExponent) * occlusion;
                Vector3 a = Albedo[i];
                float peak = MathF.Max(a.X, MathF.Max(a.Y, a.Z));
                Vector3 tint = peak > 1e-4f ? a / peak : Vector3.One;
                rgb = a * MathF.Pow(lit, 1f / sh.Gamma) + Vector3.Lerp(Vector3.One, tint, sh.Metallic) * spec;
                grey = MathF.Max(MathF.Abs(a.X - a.Y), MathF.Max(MathF.Abs(a.Y - a.Z), MathF.Abs(a.X - a.Z))) < 0.04f * MathF.Max(1f, a.X);
            }
            else if (sh.Gouraud16 && (Albedo != null || BaseColorTexture != null))
            {
                float shadow = _selfShadow?.Coverage(i, dot) ?? 0;
                float wrap = Math.Clamp((dot + .12f) / 1.12f, 0, 1);
                float key = BaseColorTexture == null ? MathF.Max(dot, 0) :
                    wrap * (.65f + .59f * wrap) * (1 - .86f * shadow);
                float diffuse = (1 - sh.HemisphericalFill) * key + sh.HemisphericalFill * (dot * .5f + .5f);
                float fill = sh.Fill * MathF.Max(Vector3.Dot(normal, _fill), 0f);
                float spec;
                if (Gloss != null)
                {
                    Gloss[i] = (1 - .94f * shadow) * (1 - sh.AoStrength * (1 - Ao[i]));
                    spec = 0;
                }
                else if (_finishIds != null && _finishIds[i] != 0)
                {
                    Vector2 finish = _finishProfiles[_finishIds[i]];
                    spec = finish.X * MathF.Pow(MathF.Max(Vector3.Dot(normal, half), 0f), finish.Y);
                }
                else
                {
                    spec = sh.Specular * MathF.Pow(MathF.Max(Vector3.Dot(normal, half), 0f), sh.SpecularExponent);
                }
                float value = MathF.Max(0.025f, (sh.AmbientFloor + (1f - sh.AmbientFloor) * (diffuse + fill) + spec) * (1f - sh.AoStrength * (1f - Ao[i])));
                // The opted-in atlas supplies full albedo at each sample. Retain the unclamped
                // Gouraud factor so highlights reach the correct value after texture modulation.
                Vector3 a = BaseColorTexture != null ? Vector3.One : Albedo[i];
                float lightGain = MathF.Pow(value, 1f / sh.Gamma) * (1 - .16f * shadow);
                rgb = a * lightGain;
                if (PaintedLight != null)
                    PaintedLight[i] = lightGain;
                grey = MathF.Max(MathF.Abs(a.X - a.Y), MathF.Max(MathF.Abs(a.Y - a.Z), MathF.Abs(a.X - a.Z))) < 0.04f * MathF.Max(1f, a.X);
            }
            else if (Unlit && Color != null)
            {
                rgb = Color[i];
                grey = MathF.Abs(rgb.X - rgb.Y) < 0.02f && MathF.Abs(rgb.Y - rgb.Z) < 0.02f;
            }
            else if (Palettes != null)
            {
                int region = Region[i];
                Palette palette = region < Palettes.Length ? Palettes[region] ?? Palettes[0] : Palettes[0];
                palette ??= Array.Find(Palettes, x => x != null);

                float diffuse = (1f - sh.HemisphericalFill) * MathF.Max(dot, 0f) + sh.HemisphericalFill * (dot * 0.5f + 0.5f);
                float value = (sh.AmbientFloor + (1f - sh.AmbientFloor) * diffuse
                               + sh.Specular * MathF.Pow(MathF.Max(Vector3.Dot(normal, half), 0f), sh.SpecularExponent))
                              * (1f - sh.AoStrength * (1f - Ao[i]));

                if (region == sh.GlossRegion)
                {
                    value += sh.Gloss * MathF.Pow(MathF.Max(normal.Z, 0f), sh.GlossExponent);
                }

                if (Albedo != null)
                {
                    // Surface colour, lit, then rescaled to the luminance the classic palette gives
                    // that lit colour (render_v9.color_surface): the item keeps its own hue.
                    Vector3 lit = Albedo[i] * value;
                    float lum = Luminance(lit);
                    Palette p0 = Palettes[0] ?? palette;
                    float target = Luminance(new Vector3(p0.Map(lum)) + p0.Chroma);
                    rgb = lit * (target / MathF.Max(lum, 1e-6f));
                    Vector3 a = Albedo[i];
                    grey = MathF.Max(MathF.Abs(a.X - a.Y), MathF.Max(MathF.Abs(a.Y - a.Z), MathF.Abs(a.X - a.Z))) < 0.04f * MathF.Max(1f, a.X);
                }
                else
                {
                    float g = palette.Map(value);
                    rgb = new Vector3(g) + palette.Chroma;
                    grey = palette.Grey;
                }
            }
            else
            {
                // Generic glTF: 1997-style banded key light times the base color.
                float nDotL = MathF.Max(0f, dot);
                float banded = MathF.Floor(nDotL * 4f) / 4f;
                float spec = MathF.Pow(nDotL, 12f) * 0.35f;
                rgb = (new Vector3(0.18f, 0.17f, 0.16f) + new Vector3(banded * 0.82f + spec)) * BaseColor[i] * (0.72f + 0.28f * Ao[i]);
                grey = MathF.Abs(BaseColor[i].X - BaseColor[i].Y) < 0.02f && MathF.Abs(BaseColor[i].Y - BaseColor[i].Z) < 0.02f;
            }

            Vector3 clamped = new Vector3(Math.Clamp(rgb.X, 0f, 1f), Math.Clamp(rgb.Y, 0f, 1f), Math.Clamp(rgb.Z, 0f, 1f));
            ShadedRgb[i] = BaseColorTexture != null ? rgb : clamped;
            ShadedGrey[i] = (byte)(grey ? 1 : 0);
        }
    }
}
