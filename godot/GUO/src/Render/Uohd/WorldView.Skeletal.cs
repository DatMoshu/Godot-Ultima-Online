// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using GUO.Configuration;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Renderer.Uohd.Skeletal;
using Matrix = System.Numerics.Matrix4x4;
using Point3 = System.Numerics.Vector3;
using Clip = GUO.Renderer.Uohd.Skeletal.AnimationClip;
using Uohd.Ships;
using JumpWire = Uohd.Physics.JumpWire;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    private readonly record struct Garment(GltfModel Model, int Layer, ushort Hue, bool Partial, bool Upright);
    private readonly List<Garment> _outfit = new();
    private readonly EquipmentCoverage _coverage = new();
    private readonly Dictionary<(Texture2D Texture, bool Emitter), WorldSurface> _skins = new();
    private readonly Dictionary<CpuBaseColorTexture, ImageTexture> _atlases = new();
    private readonly HashSet<GltfModel> _invalid = new();
    private ImageTexture _white;
    private bool _useModels;
    private int _modelCount, _gearCount;
    private Matrix[] _locals = [], _globals = [], _own = [], _joints = [];
    private Point3[] _positions = [], _directions = [];
    private float[] _inset = [];
    private readonly GarmentCoverage _anatomy = new();
    private readonly PosedInsetSurface _posedSurface = new();
    private float[] _poseInset = [];
    private int _artDirection;
    private float _seatLift;
    private readonly Dictionary<uint, Stride> _strides = new();
    private readonly record struct Stride(Vector3 Position, float Phase, int Seen);

    private int _characterPackRevision;

    private void BeginModels()
    {
        int revision = CharacterPack.Revision;
        if (revision != _characterPackRevision)
        {
            DisposeModels();
            _characterPackRevision = revision;
        }
        _modelCount = _gearCount = 0;
        foreach (var surface in _skins.Values) surface.Reset();
        _useModels = ProfileManager.CurrentProfile.UohdMobileModels;
        if (!_useModels || _white != null) return;
        UohdAssets.Retry(UohdAssets.CharactersName);
        GltfAssetManager.Warn = message => UohdAssets.Reject(UohdAssets.CharactersName, message);
        GltfAssetManager.Root = UohdAssets.Characters;
        using var white = Image.CreateFromData(1, 1, false, Image.Format.Rgba8, [255, 255, 255, 255]);
        _white = ImageTexture.CreateFromImage(white);
    }

    private void FinishModels(ref float nearest, ref GameObject hit)
    {
        foreach (var surface in _skins.Values)
        {
            surface.Upload(_target);
            if (surface.Count > 0) surface.Pick(_origin - _target, _ray, ref nearest, ref hit);
        }
    }

    private void RetireModels()
    {
        _pixels.Retire(_frame);
        _unused.Clear();
        foreach (var (key, surface) in _skins)
            if (surface.Count == 0) _unused.Add(key.Texture);
            else _live.Add(key.Texture);
        foreach (var texture in _unused)
        {
            _skins.Remove((texture, false), out var surface);
            surface.Dispose();
        }
        foreach (var (source, texture) in _atlases)
            if (!_live.Contains(texture)) { texture.Dispose(); _atlases.Remove(source); }
        foreach (var (serial, state) in _strides)
            if (state.Seen != _frame) _strides.Remove(serial);
        foreach (var (serial, state) in _seats)
            if (state.Seen != _frame) _seats.Remove(serial);
    }

    private void DisposeModels()
    {
        foreach (var surface in _skins.Values) surface.Dispose();
        foreach (var texture in _atlases.Values) texture.Dispose();
        _white?.Dispose();
        if (_white != null) GltfAssetManager.Root = null;
        _white = null;
        _skins.Clear();
        _atlases.Clear();
        _invalid.Clear();
        _outfit.Clear();
    }

    private Texture2D Atlas(CpuSkinnedMesh mesh)
    {
        var texture = mesh.BaseColorTexture;
        if (texture == null) return _white;
        if (_atlases.TryGetValue(texture, out var atlas)) return atlas;
        using var image = new Image();
        var bytes = texture.Bytes;
        if (!UohdAssets.ImageFits(bytes, 1024) || texture.Specular != null && !UohdAssets.ImageFits(texture.Specular, 1024))
            throw new InvalidDataException("Mobile images must be PNG or JPEG, at most 1024 pixels a side");
        var status = bytes.Length > 0 && bytes[0] == 0xff
            ? image.LoadJpgFromBuffer(bytes) : image.LoadPngFromBuffer(bytes);
        if (status != Error.Ok || image.GetWidth() > 1024 || image.GetHeight() > 1024)
            throw new InvalidDataException("Invalid mobile atlas");
        image.Convert(Image.Format.Rgba8);
        var rgba = image.GetData();
        texture.ApplyPalette(rgba);
        if (texture.Specular != null)
        {
            using var finish = new Image();
            if (finish.LoadPngFromBuffer(texture.Specular) != Error.Ok || finish.GetWidth() > 1024 || finish.GetHeight() > 1024)
                throw new InvalidDataException("Invalid mobile finish map");
            finish.Convert(Image.Format.Rgba8);
            finish.Resize(image.GetWidth(), image.GetHeight(), Image.Interpolation.Bilinear);
            var mask = finish.GetData();
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = mask[i];
        }
        image.SetData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, rgba);
        return _atlases[texture] = ImageTexture.CreateFromImage(image);
    }

    private bool Ready(GltfModel model)
    {
        if (model == null || model.Meshes.Count == 0 || _invalid.Contains(model)) return false;
        try
        {
            foreach (var mesh in model.Meshes) Atlas(mesh);
        }
        catch (InvalidDataException ex)
        {
            _invalid.Add(model);
            GD.PushWarning($"[UOHD] Skipping {model.Path}. {ex.Message}");
            return false;
        }
        return true;
    }

    // Resolve everything before submitting any triangles. A missing sleeve, clip
    // or mount must leave a complete sprite, including its original equipment.
    internal bool TryDrawModel(Mobile mobile, byte action, ushort highlight)
    {
        if (!_useModels) return false;
        GltfModel body, mount = null;
        byte mountAction = 0;
        ushort mountId = 0;
        Item saddle = mobile.IsMounted ? mobile.FindItemByLayer(Layer.Mount) : null;
        Clip clip;
        float danceFrame;
        int facing;
        bool aboard = _deck.TryGetValue(mobile, out var deck);
        var track = aboard ? mobile.World.Ships.Find(mobile is Crew crew ? crew.Helm : mobile) : null;
        float viewYaw = _yaw - Mathf.RadToDeg(track?.Yaw ?? 0);
        bool jumping = mobile.TryGetJumpFrame(out byte jumpAction, out byte jump);
        try
        {
            if (!GltfAssetManager.HasBody(mobile.Graphic)) return false;
            body = GltfAssetManager.GetBody(mobile.Graphic);
            if (!Ready(body)) return false;
            action = body.CreatureAction(action, mobile.IsRunning, mobile.AnimationFromServer);
            bool dancing = mobile.TryGetDanceFrame(out byte dance, out danceFrame);
            if (dancing) action = dance;
            if (jumping && saddle == null && body.Clips.ContainsKey(jumpAction)) action = jumpAction;
            facing = ResolveSeat(mobile, body, track);
            if (dancing) facing = mobile.DanceFacing;
            if (jumping) facing = mobile.JumpFacing;
            if (Resting) action = 4;
            _artDirection = (facing + (int)MathF.Round(_pivot) - 6 - (int)MathF.Round((viewYaw - 45) / 22.5f)) & 15;
            if (!Dress(mobile, ref body, action) || !body.Clips.TryGetValue(action, out clip) || clip.FrameCount < 1) return false;
            _anatomy.Configure(mobile.IsHuman && _outfit.Count != 0);
            if (saddle != null)
            {
                if (!Mounts.TryGetRiddenAnimation(saddle.Graphic, action, out mountId, out mountAction)) return false;
                mount = GltfAssetManager.GetBody(mountId);
                if (!Ready(mount)) return false;
                if (jumping && mount.Clips.ContainsKey(jumpAction)) mountAction = jumpAction;
                else if (action is 23 or 24 && mount.Clips.ContainsKey(action)) mountAction = action;
                if (!mount.Clips.ContainsKey(mountAction)) return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _useModels = false;
            GD.PushWarning($"[UOHD] Using sprite for body {mobile.Graphic}. {ex.Message}");
            return false;
        }

        _actorCenter += _restShift;
        // glTF +Z faces the classic camera at fine heading 6 (south-east).
        float turn = (8 - facing - _pivot) * MathF.PI / 8;
        Basis basis = new(Vector3.Up, turn);
        if (aboard) basis = deck.Rotation * basis;
        Matrix lightView = Matrix.CreateRotationY(turn + Mathf.DegToRad(viewYaw - 90));
        bool rear = mount != null && mount.Clips[mountAction].PlantedRear;
        Vector3 center = rear ? _actorCenter - Vector3.Up * (mobile.Offset.Z / Pixels) : _actorCenter;
        bool loop = false;
        float frame = Math.Min(mobile.AnimIndex, clip.FrameCount - 1);
        float mountFrame = 0;
        if (Resting) frame = 0;
        if (global::Uohd.Dances.DanceWire.IsDance(action)) frame = danceFrame;
        else if (JumpWire.IsJumpAction(action)) frame = Math.Min(jump, clip.FrameCount - 1);
        else if (JumpWire.IsJumpAction(mountAction)) mountFrame = Math.Min(jump, mount.Clips[mountAction].FrameCount - 1);
        else if (!mobile.AnimationFromServer && !body.IsTimedCreatureMotion(action, mobile.Steps.Count > 0, false)
            && (mount ?? body).IsLocomotion(mount == null ? action : mountAction))
        {
            loop = true;
            var walker = mount ?? body;
            byte walk = mount == null ? action : mountAction;
            float cycle = walker.CycleStride(walk);
            if (cycle > 0)
            {
                float metres = walker.IsAnimal && walker.Clips[walk].AuthoredStride > 0 ? Pixels / walker.Camera.PixelsPerMeter : .713f;
                float phase = 0;
                if (_strides.TryGetValue(mobile.Serial, out var last) && last.Seen == _frame - 1)
                {
                    var delta = _actorCenter - last.Position;
                    phase = (last.Phase + new Vector2(delta.X, delta.Z).Length() * metres / cycle) % 1;
                }
                _strides[mobile.Serial] = new(_actorCenter, phase, _frame);
                var warp = walker.LocomotionWarp(walk);
                mountFrame = warp != null ? GltfModel.WarpedFrame(warp, phase) : phase * walker.Clips[walk].FrameCount;
                frame = mount == null ? mountFrame : phase * clip.FrameCount;
            }
            else mountFrame = frame;
        }

        // Only the person holding the wheel changes pose when the rudder moves.
        // Use the same steering input for pose caching and the actual rig.
        int rudder = _atHelm && !_relief ? track?.SteeringStep ?? 0 : 0;
        MobilePixels.HelmPose helm = default;
        if (aboard && _helmTarget != null && _atHelm && track?.State.Pilot == mobile.World.Player.Serial)
        {
            // With heading lock the eye and both seats rotate together. Keep
            // subpixel wave motion out of the expensive garment rasterizer.
            // Positions, normal rotation, depth and picking still update every frame.
            var tilt = (new Basis(Vector3.Up, track.Yaw) * deck.Rotation).GetEuler();
            helm = new(track.State.Boat, rudder,
                Mathf.RoundToInt(Mathf.RadToDeg(tilt.X)), Mathf.RoundToInt(Mathf.RadToDeg(tilt.Z)),
                _pitch, Mathf.Snapped(_camera.Position.Length(), .01f), _relief);
            viewYaw = Mathf.PosMod(MathF.Round(viewYaw * 2) * .5f, 360);
        }
        var key = new MobilePixels.Key(body, mount, action, frame, mountAction, mountFrame, facing, viewYaw, _mode,
            mobile.Hue, saddle?.Hue ?? 0, highlight, !_atHelm && mobile.FindItemByLayer(Layer.TwoHanded) is { ItemData.IsLight: true }, helm);
        bool reusable = !jumping && !loop && (!Resting && !aboard || helm.Boat != 0);
        if (_pixels.Begin(this, mobile, key, reusable, out int height))
            return FinishPose(mobile, height, true);
        _seatLift = 0;
        float top = 0;
        _riding = mount != null;
        _mountFit = _riding && MountedClothFit.Supports(mobile.Graphic, action) &&
            _outfit.Exists(g => MountedClothFit.IsGarment(g.Model, out _) || MountedClothFit.IsApron(g.Model));
        Matrix? saddleMotion = null;
        if (mount != null)
        {
            if (_mountFit)
            {
                Pose(body, action, frame, loop, ref _globals);
                _mountCloth.Begin(body.Skeleton.Index.TryGetValue("pelvis", out int pelvis) ? _globals[pelvis].M43 : 0);
            }
            Pose(mount, mountAction, mountFrame, loop, ref _globals);
            Submit(mobile, mount, mount, mountAction, mountFrame, loop, center, basis, lightView, -2,
                highlight != 0 ? highlight : mount.EffectiveHue(saddle.Hue), false, false, ref top);
            if (_mountFit) _mountCloth.Complete();
            var seat = MountSeats.Get(mountId, mobile.Graphic, action);
            if (seat != null) center.Y += seat.Sample(frame, loop).TranslationY * body.Camera.PixelsPerMeter / Pixels;
            if (mountAction == JumpWire.StandingAction && mount.Clips.ContainsKey(2) &&
                (mount.Skeleton.Index.TryGetValue("Torso", out int torso) || mount.Skeleton.Index.TryGetValue("body", out torso)))
            {
                Pose(mount, 2, 0, false, ref _own);
                if (Matrix.Invert(_own[torso], out var rest))
                {
                    var motion = rest * _globals[torso];
                    motion.Translation *= mount.Camera.PixelsPerMeter / body.Camera.PixelsPerMeter;
                    saddleMotion = motion;
                }
            }
        }
        if (mount == null && !Resting)
            foreach (var gear in _outfit)
                if (gear.Layer is 1 or 2 && gear.Model.HeldMotion is { } motion && motion.Matches(body, action))
                    clip = motion.Apply(clip, body, action);
        Pose(body, action, frame, loop, ref _globals, clip);
        if (_sit > 0)
        {
            float lift = _height == 0 ? RestPoseMath.SeatTranslationY(_sit) : ChairPose.Translation(_height, body.Camera.PixelsPerMeter, _sit);
            if (_atHelm)
                PoseTillerman(body.Skeleton, _relief, body.Camera.PixelsPerMeter, rudder / (float)ShipClientTrack.FullLock);
            else if (_height > 0) ChairPose.Plant(body.Skeleton, _locals, _globals, lift, _sit);
            _seatLift = lift;
        }
        if (saddleMotion is Matrix transform)
            for (int i = 0; i < body.Skeleton.Names.Length; ++i) _globals[i] *= transform;
#if DEBUG
        if (Host.UohdShot.Exercise && mobile is PlayerMobile) ObservePose(body, action);
#endif
        ushort bodyHue = (ushort)(mobile.Hue & 0x7fff);
        bool partial = highlight == 0 && (mobile.Hue & 0x8000) != 0 && (bodyHue != 0 || body.DefaultHue == 0);
        Submit(mobile, body, body, action, frame, loop, center, basis, lightView, -1,
            highlight != 0 ? highlight : body.EffectiveHue(bodyHue), partial, false, ref top);
        BeginCloth(body, action);
        // Fit leg and torso layers before any garment that uses them for support.
        for (int pass = 0; pass < 4; pass++)
        for (int i = 0; i < _outfit.Count; i++)
        {
            var gear = _outfit[i];
            if (ClothPass(gear) != pass) continue;
            Submit(mobile, body, gear.Model, action, frame, loop, center, basis, lightView, i,
                highlight != 0 ? highlight : gear.Hue, highlight == 0 && gear.Partial, gear.Upright, ref top);
        }
        return FinishPose(mobile, (int)MathF.Ceiling(top * Pixels), false);
    }

    private bool FinishPose(Mobile mobile, int above, bool cached)
    {
        var owner = mobile is Crew crew ? crew.Helm : (GameObject)mobile;
#if DEBUG
        Host.UohdShot.CheckRest(mobile, _sit, _lie, _lie > 0 && LyingDownPoses.Available);
#endif
        _pixels.Emit(cached, above, _target);
        foreach (var s in _skins.Values) s.Finish(owner);
        _gearCount += _outfit.Count;
        _modelCount++;
        mobile.FrameInfo = new(22, above, 44, above + 3);
        return true;
    }

    private bool Dress(Mobile mobile, ref GltfModel body, byte action)
    {
        _outfit.Clear();
        if (mobile.IsHuman)
        {
            OutfitBodyRules.Fit fit = null;
            if (GltfAssetManager.GetOutfitRules(mobile.Graphic, body) is { } rules &&
                (!rules.ReplacesBody || !mobile.IsMounted && !mobile.IsDead && !mobile.IsFlying))
            {
                Span<OutfitBodyRules.Slot> slots = stackalloc OutfitBodyRules.Slot[24];
                int used = 0;
                for (int i = !_atHelm ? 1 : 3; i <= slots.Length; ++i)
                    if (mobile.FindItemByLayer((Layer)i) is { ItemData.AnimID: > 0 } item)
                        slots[used++] = new(i, item.Graphic, item.ItemData.AnimID);
                fit = rules.Match(slots[..used]);
                if (fit?.Body.Clips.ContainsKey(action) == true && Ready(fit.Body)) body = fit.Body;
                else fit = null;
            }
            Span<Layer> layers = stackalloc Layer[PaperdollOrder.N];
            int count = PaperdollOrder.BuildInWorld(mobile, mobile.IsFemale || mobile.IsGargoyle, (byte)(((_artDirection + 6) & 15) >> 1), layers);
            foreach (var layer in layers[..count])
            {
                // Both hands grip the tiller. Keep equipment on the character
                // but omit held meshes until the pilot stands up.
                if (_atHelm && layer is Layer.OneHanded or Layer.TwoHanded) continue;
                var item = mobile.FindItemByLayer(layer);
                if (item == null || item.ItemData.AnimID == 0 || Mobile.IsCovered(mobile, layer) ||
                    mobile.IsDead && layer is Layer.Hair or Layer.Beard) continue;
                ushort id = item.ItemData.AnimID;
                var model = fit == null ? GltfAssetManager.GetEquipment(mobile.Graphic, id)
                    : (int)layer < fit.Equipment.Length ? fit.Equipment[(int)layer] : null;
                if (!Ready(model)) return false;
                _outfit.Add(new(model, (int)layer, item.Hue, item.ItemData.IsPartialHue, id is >= 500 and <= 505));
            }
        }
        if (body.DefaultEquipment != null)
            foreach (var (model, _, layer, hue) in body.DefaultEquipment)
            {
                if (_atHelm && layer is 1 or 2 || _outfit.Exists(g => g.Layer == layer)) continue;
                if (!Ready(model)) return false;
                _outfit.Add(new(model, layer, hue, false, false));
            }
        return true;
    }

    private void Pose(GltfModel model, byte action, float frame, bool loop, ref Matrix[] globals, Clip clip = null)
    {
        var rig = model.Skeleton;
        if (_locals.Length < rig.Names.Length) _locals = new Matrix[rig.Names.Length];
        if (globals.Length < rig.Names.Length) globals = new Matrix[rig.Names.Length];
        (clip ?? model.Clips[action]).Sample(rig, frame, _locals, loop);
        BlendSeat(model, _locals);
        rig.Globals(_locals, globals);
    }

    private void Submit(Mobile mobile, GltfModel body, GltfModel model, byte action, float frame, bool loop,
        Vector3 center, Basis basis, Matrix view, int layerIndex, ushort hue, bool partial, bool upright, ref float top)
    {
        var hueVector = ShaderHueTranslator.GetHueVector(hue, partial, 1f);
        bool emitter = layerIndex >= 0 && _outfit[layerIndex].Layer == (int)Layer.TwoHanded
            && mobile.FindItemByLayer(Layer.TwoHanded) is { ItemData.IsLight: true };
        float scale = body.Camera.PixelsPerMeter / Pixels;
        var projection = new MobileProjection(this, body.Camera, center, _actorCenter);
        var up = _stretch.Transposed() * _camera.Basis.Y;
        view *= Matrix.CreateRotationX(projection.Elevation);
        model.Clips.TryGetValue(action, out var clip);
        Matrix[] own = null;
        foreach (var mesh in model.Meshes)
        {
            int n = mesh.VertexCount;
            if (n == 0 || mesh.Indices.Length < 3) continue;
            _positions = mesh.Posed ??= new Point3[n];
            _directions = mesh.PosedNormals ??= new Point3[n];
            if (model != body && own == null && clip != null && GltfModel.NeedsOwnPose(mesh, body.Skeleton))
            {
                Pose(model, action, frame, loop, ref _own);
                own = _own;
            }
            int joints = mesh.JointNames.Length;
            if (_joints.Length < joints) _joints = new Matrix[joints];
            GltfModel.ResolveJoints(mesh, model, body.Skeleton, _globals, _joints, own,
                inheritUnmappedJoints: clip == null, uprightHands: upright && !Resting && (action is <= 4 or 15 or >= 23 and <= 25 or 28 or >= 240)
                    ? body.IdleGlobals : null);
            if (_lie > 0 && !LyingDownPoses.Available)
            {
                var recline = Matrix.CreateRotationX(-MathF.PI * .5f * _lie / 16);
                for (int j = 0; j < joints; j++) _joints[j] *= recline;
            }
            // Cloth offsets and knee draping are authored in the seated
            // frame. Apply the support height before fitting the garment.
            if (_seatLift != 0)
                for (int j = 0; j < joints; j++) _joints[j].M42 += _seatLift;
            float[] weights = mesh.Morphs == null ? null : clip?.SampleWeights(mesh.Node, frame, loop);
            if (!Fit(body, model, mesh, layerIndex, out bool inset, out bool posed)) continue;
            mesh.Skin(_joints.AsSpan(0, joints), weights, inset ? _inset : null, _positions, _directions);
            if (layerIndex == -2 && _mountFit) _mountCloth.AddSurface(mesh, _positions);
            if (layerIndex >= 0) FitCloth(body, mesh, _outfit[layerIndex], action, frame);
            if (posed) _posedSurface.Apply(_positions, mesh.Indices, _poseInset);
            bool folds = layerIndex >= 0 && _outfit[layerIndex].Layer == (int)Layer.Cloak && mesh.ClosedShell;
            mesh.Light(view, _directions, folds);
            Texture2D atlas = Atlas(mesh);
            if (!_skins.TryGetValue((atlas, false), out var surface))
            {
                var material = Material(atlas);
                material.SetShaderParameter("mobile", true);
                if (mesh.BaseColorTexture is { Specular: not null } source)
                {
                    var half = mesh.LightHalf;
                    material.SetShaderParameter("mobile_half", new Vector4(half.X, half.Y, half.Z, MathF.Max(1, mesh.Shading.SpecularExponent)));
                    material.SetShaderParameter("mobile_finish", new Vector2(mesh.Shading.Specular, source.SpecularFactor));
                }
                surface = Surface(_skins, atlas);
            }
            var skin = mesh.SkinDetail;
            int count = folds ? mesh.Indices.Length : skin?.Vertices.Length ?? n;
            _pixels.BeginLayer(count);
            for (int vertex = 0; vertex < count; ++vertex)
            {
                int i = folds ? mesh.Indices[vertex] : skin == null ? vertex : skin.Vertices[vertex].Vertex;
                var p = _positions[i];
                var normal = _directions[i];
                var point = projection.Place(basis * new Vector3(p.X, p.Y, p.Z) * scale);
                top = MathF.Max(top, point.Dot(up));
                var rgb = folds ? mesh.CornerRgb[vertex] : mesh.ShadedRgb[i];
                var uv = Vector2.Zero;
                if (skin != null)
                {
                    var t = skin.Vertices[vertex].Uv;
                    uv = new(t.X, t.Y);
                }
                else if (mesh.BaseColorTexture is { } texture)
                {
                    var t = texture.Uv[i];
                    uv = new(t.X, t.Y);
                    rgb *= texture.Factor;
                    // ArrayMesh quantizes vertex colors to UNORM8. Reserve headroom
                    // for the bright side of the diffuse lobe before modulation.
                    if (mesh.Gloss != null) rgb *= .5f;
                }
                else if (mesh.SurfaceDetail is { } detail)
                    rgb = detail.Apply(rgb, detail.Uv[i], detail.Mask[i], 0);
                _pixels.Add(vertex, point, basis * new Vector3(normal.X, normal.Y, normal.Z), uv,
                    new Color(rgb.X, rgb.Y, rgb.Z, mesh.Gloss?[i] ?? mesh.PaintedLight?[i] ?? 1), mesh.ShadedGrey[i]);
            }
            int layer = layerIndex < 0 ? 0 : _outfit[layerIndex].Layer;
            var indices = skin?.Indices ?? mesh.Indices;
            if (layer == (int)Layer.Pants && _cuffs.Active)
                for (int i = 0; i < indices.Length; i += 3)
                    mesh.Culled[i / 3] |= _cuffs.ClipsTriangle(mesh.Positions[indices[i]],
                        mesh.Positions[indices[i + 1]], mesh.Positions[indices[i + 2]]);
            var mode = new Vector2(hueVector.X, hueVector.Y + (emitter ? 4 : 0) + (model.IsAnimal ? 16 : 0));
            _pixels.Resolve(surface, mesh, indices, folds, layerIndex, mode, model.IsAnimal, body.UsesDonorTopology,
                scale, layer, _anatomy);
        }
    }

    // Negative slots are the mount and the wearer's own mesh, respectively.
    private bool Fit(GltfModel body, GltfModel model, CpuSkinnedMesh target, int slot, out bool inset, out bool posed)
    {
        inset = posed = false;
        int n = target.VertexCount;
        if (_inset.Length < n) _inset = new float[n];
        Array.Clear(_inset, 0, n);
        int faces = target.Indices.Length / 3;
        var covered = target.Culled ??= new bool[faces];
        Array.Clear(covered);
        if (slot == -2) return true;
        int layer = slot == -1 ? 0 : _outfit[slot].Layer;
        for (int j = _outfit.Count - 1; j >= 0; --j)
        {
            if (j == slot) continue;
            var gear = _outfit[j];
            bool outer = j > slot || gear.Layer == (int)Layer.Shoes && layer == (int)Layer.Pants;
            foreach (var piece in gear.Model.Meshes)
            {
                if (outer && !posed && _sit > 0 && !_riding && piece.CoveredPoseInsets != null && !piece.InvalidCoveredPoseInsets)
                    foreach (var field in piece.CoveredPoseInsets)
                    {
                        var sample = field.SeatSamples[_sit];
                        if (!field.Matches(gear.Layer, layer, piece, target, model, body) || !field.ValidSample(n, sample)) continue;
                        if (_poseInset.Length < n) _poseInset = new float[n];
                        Array.Clear(_poseInset, 0, n);
                        foreach (var run in sample) Array.Fill(_poseInset, run.Metres, run.Start, run.Count);
                        posed = true;
                        break;
                    }
                if (outer && piece.CoveredInsets != null)
                    foreach (var cover in piece.CoveredInsets)
                        if (cover.Matches(gear.Layer, layer, target))
                            foreach (var run in cover.Runs)
                            {
                                inset = true;
                                for (int i = run.Start; i < run.Start + run.Count; i++)
                                    _inset[i] = MathF.Min(_inset[i], run.Metres);
                            }
                if (slot >= 0)
                {
                    if (j > slot && GarmentOverlap.Registered(target) &&
                        GarmentOverlap.Infer(piece, (Layer)gear.Layer, (Layer)layer))
                    {
                        var mask = _coverage.Overlap(body, model, target, gear.Model, piece, (Layer)gear.Layer);
                        for (int i = 0; i < mask.Length; i++) covered[i] |= mask[i];
                    }
                    bool flowing = GarmentCoverage.IsFlowingCover(gear.Layer) && GarmentCoverage.IsLegUnderlayer(layer);
                    if (flowing && layer == (int)Layer.Shoes) continue;
                    foreach (var contract in piece.StackCover)
                    {
                        if (!StackCoverGroups.AppliesInEquipmentStack(j, gear.Layer, slot, layer, contract, _artDirection)) continue;
                        var mask = _coverage.Get(body, _outfit[slot].Model, target, contract);
                        var legs = flowing ? GarmentCoverage.LowerLegTriangles(target) : null;
                        for (int i = 0; i < mask.Length; i++) covered[i] |= mask[i] && legs?[i] != true;
                    }
                    continue;
                }
                if (piece.HidesBody) return false;
                if (piece.BodyInsetWearerDigest != null && piece.BodyInsetWearerDigest != body.SourceDigest.Value) continue;
                foreach (var (start, count, metres) in piece.BodyInset)
                    if (CpuSkinnedMesh.ValidInsetRun(n, start, count, metres, .008001f))
                    {
                        inset = true;
                        for (int i = start; i < start + count; ++i) _inset[i] = MathF.Min(_inset[i], metres);
                    }
            }
        }
        if (posed && inset)
            for (int i = 0; i < n; i++)
                if (_poseInset[i] != 0) _inset[i] = 0;
        return true;
    }
}
