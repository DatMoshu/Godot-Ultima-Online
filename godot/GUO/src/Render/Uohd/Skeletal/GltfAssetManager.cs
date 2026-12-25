// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;
using Uohd.Dances;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    // Loads and caches the glTF 2.0 (.glb) models of the uohd 3D mobile renderer (see
    // SKELETAL_RENDERER.md in the workspace), laid out under Root as
    //   bodies/body_<body>.glb                 a body: mesh, armature, animations "action_00".."action_34"
    //   bodies/body_<body>.json                an alias, {"model": "body_200.glb", "color": "_COLOR_204"}:
    //                                          another body's model drawn with one of its _COLOR* paints
    //                                          or "baseColorGain": [r, g, b] for shared textured bodies
    //   equipment/<body>/anim_<animId>.glb     equipment fitted to that body (e.g. 401 = female)
    //   equipment/anim_<animId>.glb            equipment fitted to body 400, also worn by human bodies without their own
    // where <animId> is the equipped item's tiledata AnimID, four decimal digits.
    //
    // Equipment shares the body's joint names: a mobile's armature is evaluated once per pose and
    // every equipped mesh is skinned from those joints by name (see GltfModel.ResolveJoints).
    //
    // Pure CPU code (System.Numerics, no FNA), so it can be exercised outside the client.
    internal static class GltfAssetManager
    {
        private static readonly Dictionary<string, GltfModel> _models = new Dictionary<string, GltfModel>(StringComparer.Ordinal);
        private static readonly HashSet<string> _failed = new HashSet<string>(StringComparer.Ordinal);
        // The renderer resolves a body and its outfit on every draw.
        // Keep successful logical-ID lookups so that hot path does not build paths or stat files.
        // Cache absent gear until the view is reopened, just like absent bodies.
        private static readonly Dictionary<ushort, GltfModel> _bodyModels = new Dictionary<ushort, GltfModel>();
        private static readonly Dictionary<(ushort Body, ushort AnimId), GltfModel> _equipmentModels = new Dictionary<(ushort, ushort), GltfModel>();
        private static HashSet<ushort> _bodies;
        private static readonly Dictionary<ushort, OutfitBodyRules> _outfitBodies = new();
        private static string _root;
        internal static long Generation { get; private set; }

        public static Action<string> Warn = _ => { };

        public static string Root
        {
            get => _root;
            set
            {
                Generation++;
                _root = value;
                _bodies = null;
                _models.Clear();
                _failed.Clear();
                _bodyModels.Clear();
                _equipmentModels.Clear();
                _outfitBodies.Clear();
            }
        }


        public static bool HasBody(ushort body)
        {
            ScanBodies();

            return _bodies.Contains(body);
        }

        public static GltfModel GetBody(ushort body)
        {
            if (_bodyModels.TryGetValue(body, out GltfModel model))
            {
                return model;
            }

            model = ResolveBody(body);

            if (model != null)
            {
                LoadDances(body, model);
                MountJumpClips.AddMissing(body, model);
                _bodyModels[body] = model;
            }

            return model;
        }

        internal static OutfitBodyRules GetOutfitRules(ushort body, GltfModel legacy)
        {
            if (body is not (400 or 401) || legacy == null || string.IsNullOrEmpty(_root))
                return null;
            if (!_outfitBodies.TryGetValue(body, out OutfitBodyRules rules))
            {
                rules = OutfitBodyRules.Load(_root, body, legacy, path =>
                {
                    GltfModel model = Load(path);
                    if (model != null && Path.GetDirectoryName(path) == Path.Combine(_root, "bodies"))
                        LoadDances(body, model);
                    return model;
                }, anim => GetEquipment(body, anim));
                _outfitBodies.Add(body, rules);
            }
            return rules;
        }

        private static void LoadDances(ushort body, GltfModel model)
        {
            string path = Path.Combine(_root, "animations", $"body_{body}.glb");
            // An alias body (bodies/body_<id>.json) shares its model's rig and so its sidecar clips.
            string alias = Path.Combine(_root, "bodies", $"body_{body}.json");
            if (!File.Exists(path) && File.Exists(alias))
            {
                try
                {
                    string sidecar = JsonNode.Parse(File.ReadAllText(alias))?["model"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(sidecar) && Path.GetFileName(sidecar) == sidecar)
                        path = Path.Combine(_root, "animations", sidecar);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
                {
                }
            }
            GltfModel dances = Load(path);
            if (dances == null)
            {
                return;
            }

            Skeleton source = dances.Skeleton;
            Skeleton target = model.Skeleton;
            if (!source.Names.AsSpan().SequenceEqual(target.Names) ||
                !source.Parent.AsSpan().SequenceEqual(target.Parent) ||
                !source.RestLocal.AsSpan().SequenceEqual(target.RestLocal))
            {
                Warn($"Dance clips {path} do not match the body rig.");
                return;
            }

            foreach (var (action, clip) in dances.Clips)
            {
                if ((DanceWire.IsDance(action) || global::Uohd.Physics.JumpWire.IsJumpAction(action) || action is >= 247 and <= 249) &&
                    clip.FrameCount is > 1 and <= byte.MaxValue)
                {
                    // The horses' authored standing action is a rear with planted hind legs.
                    clip.PlantedRear = Mounts.IsHorseBody(body) && action == global::Uohd.Physics.JumpWire.StandingAction;
                    model.Clips.TryAdd(action, clip);
                }
            }
        }

        private static GltfModel ResolveBody(ushort body)
        {
            if (!HasBody(body))
            {
                return null;
            }

            string alias = Path.Combine(_root, "bodies", $"body_{body}.json");

            if (!File.Exists(alias))
            {
                return Load(Path.Combine(_root, "bodies", $"body_{body}.glb"));
            }

            if (_models.TryGetValue(alias, out GltfModel variant) || _failed.Contains(alias))
            {
                return variant;
            }

            try
            {
                JsonNode json = JsonNode.Parse(File.ReadAllText(alias));
                string file = json["model"].GetValue<string>();
                if (string.IsNullOrEmpty(file) || file != Path.GetFileName(file) || !file.EndsWith(".glb", StringComparison.Ordinal))
                    throw new InvalidDataException("Alias must reference a GLB in the bodies directory.");
                GltfModel model = Load(Path.Combine(_root, "bodies", file));

                if (model != null)
                {
                    int defaultHue = json["defaultHue"]?.GetValue<int>() ?? 0;
                    if ((uint)defaultHue > 0x7FFF)
                        throw new InvalidDataException("Model alias defaultHue must be in 0..32767");
                    float scale = json["scale"]?.GetValue<float>() ?? 1f;
                    if (!float.IsFinite(scale) || scale <= 0.1f || scale > 4f)
                        throw new InvalidDataException("Model alias scale must be finite and in (0.1..4]");
                    if (json["baseColorGain"] != null || json["regionGains"] != null)
                    {
                        if (json["color"] != null)
                            throw new InvalidDataException("Texture gains cannot override vertex colors");
                        var rgb = json["baseColorGain"] is JsonNode gain ? ReadGain(gain) : Vector3.One;
                        Dictionary<string, Vector3> palette = null;
                        if (json["regionGains"] is JsonNode regions)
                        {
                            palette = new();
                            foreach (var pair in regions.AsObject()) palette.Add(pair.Key, ReadGain(pair.Value));
                        }
                        variant = model.WithBaseColorGain(rgb, palette);
                    }
                    else
                        variant = model.WithColor(json["color"]?.GetValue<string>() ?? "_COLOR");
                    variant.DefaultHue = (ushort)defaultHue;
                    if (scale != 1f)
                    {
                        variant.Camera.PixelsPerMeter *= scale;
                        variant.ModelScale = scale;
                    }
                    if (json["equipment"] is JsonArray eqArray && eqArray.Count > 0)
                    {
                        var defaultEq = new List<(GltfModel Model, ushort AnimId, int Layer, ushort Hue)>(eqArray.Count);
                        foreach (JsonNode eqNode in eqArray)
                        {
                            if (eqNode is not JsonObject eqObj || eqObj["animId"] == null)
                                throw new InvalidDataException("Model alias equipment entries require an integer animId");
                            int eqAnim = eqObj["animId"].GetValue<int>();
                            int eqSourceBody = eqObj["sourceBody"]?.GetValue<int>() ?? 400;
                            int eqLayer = eqObj["layer"]?.GetValue<int>() ?? 1;
                            int eqHue = eqObj["hue"]?.GetValue<int>() ?? 0;
                            Vector3 eqScale = Vector3.One;
                            if (eqObj["scale"] is JsonArray eqScaleArr)
                            {
                                if (eqScaleArr.Count != 3)
                                    throw new InvalidDataException("Model alias equipment scale array requires three channels");
                                eqScale = new Vector3(eqScaleArr[0].GetValue<float>(), eqScaleArr[1].GetValue<float>(), eqScaleArr[2].GetValue<float>());
                            }
                            else if (eqObj["scale"] is JsonNode eqScaleNode)
                            {
                                float s = eqScaleNode.GetValue<float>();
                                eqScale = new Vector3(s, s, s);
                            }
                            if ((uint)eqAnim > ushort.MaxValue || (uint)eqSourceBody > ushort.MaxValue || eqLayer < 1 || eqLayer > 24 || (uint)eqHue > 0x7FFF)
                                throw new InvalidDataException("Model alias equipment entry has out-of-range animId, sourceBody, layer, or hue");
                            if (!ValidEquipmentScale(eqScale.X) || !ValidEquipmentScale(eqScale.Y) || !ValidEquipmentScale(eqScale.Z))
                                throw new InvalidDataException("Model alias equipment scale must be finite and in (0.1..5]");
                            GltfModel eqModel = GetEquipment((ushort)eqSourceBody, (ushort)eqAnim);
                            if (eqModel == null)
                                throw new InvalidDataException($"Model alias equipment anim {eqAnim} (sourceBody {eqSourceBody}) failed to load");
                            if (eqScale != Vector3.One)
                                eqModel = eqModel.WithEquipmentScale(eqScale);
                            defaultEq.Add((eqModel, (ushort)eqAnim, eqLayer, (ushort)eqHue));
                        }
                        variant.DefaultEquipment = defaultEq;
                    }
                    _models[alias] = variant;
                }
            }
            catch (Exception ex)
            {
                _failed.Add(alias);
                Warn($"3D model alias {alias} failed to load: {ex.Message}");
            }

            return variant;
        }

        internal static Vector3 ReadGain(JsonNode value)
        {
            if (value is not JsonArray { Count: 3 } gain || gain.Contains(null))
                throw new InvalidDataException("A texture gain requires three channels");
            var rgb = new Vector3(gain[0].GetValue<float>(), gain[1].GetValue<float>(), gain[2].GetValue<float>());
            if (!ValidGain(rgb.X) || !ValidGain(rgb.Y) || !ValidGain(rgb.Z))
                throw new InvalidDataException("Texture gain channels must be finite and in 0..4");
            return rgb;
        }

        private static bool ValidGain(float channel) => float.IsFinite(channel) && channel >= 0f && channel <= 4f;
        private static bool ValidEquipmentScale(float axis) => float.IsFinite(axis) && axis > 0.1f && axis <= 5f;

        // Equipment model for an item's AnimID worn by `body`, preferring that body's own fit.
        public static GltfModel GetEquipment(ushort body, ushort animId)
        {
            var key = (body, animId);

            if (_equipmentModels.TryGetValue(key, out GltfModel model))
            {
                return model;
            }

            model = ResolveEquipment(body, animId);
            _equipmentModels[key] = model;
            return model;
        }

        private static GltfModel ResolveEquipment(ushort body, ushort animId)
        {
            if (string.IsNullOrEmpty(_root))
            {
                return null;
            }

            string name = $"anim_{animId:D4}.glb";
            string fitted = Path.Combine(_root, "equipment", body.ToString(), name);

            if (File.Exists(fitted))
            {
                return Load(fitted);
            }

            // equipment/ itself holds the male human fit. A female human may borrow it (same rig and
            // proportions); a gargoyle, whose body differs, keeps its classic art instead.
            return body == 666 || body == 667 ? null : Load(Path.Combine(_root, "equipment", name));
        }

        private static void ScanBodies()
        {
            if (_bodies != null)
            {
                return;
            }

            _bodies = new HashSet<ushort>();
            string dir = string.IsNullOrEmpty(_root) ? null : Path.Combine(_root, "bodies");

            if (dir == null || !Directory.Exists(dir))
            {
                return;
            }

            foreach (string file in Directory.EnumerateFiles(dir, "body_*.*"))
            {
                string extension = Path.GetExtension(file);
                string id = Path.GetFileNameWithoutExtension(file).Substring("body_".Length);

                if ((extension == ".glb" || extension == ".json") && ushort.TryParse(id, out ushort body))
                {
                    _bodies.Add(body);
                }
            }
        }

        private static GltfModel Load(string path)
        {
            if (_models.TryGetValue(path, out GltfModel model))
            {
                return model;
            }

            if (_failed.Contains(path) || !File.Exists(path))
            {
                return null;
            }

            try
            {
                model = GltfModel.Load(path);
                _models[path] = model;

                return model;
            }
            catch (Exception ex)
            {
                _failed.Add(path);
                Warn($"3D model {path} failed to load: {ex.Message}");

                return null;
            }
        }
    }

    // The calibrated orthographic camera models are drawn with (stored by the exporter in
    // scene.extras.uohd.camera; these defaults are the v7 bake's): the model is turned by
    // -dir16 * 22.5 degrees and viewed from the south (glTF +Z) at `Elevation` above the horizon.
    internal struct ImpostorCamera
    {
        public float Elevation;      // radians
        public float PixelsPerMeter;
        public float PlacementX;

        public static ImpostorCamera Default => new ImpostorCamera
        {
            Elevation = 25.41474f * MathF.PI / 180f,
            PixelsPerMeter = 36.10346f,
            PlacementX = 1f,
        };
    }

    // A node hierarchy and its rest pose. Matrices are System.Numerics (row vectors: v * M).
    internal sealed class Skeleton
    {
        public string[] Names;
        public int[] Parent;          // -1 for roots
        public Matrix4x4[] RestLocal;
        public Matrix4x4[] RestGlobal;
        public int[] Order;           // parents before children
        public Dictionary<string, int> Index;

        public void Globals(Matrix4x4[] locals, Matrix4x4[] globals)
        {
            foreach (int i in Order)
            {
                globals[i] = Parent[i] < 0 ? locals[i] : locals[i] * globals[Parent[i]];
            }
        }
    }

    // One action's keyframes. UO frames are sampled at frame / 12 s.
    internal sealed class AnimationClip
    {
        public const float FPS = 12f;

        public int FrameCount;
        public bool PlantedRear;
        public List<Channel> Channels = new List<Channel>();

        // A cycle authored with in-between samples after its last frame, up to the loop back to
        // frame 0 (extras uohd.loop_samples): the time (s) the loop lands on frame 0 again. 0 for
        // other clips, whose last frame blends into the first over one frame.
        public float LoopEnd;

        // The ground distance (metres) one cycle covers, as authored (extras uohd.cycle_stride_m):
        // the clip was built for this stride at even timing, its planted feet fixed on the ground.
        // 0 when the stride is measured from the clip's feet instead.
        public float AuthoredStride;

        // Exact local matrices per key for nodes whose motion TRS channels can't hold (the horses'
        // fitted bones stretch and shear): node -> one matrix per UO frame. They replace those
        // nodes' channels when sampling.
        public Dictionary<int, Matrix4x4[]> Matrices;

        internal sealed class Channel
        {
            public int Node;
            public PropertyPath Path;
            public bool Step;
            public float[] Times;
            public Vector3[] Vectors;    // translation / scale
            public Quaternion[] Rotations;
            public float[][] Weights;    // morph target weights per key
        }

        internal AnimationClip WithRotation(Channel rotation)
        {
            var result = (AnimationClip)MemberwiseClone();
            result.Channels = Channels.FindAll(c => c.Node != rotation.Node || c.Path != PropertyPath.rotation);
            result.Channels.Add(rotation);
            return result;
        }

        // Local transforms of every node at `frame` (nodes without channels keep their rest).
        public void Sample(Skeleton skeleton, int frame, Matrix4x4[] locals)
        {
            Sample(skeleton, (float)frame, locals);
        }

        // At a fractional frame, keys are interpolated linearly (rotations slerped) even when
        // stored as STEP: the in-between poses of phase-locked locomotion. With `loop`, positions
        // past the last key blend back into the first (a cycle's last in-between poses).
        public void Sample(Skeleton skeleton, float frame, Matrix4x4[] locals, bool loop = false)
        {
            bool between = frame != MathF.Floor(frame);
            int n = skeleton.Names.Length;
            Span<Vector3> t = n <= 256 ? stackalloc Vector3[n] : new Vector3[n];
            Span<Quaternion> r = n <= 256 ? stackalloc Quaternion[n] : new Quaternion[n];
            Span<Vector3> s = n <= 256 ? stackalloc Vector3[n] : new Vector3[n];

            for (int i = 0; i < n; i++)
            {
                Matrix4x4.Decompose(skeleton.RestLocal[i], out s[i], out r[i], out t[i]);
            }

            float time = frame / FPS;

            foreach (Channel c in Channels)
            {
                if (c.Path == PropertyPath.weights)
                {
                    continue;
                }

                int k = 0;

                while (k + 1 < c.Times.Length && c.Times[k + 1] <= time + 1e-4f)
                {
                    k++;
                }

                float f = 0f;
                int k1 = Math.Min(k + 1, c.Times.Length - 1);

                if ((!c.Step || between) && k + 1 < c.Times.Length && time > c.Times[k])
                {
                    f = Math.Clamp((time - c.Times[k]) / (c.Times[k + 1] - c.Times[k]), 0f, 1f);
                }
                else if (loop && between && k + 1 == c.Times.Length && c.Times.Length > 1 && time > c.Times[k])
                {
                    k1 = 0;
                    float gap = LoopEnd > c.Times[k] ? LoopEnd - c.Times[k] : 1f / FPS;
                    f = Math.Clamp((time - c.Times[k]) / gap, 0f, 1f);
                }

                switch (c.Path)
                {
                    case PropertyPath.translation:
                        t[c.Node] = Vector3.Lerp(c.Vectors[k], c.Vectors[k1], f);
                        break;
                    case PropertyPath.scale:
                        s[c.Node] = Vector3.Lerp(c.Vectors[k], c.Vectors[k1], f);
                        break;
                    case PropertyPath.rotation:
                        r[c.Node] = Quaternion.Slerp(c.Rotations[k], c.Rotations[k1], f);
                        break;
                }
            }

            for (int i = 0; i < n; i++)
            {
                locals[i] = Matrix4x4.CreateScale(s[i]) * Matrix4x4.CreateFromQuaternion(r[i]) * Matrix4x4.CreateTranslation(t[i]);
            }

            if (Matrices == null)
            {
                return;
            }

            // Same key and blend as the channels above, on the matrices themselves.
            int keys = 0;

            foreach (Matrix4x4[] m in Matrices.Values)
            {
                keys = m.Length;

                break;
            }

            int key = Math.Clamp((int)MathF.Floor(frame + 1e-4f), 0, keys - 1);
            int next = key + 1 < keys ? key + 1 : loop ? 0 : key;
            float blend = between ? Math.Clamp(frame - key, 0f, 1f) : 0f;

            foreach (var pair in Matrices)
            {
                locals[pair.Key] = blend > 0f ? Matrix4x4.Lerp(pair.Value[key], pair.Value[next], blend) : pair.Value[key];
            }
        }

        // Morph target weights of `node` at `frame` (STEP: the key at or before it; between keys,
        // interpolated); null if the clip doesn't animate them. Looping fractional frames
        // after the last key blend back to the first, just like the transform channels.
        public float[] SampleWeights(int node, float frame, bool loop = false)
        {
            float time = frame / FPS;

            foreach (Channel c in Channels)
            {
                if (c.Path != PropertyPath.weights || c.Node != node)
                {
                    continue;
                }

                int k = 0;

                while (k + 1 < c.Times.Length && c.Times[k + 1] <= time + 1e-4f)
                {
                    k++;
                }

                int next = k + 1;
                float f;

                if (next >= c.Times.Length)
                {
                    if (!loop || frame == MathF.Floor(frame) || c.Times.Length <= 1 || time <= c.Times[k])
                    {
                        return c.Weights[k];
                    }

                    next = 0;
                    f = Math.Clamp((time - c.Times[k]) * FPS, 0f, 1f);
                }
                else
                {
                    if (time <= c.Times[k] + 1e-4f)
                    {
                        return c.Weights[k];
                    }

                    f = Math.Clamp((time - c.Times[k]) / (c.Times[next] - c.Times[k]), 0f, 1f);
                }

                float[] a = c.Weights[k], b = c.Weights[next];
                var result = new float[a.Length];

                for (int i = 0; i < a.Length; i++)
                {
                    result[i] = a[i] + (b[i] - a[i]) * f;
                }

                return result;
            }

            return null;
        }
    }

    // A loaded .glb: its skeleton, animations by UO action, meshes and camera.
    internal sealed class GltfModel
    {
        public string Path;
        internal EquipmentMotion HeldMotion;
        internal Lazy<string> SourceDigest;
        public Skeleton Skeleton;
        public Dictionary<int, AnimationClip> Clips = new Dictionary<int, AnimationClip>();
        public List<CpuSkinnedMesh> Meshes = new List<CpuSkinnedMesh>();
        public ImpostorCamera Camera = ImpostorCamera.Default;
        private Lazy<Matrix4x4[]> _idleGlobals;
        internal Matrix4x4[] IdleGlobals => _idleGlobals?.Value ?? Skeleton.RestGlobal;

        // An animal (scene.extras.uohd.kind): its UO action groups are the animal ones (0 walk,
        // 1 run, 2 idle...), not the human ones.
        public bool IsAnimal;
        internal bool IsCreature;
        internal bool UsesDonorTopology;
        internal byte? CreatureRunAction;

        // Body.def-style color fallback for a shared-anatomy alias. An explicit
        // server hue always takes precedence; base horse models remain unchanged.
        public ushort DefaultHue;
        public float ModelScale = 1f;
        public Vector3 EquipmentScale = Vector3.One;
        internal List<(GltfModel Model, ushort AnimId, int Layer, ushort Hue)> DefaultEquipment;
        public ushort EffectiveHue(ushort entityHue) => entityHue == 0 ? DefaultHue : entityHue;

        // Whether `action` is a locomotion cycle, phase-locked to the distance travelled.
        public bool IsLocomotion(int action)
        {
            if (IsCreature) return action is 0 or 19 || action == CreatureRunAction;
            // Animal: walk, run, and a mount's ridden walk/run (23/24, SkeletalImpostorRenderer.TryMountClip).
            return IsAnimal ? action <= 1 || action is 23 or 24 : action <= 3 || action == 15; // human: walk, armed walk, run, armed run, war-mode walk
        }

        internal byte CreatureAction(byte action, bool running, bool fromServer) =>
            IsCreature && action == 0 && running && !fromServer && CreatureRunAction is byte run ? run : action;

        internal bool IsTimedCreatureMotion(int action, bool moving, bool fromServer) =>
            IsCreature && IsLocomotion(action) && (fromServer || action == 19 && !moving);

        /// <summary>This model drawn with another of its meshes' _COLOR* paints (see CpuSkinnedMesh.WithColor).</summary>
        public GltfModel WithColor(string attribute)
        {
            var variant = (GltfModel)MemberwiseClone();
            variant.Meshes = Meshes.ConvertAll(m => m.WithColor(attribute));

            return variant;
        }

        internal GltfModel WithBaseColorGain(Vector3 gain, IReadOnlyDictionary<string, Vector3> palette = null)
        {
            if (!Meshes.Exists(mesh => mesh.BaseColorTexture != null))
                throw new InvalidDataException("Model alias baseColorGain requires a textured body");
            var variant = (GltfModel)MemberwiseClone();
            variant.Meshes = Meshes.ConvertAll(mesh => mesh.WithBaseColorGain(gain, palette));
            return variant;
        }

        internal GltfModel WithEquipmentScale(Vector3 scale)
        {
            var variant = (GltfModel)MemberwiseClone();
            variant.EquipmentScale = scale;
            return variant;
        }

        // Far above any body or garment. A model folder can hold anyone's files, and glTF counts are only
        // claims: an accessor without a buffer may ask for billions of zeroes, and the reader walks them all
        // while validating. So the claims are read from the file's own JSON before the reader sees it.
        private const long MaxModelBytes = 64L << 20;
        private const int MaxNodes = 1024, MaxClips = 1024;
        private const long MaxVertices = 1 << 20, MaxIndices = 6 << 20, MaxKeys = 16 << 20;

        private static void CheckLimits(string path)
        {
            UohdAssets.CheckSize(path, MaxModelBytes);
            using var file = new BinaryReader(File.OpenRead(path));
            if (file.BaseStream.Length < 20 || file.ReadUInt32() != 0x46546C67 || file.ReadUInt32() != 2)
                throw new InvalidDataException("Not a version 2 glTF binary file.");
            file.ReadUInt32(); // whole length; the reader checks it
            uint length = file.ReadUInt32();
            if (file.ReadUInt32() != 0x4E4F534A || length > file.BaseStream.Length - 20)
                throw new InvalidDataException("The glTF binary file has no JSON part.");
            using var json = JsonDocument.Parse(file.ReadBytes((int)length));
            JsonElement root = json.RootElement;
            JsonElement.ArrayEnumerator List(JsonElement of, string name) =>
                of.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : default;
            var counts = List(root, "accessors").Select(a => a.TryGetProperty("count", out var n) ? n.GetInt64() : 0).ToArray();
            long Count(JsonElement index) => index.TryGetInt32(out int i) && i >= 0 && i < counts.Length ? counts[i] : 0;
            long vertices = 0, indices = 0;
            foreach (var mesh in List(root, "meshes"))
                foreach (var primitive in List(mesh, "primitives"))
                {
                    if (primitive.TryGetProperty("attributes", out var attributes) && attributes.TryGetProperty("POSITION", out var at))
                        vertices += Count(at);
                    if (primitive.TryGetProperty("indices", out var index)) indices += Count(index);
                }
            if (List(root, "nodes").Count() > MaxNodes || List(root, "animations").Count() > MaxClips ||
                vertices > MaxVertices || indices > MaxIndices || counts.Any(n => n is < 0 or > MaxKeys))
                throw new InvalidDataException("The model is larger than any mobile needs.");
        }

        public static GltfModel Load(string path)
        {
            CheckLimits(path);
            // TryFix: accept the small defects common in third-party exports (e.g. unnormalized normals).
            ModelRoot root = ModelRoot.Load(path, new ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.TryFix });
            var model = new GltfModel
            {
                Path = path,
                HeldMotion = EquipmentMotion.Load(path),
                SourceDigest = new Lazy<string>(() => EquipmentMotion.Digest(path))
            };
            IReadOnlyList<Node> nodes = root.LogicalNodes;

            var skeleton = new Skeleton
            {
                Names = new string[nodes.Count],
                Parent = new int[nodes.Count],
                RestLocal = new Matrix4x4[nodes.Count],
                RestGlobal = new Matrix4x4[nodes.Count],
                Index = new Dictionary<string, int>(StringComparer.Ordinal)
            };

            for (int i = 0; i < nodes.Count; i++)
            {
                Node node = nodes[i];
                skeleton.Names[i] = node.Name ?? $"node_{i}";
                skeleton.Parent[i] = node.VisualParent?.LogicalIndex ?? -1;
                skeleton.RestLocal[i] = node.LocalMatrix;
                skeleton.Index.TryAdd(skeleton.Names[i], i);
            }

            var order = new List<int>(nodes.Count);
            var placed = new bool[nodes.Count];

            void Place(int i)
            {
                if (placed[i])
                {
                    return;
                }

                if (skeleton.Parent[i] >= 0)
                {
                    Place(skeleton.Parent[i]);
                }

                placed[i] = true;
                order.Add(i);
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                Place(i);
            }

            skeleton.Order = order.ToArray();
            skeleton.Globals(skeleton.RestLocal, skeleton.RestGlobal);
            model.Skeleton = skeleton;

            var animationJson = new Lazy<JsonNode>(() => JsonNode.Parse(root.GetJsonPreview())["animations"]);
            foreach (Animation animation in root.LogicalAnimations)
            {
                if (animation.Name == null || !animation.Name.StartsWith("action_") ||
                    !int.TryParse(animation.Name.Substring("action_".Length), out int action))
                {
                    continue;
                }

                model.Clips[action] = LoadClip(animation, skeleton, animationJson);
            }

            if (model.Clips.TryGetValue(4, out AnimationClip idle))
            {
                model._idleGlobals = new Lazy<Matrix4x4[]>(() =>
                {
                    var locals = new Matrix4x4[skeleton.Names.Length];
                    var globals = new Matrix4x4[locals.Length];
                    idle.Sample(skeleton, 0, locals);
                    skeleton.Globals(locals, globals);
                    return globals;
                });
            }

            JsonNode sceneExtras = root.DefaultScene?.Extras?["uohd"]?["camera"];
            JsonNode sceneMetadata = root.DefaultScene?.Extras?["uohd"];
            model.IsAnimal = sceneMetadata?["kind"]?.GetValue<string>() == "animal";
            model.IsCreature = sceneMetadata?["kind"]?.GetValue<string>() == "creature";
            model.UsesDonorTopology = sceneMetadata?["body_shape_research"]?["schema"]?.GetValue<string>() ==
                "uohd-body-donor-standard65-v1";
            if (model.IsCreature && sceneMetadata?["run_action"] is JsonValue runAction &&
                runAction.TryGetValue(out int run) && run is >= 20 and <= 79)
                model.CreatureRunAction = (byte)run;

            if (sceneExtras != null)
            {
                model.Camera.Elevation = (float)sceneExtras["elevation_degrees"].GetValue<double>() * MathF.PI / 180f;
                model.Camera.PixelsPerMeter = (float)sceneExtras["pixels_per_meter"].GetValue<double>();
                model.Camera.PlacementX = (float)(sceneExtras["placement_px"]?.GetValue<double>() ?? 0);
                if (model.Camera.PlacementX == 0 && sceneMetadata?["revision"]?.GetValue<string>() == "horses_v3")
                    model.Camera.PlacementX = 1;
                if (!(model.Camera.PixelsPerMeter > 0) || !float.IsFinite(model.Camera.PixelsPerMeter) ||
                    !float.IsFinite(model.Camera.Elevation) || !float.IsFinite(model.Camera.PlacementX))
                    throw new InvalidDataException("Invalid mobile camera calibration.");
            }

            foreach (Node node in nodes)
            {
                if (node.Mesh == null)
                {
                    continue;
                }

                foreach (MeshPrimitive primitive in node.Mesh.Primitives)
                {
                    if (primitive.DrawPrimitiveType != PrimitiveType.TRIANGLES)
                    {
                        continue;
                    }

                    model.Meshes.Add(CpuSkinnedMesh.FromPrimitive(node, primitive, skeleton));
                }
            }

            BodySkinDetail.Load(model);
            return model;
        }

        // Explicit item-only dense-sampling contract. Legacy files retain max-key semantics.
        internal static bool LoopSamples(JsonNode extras) =>
            extras?["uohd"]?["loop_samples"] is JsonValue flag && flag.TryGetValue(out bool on) && on;

        internal static int ResolveSourceFrameCount(JsonNode extras, float duration, int maxKeys, IEnumerable<float[]> sampleTimes)
        {
            int legacy = Math.Max(maxKeys, (int)MathF.Round(duration * AnimationClip.FPS) + 1);
            JsonNode value = extras?["uohd"]?["source_frame_count"];
            if (value == null) return legacy;
            if (value is not JsonValue number || !number.TryGetValue<int>(out int count) || count < 1 || count > 256)
                throw new InvalidDataException("uohd.source_frame_count must be an integer from 1 to 256.");
            const float tolerance = 1e-4f;
            float end = (count - 1) / AnimationClip.FPS;
            if (LoopSamples(extras))
            {
                // A cycle's in-betweens continue past the last frame, short of the loop to frame 0.
                float loop = count / AnimationClip.FPS;
                if (!float.IsFinite(duration) || duration < end - tolerance || duration > loop - tolerance)
                    throw new InvalidDataException("Authored loop samples must end between the last frame and the loop.");
                end = duration;
            }
            else if (!float.IsFinite(duration) || MathF.Abs(duration - end) > tolerance)
                throw new InvalidDataException("Authored source frame count disagrees with animation duration.");
            bool any = false;
            foreach (float[] times in sampleTimes)
            {
                float previous = -1f;
                foreach (float time in times)
                {
                    if (!float.IsFinite(time) || time < -tolerance || time > end + tolerance || time <= previous)
                        throw new InvalidDataException("Authored animation sample times are outside its source frame range or not strictly increasing.");
                    previous = time;
                    any = true;
                }
            }
            if (!any) throw new InvalidDataException("Authored source frame count requires animation samples.");
            if (extras?["uohd"]?["matrices"] is JsonObject matrices)
                foreach (var pair in matrices)
                    if (pair.Value is not JsonArray values || values.Count != count * 16)
                        throw new InvalidDataException("Authored matrix channel length disagrees with source frame count.");
            return count;
        }

        private static AnimationClip LoadClip(Animation animation, Skeleton skeleton, Lazy<JsonNode> animationJson)
        {
            var clip = new AnimationClip();
            float duration = 0f;
            int maxKeys = 1;

            foreach (AnimationChannel channel in animation.Channels)
            {
                var c = new AnimationClip.Channel { Node = channel.TargetNode.LogicalIndex, Path = channel.TargetNodePath };
                var times = new List<float>();

                switch (channel.TargetNodePath)
                {
                    case PropertyPath.translation:
                    case PropertyPath.scale:
                    {
                        IAnimationSampler<Vector3> sampler = channel.TargetNodePath == PropertyPath.translation
                            ? channel.GetTranslationSampler()
                            : channel.GetScaleSampler();
                        var values = new List<Vector3>();

                        foreach ((float time, Vector3 value) in sampler.GetLinearKeys())
                        {
                            times.Add(time);
                            values.Add(value);
                        }

                        c.Step = sampler.InterpolationMode == AnimationInterpolationMode.STEP;
                        c.Vectors = values.ToArray();
                        break;
                    }
                    case PropertyPath.weights:
                    {
                        IAnimationSampler<float[]> sampler = channel.GetMorphSampler();
                        var values = new List<float[]>();

                        try
                        {
                            foreach ((float time, float[] value) in sampler.GetLinearKeys())
                            {
                                times.Add(time);
                                values.Add(value);
                            }
                        }
                        catch (NotImplementedException) when (times.Count == 0
                            && sampler.InterpolationMode != AnimationInterpolationMode.CUBICSPLINE)
                        {
                            // SharpGLTF exposes its sampler's accessors in the standard
                            // model JSON, and its scalar accessor expands sparse values.
                            JsonNode clipJson = animationJson.Value[animation.LogicalIndex];
                            int samplerIndex = clipJson["channels"][channel.LogicalIndex]["sampler"].GetValue<int>();
                            JsonNode samplerJson = clipJson["samplers"][samplerIndex];
                            var accessors = animation.LogicalParent.LogicalAccessors;
                            Accessor output = accessors[samplerJson["output"].GetValue<int>()];
                            if (!output.IsSparse)
                                throw;

                            var keyTimes = accessors[samplerJson["input"].GetValue<int>()].AsScalarArray();
                            var weights = output.AsScalarArray();
                            if (keyTimes.Count == 0 || weights.Count < keyTimes.Count || weights.Count % keyTimes.Count != 0)
                                throw new InvalidDataException("Sparse morph weights do not match the animation sample count.");

                            int width = weights.Count / keyTimes.Count;
                            for (int key = 0; key < keyTimes.Count; key++)
                            {
                                var sample = new float[width];
                                for (int lane = 0; lane < width; lane++)
                                    sample[lane] = weights[key * width + lane];
                                times.Add(keyTimes[key]);
                                values.Add(sample);
                            }
                        }

                        c.Step = true;
                        c.Weights = values.ToArray();
                        break;
                    }
                    case PropertyPath.rotation:
                    {
                        IAnimationSampler<Quaternion> sampler = channel.GetRotationSampler();
                        var values = new List<Quaternion>();

                        foreach ((float time, Quaternion value) in sampler.GetLinearKeys())
                        {
                            times.Add(time);
                            values.Add(value);
                        }

                        c.Step = sampler.InterpolationMode == AnimationInterpolationMode.STEP;
                        c.Rotations = values.ToArray();
                        break;
                    }
                    default:
                        continue;
                }

                if (times.Count == 0)
                {
                    continue;
                }

                c.Times = times.ToArray();
                clip.Channels.Add(c);
                duration = Math.Max(duration, c.Times[^1]);
                maxKeys = Math.Max(maxKeys, c.Times.Length);
            }

            // A key per UO frame (the exporter's layout); otherwise frames at 12 per second.
            clip.FrameCount = animation.Extras?["uohd"]?["source_frame_count"] == null
                ? Math.Max(maxKeys, (int)MathF.Round(duration * AnimationClip.FPS) + 1)
                : ResolveSourceFrameCount(animation.Extras, duration, maxKeys, clip.Channels.ConvertAll(c => c.Times));

            if (animation.Extras?["uohd"]?["cycle_stride_m"] is JsonValue stride && stride.TryGetValue(out float metres) &&
                float.IsFinite(metres) && metres > 0f && metres < 20f)
            {
                clip.AuthoredStride = metres;
            }

            if (LoopSamples(animation.Extras) && animation.Extras?["uohd"]?["source_frame_count"] != null)
            {
                clip.LoopEnd = clip.FrameCount / AnimationClip.FPS;
            }

            if (animation.Extras?["uohd"]?["matrices"] is JsonObject matrices)
            {
                clip.Matrices = new Dictionary<int, Matrix4x4[]>();

                foreach (var pair in matrices)
                {
                    if (!skeleton.Index.TryGetValue(pair.Key, out int node))
                    {
                        continue;
                    }

                    JsonArray values = pair.Value.AsArray();
                    var keys = new Matrix4x4[values.Count / 16];

                    for (int k = 0; k < keys.Length; k++)
                    {
                        float F(int i) => (float)values[k * 16 + i].GetValue<double>();

                        keys[k] = new Matrix4x4(F(0), F(1), F(2), F(3), F(4), F(5), F(6), F(7), F(8), F(9), F(10), F(11), F(12), F(13), F(14), F(15));
                    }

                    clip.Matrices[node] = keys;
                }
            }

            return clip;
        }

        private readonly Dictionary<int, float> _strides = new Dictionary<int, float>();
        private readonly Dictionary<int, float[]> _warps = new Dictionary<int, float[]>();

        // Feet used to measure locomotion: balls of the feet if present, else ankles; for a
        // four-legged animal, its hind hooves.
        private List<int> Feet()
        {
            var feet = new List<int>();

            foreach (string name in new[] { "ball_l", "ball_r", "foot_l", "foot_r", "hind_hoof_l", "hind_hoof_r" })
            {
                if (Skeleton.Index.TryGetValue(name, out int index))
                {
                    feet.Add(index);
                }
            }

            return feet.Count >= 2 ? feet.GetRange(0, 2) : null;
        }

        // Feet positions (glTF: y up, z forward) at every key of a clip.
        private Vector3[,] FeetTrack(AnimationClip clip, List<int> feet)
        {
            var track = new Vector3[clip.FrameCount, 2];
            var locals = new Matrix4x4[Skeleton.Names.Length];
            var globals = new Matrix4x4[Skeleton.Names.Length];

            for (int frame = 0; frame < clip.FrameCount; frame++)
            {
                clip.Sample(Skeleton, frame, locals);
                Skeleton.Globals(locals, globals);

                for (int f = 0; f < 2; f++)
                {
                    track[frame, f] = globals[feet[f]].Translation;
                }
            }

            return track;
        }

        /// <summary>
        ///     Retiming of a locomotion cycle so its planted foot slides back at constant speed:
        ///     W[k] is the fraction of the cycle's ground travel done by key k (W[0] = 0, W[n] = 1
        ///     at the loop back to key 0). Between keys the share is the planted foot's backward
        ///     travel; keys with no foot on the ground (a run's flight) get the average share.
        ///     Null for clips without recognizable feet.
        /// </summary>
        public float[] LocomotionWarp(int action)
        {
            if (_warps.TryGetValue(action, out float[] warp))
            {
                return warp;
            }

            // An authored cycle keeps its planted feet still at even timing over its own stride.
            if (Clips.TryGetValue(action, out AnimationClip authored) && authored.AuthoredStride > 0f)
            {
                _strides[action] = authored.AuthoredStride;

                return _warps[action] = null;
            }

            List<int> feet = Feet();

            if (feet == null || !Clips.TryGetValue(action, out AnimationClip clip) || clip.FrameCount < 2)
            {
                return _warps[action] = null;
            }

            int n = clip.FrameCount;
            Vector3[,] track = FeetTrack(clip, feet);
            var ground = new float[2];

            for (int f = 0; f < 2; f++)
            {
                ground[f] = float.MaxValue;

                for (int k = 0; k < n; k++)
                {
                    ground[f] = MathF.Min(ground[f], track[k, f].Y);
                }
            }

            // A foot within 3 cm of its lowest point is on the ground.
            bool Planted(int k, int f) => track[k % n, f].Y <= ground[f] + 0.03f;

            var share = new float[n];
            float known = 0f;
            int knownCount = 0;

            for (int k = 0; k < n; k++)
            {
                float best = -1f;

                for (int f = 0; f < 2; f++)
                {
                    if (Planted(k, f) && Planted(k + 1, f))
                    {
                        best = MathF.Max(best, track[k, f].Z - track[(k + 1) % n, f].Z);
                    }
                }

                share[k] = best;

                if (best > 0f)
                {
                    known += best;
                    knownCount++;
                }
            }

            if (knownCount == 0)
            {
                return _warps[action] = null;
            }

            float average = known / knownCount;
            warp = new float[n + 1];

            for (int k = 0; k < n; k++)
            {
                warp[k + 1] = warp[k] + (share[k] > 0f ? share[k] : average);
            }

            // The cycle's ground travel: what the planted feet cover, flight filled at their rate.
            _strides[action] = warp[n];

            for (int k = 1; k <= n; k++)
            {
                warp[k] /= warp[n];
            }

            return _warps[action] = warp;
        }

        // Clip position (in keys, possibly past the last key toward the loop) at cycle phase u.
        public static float WarpedFrame(float[] warp, float u)
        {
            int n = warp.Length - 1;

            for (int k = 0; k < n; k++)
            {
                if (u < warp[k + 1])
                {
                    float span = warp[k + 1] - warp[k];

                    return k + (span > 1e-6f ? (u - warp[k]) / span : 0f);
                }
            }

            return n - 1e-4f;
        }

        // Ground distance (metres) one full cycle of a locomotion clip covers: as authored
        // (cycle_stride_m), or measured with the retiming (LocomotionWarp) when the clip has
        // planted feet at its keys, so the two agree exactly;
        // otherwise each foot's front-to-back travel along the facing axis (+Z), one stance per
        // foot. 0 when the clip has no recognizable feet.
        public float CycleStride(int action)
        {
            if (_strides.TryGetValue(action, out float stride))
            {
                return stride * ModelScale;
            }

            // The retiming records the stride it measured, or the clip's authored one.
            LocomotionWarp(action);

            if (_strides.TryGetValue(action, out stride))
            {
                return stride * ModelScale;
            }

            stride = 0f;

            List<int> feet = Feet();

            if (feet != null && Clips.TryGetValue(action, out AnimationClip clip) && clip.FrameCount > 1)
            {
                Vector3[,] track = FeetTrack(clip, feet);

                for (int f = 0; f < 2; f++)
                {
                    float min = float.MaxValue, max = float.MinValue;

                    for (int k = 0; k < clip.FrameCount; k++)
                    {
                        min = MathF.Min(min, track[k, f].Z);
                        max = MathF.Max(max, track[k, f].Z);
                    }

                    stride += max - min;
                }
            }

            _strides[action] = stride;
            return stride * ModelScale;
        }

        // Skinning matrices of `mesh` (one per mesh joint) for a pose of `body`'s skeleton:
        // inverse bind * the body joint's global, joints matched by name. A joint the body lacks
        // (a held item's own node) takes the mesh file's own pose (ownerGlobals, from its own
        // animation for the same action and frame), or its rest pose.
        public static void ResolveJoints(CpuSkinnedMesh mesh, GltfModel owner, Skeleton body, Matrix4x4[] bodyGlobals, Matrix4x4[] result,
            Matrix4x4[] ownerGlobals = null, bool inheritUnmappedJoints = false, Matrix4x4[] uprightHands = null)
        {
            int[] map = mesh.BodyJointMap(body);

            for (int j = 0; j < mesh.JointNames.Length; j++)
            {
                Matrix4x4 global = map[j] >= 0 ? bodyGlobals[map[j]]
                    : ownerGlobals != null ? ownerGlobals[mesh.JointNodes[j]]
                    : owner.Skeleton.RestGlobal[mesh.JointNodes[j]];

                if (map[j] < 0 && ownerGlobals == null && inheritUnmappedJoints)
                {
                    // Keep the item's fitted socket offset when only the wearer has this clip.
                    int node = mesh.JointNodes[j];
                    Matrix4x4 relative = owner.Skeleton.RestLocal[node];
                    for (int parent = owner.Skeleton.Parent[node]; parent >= 0; parent = owner.Skeleton.Parent[parent])
                    {
                        if (body.Index.TryGetValue(owner.Skeleton.Names[parent], out int bodyParent))
                        {
                            global = relative * bodyGlobals[bodyParent];
                            break;
                        }

                        relative *= owner.Skeleton.RestLocal[parent];
                    }
                }

                // A held light keeps its carry orientation at the animated grip, also where the item
                // file has its own clip for the action (a walk swings the hand, and the flame with it).
                if (uprightHands != null)
                {
                    string name = mesh.JointNames[j];
                    if (map[j] >= 0 && name is "hand_l" or "hand_r")
                    {
                        global = UprightAtGrip(global, uprightHands[map[j]]);
                    }
                    else if (map[j] < 0 && name.StartsWith("uohd_item_", StringComparison.Ordinal) &&
                        name.EndsWith("_upright", StringComparison.Ordinal))
                    {
                        global = UprightAtGrip(global, owner.IdleGlobals[mesh.JointNodes[j]]);
                    }
                }

                result[j] = owner != null && owner.EquipmentScale != Vector3.One
                    ? mesh.InverseBind[j] * Matrix4x4.CreateScale(owner.EquipmentScale) * global
                    : mesh.InverseBind[j] * global;
            }
        }

        // The grip follows the animated hand. Reuse the carry orientation without its translation.
        private static Matrix4x4 UprightAtGrip(Matrix4x4 grip, Matrix4x4 carry)
        {
            carry.Translation = grip.Translation;
            return carry;
        }

        // Whether `mesh` has joints `body` lacks, which need this file's own pose.
        public static bool NeedsOwnPose(CpuSkinnedMesh mesh, Skeleton body)
        {
            return Array.IndexOf(mesh.BodyJointMap(body), -1) >= 0;
        }
    }
}
