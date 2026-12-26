// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Numerics;
using GUO.Game.Data;

namespace GUO.Renderer.Uohd.Skeletal
{
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;
    // A deterministic drape proxy in the pose's ground frame. The same rest
    // cloth sectors follow the moving wearer even when the legs cross.
    internal sealed class FlowingGarmentFit
    {
        private const float BandHeight = .085f;
        private const float ContactPadding = .020f;
        private const float LocalContactPadding = .005f;
        private const float GroundBandOffset = .42f;
        private const int BandCount = 23;
#if RENDER_BENCH
        private static readonly string BenchContact =
            Environment.GetEnvironmentVariable("UOHD_RENDER_BENCH_GARMENT_CONTACT");
        private static readonly string BenchHemMode =
            Environment.GetEnvironmentVariable("UOHD_RENDER_BENCH_STRIDE_HEM");
        private static readonly bool UsePanelClearance = string.IsNullOrEmpty(BenchContact) &&
            string.IsNullOrEmpty(BenchHemMode) &&
            Environment.GetEnvironmentVariable("UOHD_RENDER_BENCH_SKIRT_CLEARANCE") != "off";
        private static readonly bool RunHemSweepEnabled = BenchHemMode is null or "" or "sweep";
        private static readonly string BenchSupportMode =
            Environment.GetEnvironmentVariable("UOHD_RENDER_BENCH_SKIRT_SUPPORTS");
#else
        private static readonly string BenchContact = null;
        private static readonly string BenchHemMode = null;
        private const bool UsePanelClearance = true;
        private const bool RunHemSweepEnabled = true;
        private static readonly string BenchSupportMode = null;
#endif
        private readonly Band[] _bands = new Band[BandCount];
        private readonly Band[] _reclinedBands = new Band[BandCount];
        private readonly LegSupport _leftSupport, _rightSupport;
        private readonly Dictionary<(CpuSkinnedMesh Mesh, Vector3 Hip), Pattern> _patterns = new();
        private Vector3[] _oldNormals = Array.Empty<Vector3>();
        private Vector3[] _newNormals = Array.Empty<Vector3>();
        private Vector3 _restHip, _hip;
        private Vector2 _forward;
        private Vector2 _along, _across;
        private Matrix4x4 _pelvisMotion;
        private float _minimumSupportY;
        private float _reclinedReach;
        private float _settle;
        private float _recline;
        private float _uprightHang;
        private float _strideWake;
        private float _restHemResponse;
        private Vector2 _runHemSweep;
        private readonly bool _fitPanelClearance;
        private readonly bool _useMeasuredSupportContour;
        private readonly bool _preserveHemSupport;
        private readonly bool _poseSupport;
        private float _strideSpread;
        private bool _grounded;
        private bool _localContact;
        private readonly bool _bridgeLegs;
        private readonly bool _restoreLowStanceSupport;
        private readonly float _bridgePadding;
        // A jumping horse tilts the rider with its saddle. The drape works in the saddle's frame then
        // (as for a level horse): horizontal leg bands through a pitched rider stretch, and the
        // clearance pushed a rearing rider's robe panels up and out.
        private bool _saddled;
        private Matrix4x4 _saddle, _unsaddle;

        private readonly record struct Pattern(int PanelSide, float Length, float[] Mobility, int[] HemSamples);

        internal struct Band
        {
            public Vector2 Low, High;
            public Vector2 DiagonalLow, DiagonalHigh;
            public bool HasPoints;

            public void Include(Vector2 center, float radius, bool measureDiagonals = false)
            {
                Vector2 pad = new(radius);
                Low = HasPoints ? Vector2.Min(Low, center - pad) : center - pad;
                High = HasPoints ? Vector2.Max(High, center + pad) : center + pad;
                if (measureDiagonals)
                {
                    Vector2 diagonal = Diagonal(center);
                    DiagonalLow = HasPoints ? Vector2.Min(DiagonalLow, diagonal - pad) : diagonal - pad;
                    DiagonalHigh = HasPoints ? Vector2.Max(DiagonalHigh, diagonal + pad) : diagonal + pad;
                }
                HasPoints = true;
            }
        }

        private sealed class LegSupport
        {
            internal readonly Band[] Bands = new Band[BandCount];
            internal bool Ready;
            private Vector3 _thigh, _knee, _upper, _lower;
            private float _upperLengthSquared, _lowerLengthSquared;

            internal void SetSegments(Vector3 thigh, Vector3 knee, Vector3 ankle)
            {
                _thigh = thigh;
                _knee = knee;
                _upper = knee - thigh;
                _lower = ankle - knee;
                _upperLengthSquared = _upper.LengthSquared();
                _lowerLengthSquared = _lower.LengthSquared();
                Ready = true;
            }

            internal float DistanceSquared(Vector3 point) =>
                Math.Min(DistanceSquared(point, _thigh, _upper, _upperLengthSquared),
                    DistanceSquared(point, _knee, _lower, _lowerLengthSquared));

            private static float DistanceSquared(Vector3 point, Vector3 start, Vector3 segment, float lengthSquared)
            {
                float t = lengthSquared > 0 ? Math.Clamp(Vector3.Dot(point - start, segment) / lengthSquared, 0, 1) : 0;
                return Vector3.DistanceSquared(point, start + segment * t);
            }
        }

        internal FlowingGarmentFit() : this(BenchHemMode is "rest" or "balanced" || BenchContact is "local" or "bridge" or "adaptive" or "adaptive12" or "adaptive20",
            BenchContact is "bridge" or "adaptive" or "adaptive12" or "adaptive20",
            BenchContact is "adaptive" or "adaptive12" or "adaptive20",
            BenchContact switch { "adaptive12" => .012f, "adaptive20" => .020f, _ => LocalContactPadding }, UsePanelClearance,
            BenchSupportMode is "contour" or "hem" or "pose" or "ground",
            BenchSupportMode is "hem" or "pose" or "ground", BenchSupportMode is "pose" or "ground")
        {
        }

        internal FlowingGarmentFit(bool useLocalContact, bool bridgeLegs = false, bool restoreLowStanceSupport = false,
            float bridgePadding = LocalContactPadding, bool fitPanelClearance = false,
            bool measureSupportContour = false, bool preserveHemSupport = false, bool poseSupport = false)
        {
            _bridgeLegs = bridgeLegs;
            _restoreLowStanceSupport = restoreLowStanceSupport;
            _bridgePadding = bridgePadding;
            _fitPanelClearance = fitPanelClearance;
            _useMeasuredSupportContour = measureSupportContour;
            _preserveHemSupport = preserveHemSupport;
            _poseSupport = poseSupport;
            if (useLocalContact || fitPanelClearance)
            {
                _leftSupport = new LegSupport();
                _rightSupport = new LegSupport();
            }
        }

        internal static bool IsFlowingLayer(int layer) =>
            (Layer)layer is Layer.Robe or Layer.Skirt or Layer.Waist or Layer.Tunic;

        internal static bool IsSupportLayer(int layer) =>
            (Layer)layer is Layer.Pants or Layer.Legs or Layer.Shoes;

        internal bool Begin(Skeleton skeleton, Matrix4x4[] globals, float lift, Matrix4x4? saddle, bool grounded,
            bool running = false)
        {
            if (!skeleton.Index.TryGetValue("pelvis", out int pelvis) ||
                !skeleton.Index.TryGetValue("thigh_l", out int left) ||
                !skeleton.Index.TryGetValue("thigh_r", out int right) ||
                !Matrix4x4.Invert(skeleton.RestGlobal[pelvis], out Matrix4x4 inverse))
                return false;

            Array.Clear(_bands);
            _minimumSupportY = 0;
            _reclinedReach = 0;
            _restHip = (skeleton.RestGlobal[left].Translation + skeleton.RestGlobal[right].Translation) * .5f;
            Matrix4x4 posed = globals[pelvis];
            posed.Translation += new Vector3(0, lift, 0);
            Matrix4x4 motion = inverse * posed;
            _saddled = saddle is Matrix4x4 mount && Matrix4x4.Invert(mount, out _unsaddle);
            if (_saddled) _saddle = saddle.Value;
            _pelvisMotion = motion;
            _hip = Vector3.Transform(_restHip, motion);
            Vector2 axis = Horizontal(Vector3.TransformNormal(Vector3.UnitZ, motion));
            _forward = axis.LengthSquared() > .01f ? Vector2.Normalize(axis) : Vector2.UnitY;
            _grounded = grounded;
            _settle = grounded ? Smooth((_restHip.Y - _hip.Y - .08f) / .38f) : 0;
            float upright = MathF.Abs(motion.M22);
            _recline = _settle * Smooth((.85f - upright) / .45f);
            // A falling wearer can carry raised legs. Crossfade out vertical
            // hang as the pelvis tips, while the support-aligned drape fades in.
            _uprightHang = 1 - Smooth((.95f - upright) / .22f);
            _restHemResponse = BenchHemMode is "rest" or "balanced" && running && grounded && !_saddled
                ? _uprightHang * (1 - Smooth(_settle / .35f)) : 0;
            _strideSpread = 0;
            if (_fitPanelClearance && grounded && !_saddled &&
                skeleton.Index.TryGetValue("foot_l", out int panelLeft) &&
                skeleton.Index.TryGetValue("foot_r", out int panelRight))
            {
                float raised = MathF.Abs(globals[panelLeft].Translation.Y - globals[panelRight].Translation.Y);
                _strideSpread = running ? 1 : Smooth((raised - .18f) / .20f);
            }
            _runHemSweep = Vector2.Zero;
            if (RunHemSweepEnabled && running && grounded && !_saddled &&
                skeleton.Index.TryGetValue("foot_l", out int sweepLeft) &&
                skeleton.Index.TryGetValue("foot_r", out int sweepRight))
            {
                Vector3 footL = globals[sweepLeft].Translation + new Vector3(0, lift, 0);
                Vector3 footR = globals[sweepRight].Translation + new Vector3(0, lift, 0);
                Vector3 planted = footL.Y < footR.Y ? footL : footR;
                // A raised knee draws its side of a thigh-weighted skirt up.
                // The other panel has slack to spread along the planted step.
                float rising = Smooth((Math.Max(footL.Y, footR.Y) - planted.Y - .28f) / .22f);
                float groundedFoot = 1 - Smooth((planted.Y - .04f) / .14f);
                float fore = Smooth((Vector2.Dot(Horizontal(planted - _hip), _forward) + .07f) / .24f);
                float response = rising * groundedFoot * _uprightHang * (1 - Smooth(_settle / .35f));
                _runHemSweep = new Vector2(.22f * fore, .25f * (1 - fore)) * response;
            }
            _strideWake = 0;
            if (BenchHemMode is "1" or "balanced" && grounded && !_saddled &&
                skeleton.Index.TryGetValue("foot_l", out int wakeLeft) &&
                skeleton.Index.TryGetValue("foot_r", out int wakeRight))
            {
                Vector2 feet = Horizontal(globals[wakeLeft].Translation - globals[wakeRight].Translation);
                float stride = MathF.Abs(Vector2.Dot(feet, _forward));
                // Even when the feet pass close to one another, a running
                // garment still trails the moving wearer.
                float carry = running ? .12f : 0f;
                _strideWake = Math.Clamp(MathF.Max(carry, (stride - .16f) * .34f), 0, .16f) *
                    _uprightHang * (1 - Smooth(_settle / .35f));
            }
            if (_poseSupport && grounded && !_saddled &&
                skeleton.Index.TryGetValue("foot_l", out int groundLeft) &&
                skeleton.Index.TryGetValue("foot_r", out int groundRight))
            {
                Vector3 feet = (globals[groundLeft].Translation + globals[groundRight].Translation) * .5f;
                float extension = Horizontal(feet - _hip).Length();
                // A falling pelvis can remain partly upright while the legs
                // already extend along the ground.
                float legRecline = Smooth((extension - .32f) / .36f);
                _recline = Math.Max(_recline, _settle * legRecline);
            }
            if (_recline > 0)
            {
                Array.Clear(_reclinedBands);
                Vector2 direction = -Horizontal(Vector3.TransformNormal(Vector3.UnitY, motion));
                if (skeleton.Index.TryGetValue("foot_l", out int footL) &&
                    skeleton.Index.TryGetValue("foot_r", out int footR))
                {
                    Vector2 ankles = Horizontal((globals[footL].Translation + globals[footR].Translation) * .5f - _hip);
                    if (ankles.LengthSquared() > .016f)
                        direction = ankles;
                }
                _along = direction.LengthSquared() > .01f ? Vector2.Normalize(direction) : _forward;
                Vector2 side = new(_along.Y, -_along.X);
                _across = Vector2.Dot(side, Rotate(Vector2.UnitX)) < 0 ? -side : side;
            }

            // Bare legs still support cloth when the outfit has no pants or boots.
            _localContact = _leftSupport != null && grounded && !_saddled &&
                (BenchHemMode is not ("rest" or "balanced") || _restHemResponse > 0);
            if (_localContact)
            {
                _leftSupport.Ready = _rightSupport.Ready = false;
                Array.Clear(_leftSupport.Bands);
                Array.Clear(_rightSupport.Bands);
            }
            AddLeg(skeleton, globals, "calf_l", "foot_l", left, lift, _localContact ? _leftSupport : null);
            AddLeg(skeleton, globals, "calf_r", "foot_r", right, lift, _localContact ? _rightSupport : null);
            _localContact = _localContact && _leftSupport.Ready && _rightSupport.Ready;
            return true;
        }

        private void AddLeg(Skeleton skeleton, Matrix4x4[] globals, string kneeName, string footName,
            int thigh, float lift, LegSupport support)
        {
            if (!skeleton.Index.TryGetValue(kneeName, out int knee) || !skeleton.Index.TryGetValue(footName, out int foot))
                return;
            Vector3 Joint(int index) => globals[index].Translation + new Vector3(0, lift, 0);
            Vector3 upper = Joint(thigh), middle = Joint(knee), ankle = Joint(foot);
            support?.SetSegments(upper, middle, ankle);
            for (int i = 0; i <= 6; i++)
            {
                float t = i / 6f;
                Include(Vector3.Lerp(upper, middle, t), float.Lerp(.096f, .071f, t), support);
                Include(Vector3.Lerp(middle, ankle, t), float.Lerp(.071f, .051f, t), support);
            }
        }

        internal void AddSupport(ReadOnlySpan<Vector3> positions)
        {
            foreach (Vector3 point in positions)
            {
                LegSupport support = null;
                if (_localContact && point.Y <= _hip.Y + .23f)
                {
                    // The captured outer surfaces have already been posed, so
                    // classify against each full leg even when the feet cross.
                    support = _leftSupport.DistanceSquared(point) <= _rightSupport.DistanceSquared(point)
                        ? _leftSupport : _rightSupport;
                }
                Include(_saddled ? Vector3.Transform(point, _unsaddle) : point, 0, support);
            }
        }

        private void Include(Vector3 point, float radius, LegSupport support)
        {
            if (!float.IsFinite(point.Y))
                return;
            _minimumSupportY = Math.Min(_minimumSupportY, point.Y - radius);
            Vector2 centre = Horizontal(point);
            if (point.Y <= _hip.Y + .23f)
            {
                int low = BandIndex(point.Y - radius, GroundBandOffset);
                int high = BandIndex(point.Y + radius, GroundBandOffset);
                for (int i = low; i <= high; i++)
                {
                    _bands[i].Include(centre, radius, _useMeasuredSupportContour);
                    if (support != null)
                        support.Bands[i].Include(centre, radius);
                }
            }
            if (_recline > 0)
            {
                Vector2 local = centre - Horizontal(_hip);
                float along = Vector2.Dot(local, _along);
                if (along + radius < -.08f) return;
                float across = Vector2.Dot(local, _across);
                Vector2 section = new(across, point.Y);
                int low = BandIndex(along - radius, .08f), high = BandIndex(along + radius, .08f);
                for (int i = low; i <= high; i++)
                    _reclinedBands[i].Include(section, radius);
                _reclinedReach = Math.Max(_reclinedReach, along + radius);
            }
        }

        private static int BandIndex(float value, float offset) =>
            Math.Clamp((int)MathF.Floor((value + offset) / BandHeight), 0, BandCount - 1);

        private static Band SampleBand(Band[] bands, float value, float offset, bool measureDiagonals = false)
        {
            float sample = Math.Clamp((value + offset) / BandHeight - .5f, 0, BandCount - 1);
            int index = (int)sample;
            Band a = bands[index], b = bands[Math.Min(index + 1, BandCount - 1)];
            if (!a.HasPoints) return b;
            if (!b.HasPoints) return a;
            float blend = sample - index;
            return new Band
            {
                HasPoints = true,
                Low = Vector2.Lerp(a.Low, b.Low, blend),
                High = Vector2.Lerp(a.High, b.High, blend),
                DiagonalLow = measureDiagonals ? Vector2.Lerp(a.DiagonalLow, b.DiagonalLow, blend) : default,
                DiagonalHigh = measureDiagonals ? Vector2.Lerp(a.DiagonalHigh, b.DiagonalHigh, blend) : default
            };
        }

        internal bool Accepts(CpuSkinnedMesh mesh, int layer)
        {
            if ((Layer)layer is Layer.Robe or Layer.Skirt)
                return true;
            if ((Layer)layer is not (Layer.Tunic or Layer.Waist))
                return false;
            return GetPattern(mesh).PanelSide != 0;
        }

        private Pattern GetPattern(CpuSkinnedMesh mesh)
        {
            var key = (mesh, _restHip);
            if (_patterns.TryGetValue(key, out Pattern pattern))
                return pattern;

            float[] mobility = new float[mesh.VertexCount];
            float length = 0;
            // Long one-sided panels also drape. The minimum length and single
            // side distinguish apron-like cloth from belts and torso tunics.
            int front = 0, back = 0;
            int[] hemSamples = _fitPanelClearance ? new int[8] : Array.Empty<int>();
            Array.Fill(hemSamples, -1);
            for (int i = 0; i < mesh.VertexCount; i++)
            {
                Vector3 p = mesh.Positions[i];
                if (p.Y >= _restHip.Y + .025f) continue;
                if (ArmOwned(mesh, i)) continue;
                mobility[i] = Smooth((_restHip.Y + .025f - p.Y) / .24f);
                length = Math.Max(length, _restHip.Y - p.Y);
                if (p.Y >= _restHip.Y - .19f) continue;
                if (hemSamples.Length > 0)
                {
                    // Cache one low vertex per sector so a fold on a single leg can
                    // be distinguished from the entire garment moving vertically.
                    float angle = MathF.Atan2(p.Z - _restHip.Z, p.X - _restHip.X);
                    int sector = (int)((angle + MathF.PI) * (4 / MathF.PI)) & 7;
                    if (hemSamples[sector] < 0 || p.Y < mesh.Positions[hemSamples[sector]].Y)
                        hemSamples[sector] = i;
                }
                if (p.Z > _restHip.Z + .025f) front++;
                if (p.Z < _restHip.Z - .025f) back++;
            }
            int side = Math.Max(front, back) >= 8 && Math.Min(front, back) * 5 < Math.Max(front, back)
                ? (front > back ? 1 : -1)
                : 0;
            return _patterns[key] = new Pattern(side, length, mobility, hemSamples);
        }

        private static float HemTilt(Pattern pattern, Vector3[] bind, Vector3[] pose)
        {
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            foreach (int i in pattern.HemSamples)
            {
                if (i < 0) continue;
                float offset = pose[i].Y - bind[i].Y;
                low = Math.Min(low, offset);
                high = Math.Max(high, offset);
            }
            return Smooth(((high - low) / pattern.Length - .16f) / .34f);
        }

        internal void Fit(CpuSkinnedMesh mesh, Vector3[] positions, Vector3[] normals, int layer)
        {
            if (!_saddled)
            {
                FitFrame(mesh, positions, normals, layer);
                return;
            }
            for (int i = 0; i < mesh.VertexCount; i++)
            {
                positions[i] = Vector3.Transform(positions[i], _unsaddle);
                normals[i] = Vector3.TransformNormal(normals[i], _unsaddle);
            }
            FitFrame(mesh, positions, normals, layer);
            for (int i = 0; i < mesh.VertexCount; i++)
            {
                positions[i] = Vector3.Transform(positions[i], _saddle);
                normals[i] = Vector3.TransformNormal(normals[i], _saddle);
            }
        }

        private void FitFrame(CpuSkinnedMesh mesh, Vector3[] positions, Vector3[] normals, int layer)
        {
            Vector2 hip = Horizontal(_hip);
            bool openPanel = (Layer)layer is Layer.Waist or Layer.Tunic;
            float floor = Math.Clamp(_minimumSupportY, -.32f, 0f) + .012f;
            Pattern pattern = GetPattern(mesh);
            float length = !openPanel ? pattern.Length : 0;
            float wake = _strideWake * Smooth((length - .42f) / .26f);
            Vector2 sweep = _runHemSweep * Smooth((length - .55f) / .25f);
            float shortDrape = BenchHemMode == "balanced" ? 1 - Smooth((length - .42f) / .27f) : 1;
            float restResponse = _restHemResponse * shortDrape;
            bool fitPanel = _fitPanelClearance && length > .20f && _localContact;
            float tilt = fitPanel ? HemTilt(pattern, mesh.Positions, positions) * _uprightHang : 0;
            float preserveFan = fitPanel ? Smooth((length - .4f) / .35f) * _strideSpread : 0;
            float sideRelease = fitPanel && (Layer)layer is Layer.Robe or Layer.Skirt
                ? mesh.SkirtSideRelease * _uprightHang * (1 - Smooth(_settle / .35f)) * (1 - .72f * preserveFan)
                : 0;
            // A low, still-upright pelvis puts the leg supports nearly across
            // the cloth. Restore support gradually as the wearer goes down.
            float lowStance = _restoreLowStanceSupport ? Smooth(_settle / .35f) * _uprightHang : 0;
            bool changed = false;

            for (int i = 0; i < mesh.VertexCount; i++)
            {
                Vector3 bind = mesh.Positions[i];
                float mobility = pattern.Mobility[i];
                if (mobility <= 0) continue;

                Vector3 original = positions[i];
                Vector2 spoke = Rotate(Horizontal(bind - _restHip));
                float restRadius = spoke.Length();
                if (!(restRadius > .025f)) continue;
                Vector2 direction = spoke / restRadius;
                float drop = Math.Max(0, original.Y - (_hip.Y + bind.Y - _restHip.Y));
                float hang = _grounded ? mobility * _uprightHang * (.27f + .68f * _settle) * Smooth(drop / .25f) : 0;
                if (openPanel) hang *= .45f;
                float y = float.Lerp(original.Y, original.Y - drop, hang);
                if (_grounded)
                    y = Math.Max(y, float.Lerp(original.Y, floor, mobility));

                Vector2 point = Horizontal(original);
                // Start with the skinned surface. Only lifted cloth and the
                // sectors required for clearance move towards the proxy.
                if (!openPanel)
                    point = Vector2.Lerp(point, hip + spoke, hang * .70f);
                if (sweep != Vector2.Zero)
                {
                    // Spread the unsupported edge when the opposite foot lifts.
                    // Keep the existing panel height and leave the waist pinned.
                    float lowerPanel = Smooth((_restHip.Y - bind.Y - .35f * length) / (.54f * length));
                    float longitudinal = Vector2.Dot(direction, _forward);
                    float extension = sweep.X * Smooth(longitudinal) - sweep.Y * Smooth(-longitudinal);
                    point += _forward * (lowerPanel * extension);
                }
                if (wake > 0)
                {
                    float low = Smooth((_restHip.Y - bind.Y - length * .48f) / (length * .47f));
                    float rear = Smooth(-Vector2.Dot(direction, _forward));
                    point -= _forward * (wake * low * rear);
                }
                if (length > 0 && restResponse > 0)
                {
                    float low = Smooth((_restHip.Y - bind.Y - length * .45f) / (length * .45f));
                    float restore = restResponse * low * mobility;
                    point = Vector2.Lerp(point, hip + spoke, restore);
                    if (BenchHemMode == "balanced")
                        y = float.Lerp(y, Math.Max(floor, _hip.Y + bind.Y - _restHip.Y), .65f * restore);
                }
                Band band = SampleBand(_bands, y, GroundBandOffset, _useMeasuredSupportContour);
                if (fitPanel && band.HasPoints)
                    point = FitClosedPanel(point, direction, hip, ref y, band, bind.Y, length, mobility, floor, tilt, preserveFan, sideRelease);
                else if (band.HasPoints && openPanel)
                    point = ClearPanel(point, band, pattern.PanelSide, mobility);
                else if (_localContact && !openPanel && !_fitPanelClearance)
                {
                    Band left = SampleBand(_leftSupport.Bands, y, GroundBandOffset);
                    Band right = SampleBand(_rightSupport.Bands, y, GroundBandOffset);
                    Vector2 local = ClearLegContact(point, direction, left, right, mobility);
                    float combined = BenchHemMode == "balanced" ? 1 - restResponse * .6f : lowStance;
                    point = combined > 0 && band.HasPoints
                        ? Vector2.Lerp(local, ClearCombinedContact(point, direction, hip, band, mobility), combined)
                        : local;
                }
                else if (band.HasPoints)
                    point = ClearCombinedContact(point, direction, hip, band, mobility);

                Vector3 next = new(point.X, y, point.Y);
                if (length > 0 && _recline > 0 && _reclinedReach > .05f)
                    next = Vector3.Lerp(next, ReclinedPoint(bind, length, floor), _recline * mobility);
                if (Vector3.DistanceSquared(next, original) <= 1e-10f) continue;
                if (!changed)
                {
                    if (_oldNormals.Length < mesh.VertexCount)
                    {
                        _oldNormals = new Vector3[mesh.VertexCount];
                        _newNormals = new Vector3[mesh.VertexCount];
                    }
                    SeatedClothGeometry.Accumulate(positions, mesh.Indices, _oldNormals, mesh.VertexCount);
                    changed = true;
                }
                positions[i] = next;
            }
            if (!changed) return;
            SeatedClothGeometry.Accumulate(positions, mesh.Indices, _newNormals, mesh.VertexCount);
            SeatedClothGeometry.TransportNormals(normals, _oldNormals, _newNormals, mesh.VertexCount);
        }

        private Vector2 FitClosedPanel(Vector2 point, Vector2 direction, Vector2 hip, ref float y, Band band,
            float bindY, float length, float mobility, float floor, float tilt, float preserveFan, float sideRelease)
        {
            Band left = SampleBand(_leftSupport.Bands, y, GroundBandOffset);
            Band right = SampleBand(_rightSupport.Bands, y, GroundBandOffset);
            bool needsLocalContact = true;
            float depth = Math.Clamp((_restHip.Y - bindY) / length, 0, 1);
            if (_recline < .01f)
            {
                // Take up slack only outside both leg sections. Leave a margin
                // for cloth between sample rows and the thickness of footwear.
                float slack = Math.Min(LegClearance(left, point), LegClearance(right, point));
                float trim = Math.Clamp(slack - .035f, 0, .055f) * mobility;
                if (trim > 0)
                {
                    float bearing = Vector2.Dot(direction, _forward);
                    point -= (direction - _forward * (bearing * preserveFan * depth)) * trim;
                }
                if (tilt > 0 && depth > .4f)
                {
                    float restore = .62f * tilt * Smooth((depth - .4f) / .5f);
                    y = float.Lerp(y, Math.Max(floor, _hip.Y + bindY - _restHip.Y), restore);
                    band = SampleBand(_bands, y, GroundBandOffset, _useMeasuredSupportContour);
                    left = SampleBand(_leftSupport.Bands, y, GroundBandOffset);
                    right = SampleBand(_rightSupport.Bands, y, GroundBandOffset);
                }
                else if (slack > .035f)
                {
                    // The trim leaves at least 35 mm of clearance in these same sections.
                    needsLocalContact = false;
                }
            }

            Vector2 local = needsLocalContact ? ClearLegContact(point, direction, left, right, mobility) : point;
            if (!band.HasPoints) return local;

            // A single ellipse enclosing both striding legs can have empty
            // corners. Release the unsupported part of that push, most
            // strongly where the hem has tipped onto a thigh.
            Vector2 outer = ClearCombinedContact(point, direction, hip, band, mobility);
            if (_useMeasuredSupportContour && _recline < .01f)
            {
                Vector2 contact = point + direction * (Math.Min(ContourExit(band, point, direction, ContactPadding), .28f) * mobility);
                // The hem is a free cloth edge and can drape beyond its nearest
                // support. Keep that reach while taking out mid-panel bulk.
                float hem = Smooth((depth - .35f) / .50f);
                if (BenchSupportMode == "pose")
                    hem *= MathF.Abs(Vector2.Dot(direction, _forward));
                float contour = _preserveHemSupport ? 1 - hem : 1;
                outer = Vector2.Lerp(outer, contact, contour);
            }
            float unsupported = (outer - local).Length();
            float combined = 1 - (1 - _settle) * (.30f + .60f * tilt) *
                Smooth((unsupported - .04f) / .12f);
            Vector2 panel = Vector2.Lerp(local, outer, combined);
            if (sideRelease <= 0 || !left.HasPoints || !right.HasPoints)
                return panel;
            // The ellipse around both legs adds volume even outside the thighs.
            // Release only its excess at the sides. Keep boot clearance, stride
            // length and the contact correction for each individual leg.
            return ReleaseSides(panel, local, direction, _forward, depth, sideRelease);
        }

        internal static Vector2 ReleaseSides(Vector2 panel, Vector2 local, Vector2 direction,
            Vector2 forward, float depth, float strength)
        {
            Vector2 side = new(forward.Y, -forward.X);
            float bearing = Vector2.Dot(side, direction);
            float outward = Vector2.Dot(panel - local, side) * MathF.Sign(bearing);
            if (outward <= 0) return panel;
            float taper = Smooth((MathF.Abs(bearing) - .35f) / .48f) * (1 - Smooth((depth - .58f) / .35f));
            return panel - side * (MathF.Sign(bearing) * taper * Math.Min(.046f, outward * strength));
        }

        private static Vector2 Diagonal(Vector2 value) =>
            new Vector2(value.X + value.Y, value.X - value.Y) * .70710678f;

        // An eight-plane section encloses the measured legs and outfit without
        // filling both diagonal corners of their axis-aligned bounds. Only cloth
        // inside that section needs an outward contact correction.
        internal static float ContourExit(Band band, Vector2 point, Vector2 direction, float padding)
        {
            if (!band.HasPoints) return 0;
            Vector2 pad = new(padding);
            Vector2 diagonal = Diagonal(point);
            Vector2 diagonalRay = Diagonal(direction);
            Vector2 low = band.Low - pad, high = band.High + pad;
            Vector2 diagonalLow = band.DiagonalLow - pad, diagonalHigh = band.DiagonalHigh + pad;
            if (point.X < low.X || point.X > high.X || point.Y < low.Y || point.Y > high.Y ||
                diagonal.X < diagonalLow.X || diagonal.X > diagonalHigh.X ||
                diagonal.Y < diagonalLow.Y || diagonal.Y > diagonalHigh.Y)
                return 0;

            float axialExit = Math.Min(StripInterval(point.X, direction.X, low.X, high.X).Exit,
                StripInterval(point.Y, direction.Y, low.Y, high.Y).Exit);
            float diagonalExit = Math.Min(StripInterval(diagonal.X, diagonalRay.X, diagonalLow.X, diagonalHigh.X).Exit,
                StripInterval(diagonal.Y, diagonalRay.Y, diagonalLow.Y, diagonalHigh.Y).Exit);
            return Math.Min(axialExit, diagonalExit);
        }

        private static Vector2 ClearCombinedContact(Vector2 point, Vector2 direction, Vector2 hip,
            Band band, float mobility)
        {
            Vector2 center = (band.Low + band.High) * .5f;
            Vector2 radius = (band.High - band.Low) * .71f + new Vector2(ContactPadding);
            float reach = 1f / (direction / radius).Length();
            Vector2 outer = center + direction * reach;
            float contact = Vector2.Dot(outer - point, direction);
            if (contact > 0)
            {
                point += direction * (Math.Min(contact, .28f) * mobility);
                Vector2 lateral = center - hip;
                lateral -= direction * Vector2.Dot(direction, lateral);
                point += lateral * (.42f * mobility * Smooth(contact / .14f));
            }
            return point;
        }

        private Vector2 ClearLegContact(Vector2 point, Vector2 direction, Band leftBand, Band rightBand, float mobility)
        {
            if (_bridgeLegs && leftBand.HasPoints && rightBand.HasPoints)
            {
                float bridgedExit = BridgedExit(
                    (leftBand.Low + leftBand.High) * .5f, (rightBand.Low + rightBand.High) * .5f,
                    Vector2.Max(leftBand.High - leftBand.Low, rightBand.High - rightBand.Low) * .5f +
                        new Vector2(_bridgePadding), point, direction);
                return point + direction * (Math.Min(bridgedExit, .28f) * mobility);
            }
            // Work with a union instead of spanning the space between the legs.
            // Only push out of the connected part of the union touching this vertex.
            var left = ContactInterval(leftBand, point, direction);
            var right = ContactInterval(rightBand, point, direction);
            float exit = Math.Max(left.Entry <= 0 ? left.Exit : 0, right.Entry <= 0 ? right.Exit : 0);
            if (exit <= 0)
                return point;
            if (left.Entry <= exit)
                exit = Math.Max(exit, left.Exit);
            if (right.Entry <= exit)
                exit = Math.Max(exit, right.Exit);
            return point + direction * (Math.Min(exit, .28f) * mobility);
        }

        private static float LegClearance(Band band, Vector2 point)
        {
            if (!band.HasPoints) return float.PositiveInfinity;
            Vector2 center = (band.Low + band.High) * .5f;
            Vector2 radii = (band.High - band.Low) * .5f + new Vector2(LocalContactPadding);
            // Inscribed-circle distance in the scaled ellipse is a conservative
            // lower bound on the distance to this support in metres.
            return (((point - center) / radii).Length() - 1) * Math.Min(radii.X, radii.Y);
        }

        // The capsule bridges the two leg sections without inflating the
        // unused corners of their combined bounds. Distances along the scaled
        // ray still measure metres along the original direction.
        internal static float BridgedExit(Vector2 left, Vector2 right, Vector2 radius,
            Vector2 point, Vector2 direction)
        {
            Vector2 segment = (right - left) / radius;
            Vector2 offset = (point - left) / radius;
            Vector2 ray = direction / radius;
            float length = segment.Length();
            if (length <= 1e-5f)
                return offset.LengthSquared() <= 1 ? DiskInterval(offset, ray).Exit : 0;

            Vector2 axis = segment / length;
            Vector2 normal = new(-axis.Y, axis.X);
            Vector2 position = new(Vector2.Dot(offset, axis), Vector2.Dot(offset, normal));
            Vector2 velocity = new(Vector2.Dot(ray, axis), Vector2.Dot(ray, normal));
            Vector2 closest = new(Math.Clamp(position.X, 0, length), 0);
            if (Vector2.DistanceSquared(position, closest) > 1)
                return 0;

            float exit = Math.Max(0, Math.Max(DiskInterval(offset, ray).Exit, DiskInterval(offset - segment, ray).Exit));
            var along = StripInterval(position.X, velocity.X, 0, length);
            var across = StripInterval(position.Y, velocity.Y, -1, 1);
            float stripExit = Math.Min(along.Exit, across.Exit);
            if (stripExit >= Math.Max(along.Entry, across.Entry))
                exit = Math.Max(exit, stripExit);
            return exit;
        }

        private static (float Entry, float Exit) StripInterval(float point, float ray, float low, float high)
        {
            if (MathF.Abs(ray) < 1e-5f)
                return point >= low && point <= high ? (float.NegativeInfinity, float.PositiveInfinity)
                    : (float.PositiveInfinity, float.NegativeInfinity);
            float start = (low - point) / ray, end = (high - point) / ray;
            return (Math.Min(start, end), Math.Max(start, end));
        }

        private static (float Entry, float Exit) ContactInterval(Band band, Vector2 point, Vector2 direction)
        {
            if (!band.HasPoints)
                return (float.PositiveInfinity, 0);
            Vector2 center = (band.Low + band.High) * .5f;
            Vector2 radius = (band.High - band.Low) * .5f + new Vector2(LocalContactPadding);
            return DiskInterval((point - center) / radius, direction / radius);
        }

        private static (float Entry, float Exit) DiskInterval(Vector2 offset, Vector2 ray)
        {
            float a = ray.LengthSquared();
            float b = Vector2.Dot(offset, ray);
            float discriminant = b * b - a * (offset.LengthSquared() - 1);
            if (discriminant < 0)
                return (float.PositiveInfinity, 0);
            float root = MathF.Sqrt(discriminant);
            return ((-b - root) / a, (-b + root) / a);
        }

        private Vector2 ClearPanel(Vector2 point, Band band, int panelSide, float mobility)
        {
            Vector2 outward = panelSide * _forward, tangent = new(outward.Y, -outward.X);
            Vector2 center = (band.Low + band.High) * .5f;
            Vector2 extent = (band.High - band.Low) * .5f;
            Vector2 local = point - center;
            float panelWidth = Vector2.Dot(Vector2.Abs(tangent), extent) + ContactPadding;
            float edge = Smooth((panelWidth - MathF.Abs(Vector2.Dot(local, tangent))) / .04f);
            float contact = Vector2.Dot(Vector2.Abs(outward), extent) + ContactPadding - Vector2.Dot(local, outward);
            return point + outward * (Math.Clamp(contact, 0, .065f) * edge * mobility);
        }

        private Vector3 ReclinedPoint(Vector3 bind, float length, float floor)
        {
            float depth = Math.Max(0, _restHip.Y - bind.Y);
            float reach = Math.Clamp(_reclinedReach + .045f, length * .73f, length * 1.12f);
            float along = depth * reach / length;
            Vector3 radial = Vector3.TransformNormal(new Vector3(bind.X - _restHip.X, 0, bind.Z - _restHip.Z), _pelvisMotion);
            // When the pelvis tips, front and back panels project different
            // distances along the floor. Preserve that component of the bind
            // ring before sampling the supporting leg section.
            if (_poseSupport)
                along += Smooth((length - .40f) / .30f) * Vector2.Dot(Horizontal(radial), _along);
            float side = Vector2.Dot(Horizontal(radial), _across);
            float radialLength = Math.Max(.025f, radial.Length());
            float cosine = Math.Clamp(side / radialLength, -1, 1);
            float topSide = radial.Y / radialLength;
            float y = Math.Max(floor, _hip.Y + radial.Y);
            Band band = SampleBand(_reclinedBands, along, .08f);
            if (band.HasPoints)
            {
                float center = (band.Low.X + band.High.X) * .5f;
                float supportWidth = (band.High.X - band.Low.X) * .5f + ContactPadding;
                float width = _poseSupport
                    ? Math.Max(Math.Abs(side), supportWidth)
                    : Math.Max(radialLength, (band.High.X - band.Low.X) * .66f + ContactPadding);
                side = center + cosine * width;
                float top = band.High.Y + ContactPadding;
                float bottom = Math.Max(floor, band.Low.Y - .015f);
                float middle = float.Lerp(bottom, top, .55f);
                if (_poseSupport && topSide >= 0)
                {
                    // Span neighboring supported sections instead of following
                    // a deep trough between the knee and ankle.
                    Band near = SampleBand(_reclinedBands, along - BandHeight, .08f);
                    Band far = SampleBand(_reclinedBands, along + BandHeight, .08f);
                    if (near.HasPoints && far.HasPoints)
                        top = Math.Max(top, (near.High.Y + far.High.Y) * .5f + ContactPadding);
                    middle = float.Lerp(bottom, top, .72f);
                }
                y = topSide >= 0
                    ? float.Lerp(middle, top, Smooth(topSide * 1.65f))
                    : float.Lerp(middle, bottom, Smooth(-topSide * 1.65f));
            }
            else if (_poseSupport && along > _reclinedReach)
            {
                // Cloth extending past the foot has no supporting section.
                y = float.Lerp(y, floor, Smooth((along - _reclinedReach) / .12f));
            }
            Vector2 point = Horizontal(_hip) + _along * along + _across * side;
            return new Vector3(point.X, y, point.Y);
        }

        private Vector2 Rotate(Vector2 v) =>
            new(v.X * _forward.Y + v.Y * _forward.X, v.Y * _forward.Y - v.X * _forward.X);

        private static Vector2 Horizontal(Vector3 p) => new(p.X, p.Z);

        private static float Smooth(float t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }

        private static bool ArmOwned(CpuSkinnedMesh mesh, int vertex)
        {
            float ownership = 0;
            int offset = vertex * mesh.Influences;
            for (int i = 0; i < mesh.Influences; i++)
            {
                float weight = mesh.Weights[offset + i];
                if (weight <= 0) continue;
                string joint = mesh.JointNames[mesh.Joints[offset + i]];
                if (joint.StartsWith("upperarm_", StringComparison.Ordinal) ||
                    joint.StartsWith("lowerarm_", StringComparison.Ordinal) ||
                    joint.StartsWith("hand_", StringComparison.Ordinal) ||
                    joint.StartsWith("clavicle_", StringComparison.Ordinal))
                    ownership += weight;
            }
            return ownership > .33f;
        }
    }
}
