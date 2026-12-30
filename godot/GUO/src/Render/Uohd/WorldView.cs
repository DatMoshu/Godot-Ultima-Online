// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Map;
using GUO.Input;
using Point = GUO.Compat.Point;

namespace GUO.Renderer.Uohd;

internal enum WorldProjection { Original, Classic, Dimetric, Perspective }

internal sealed partial class WorldView : IDisposable
{
    internal const float Pixels = 31.1127f, Height = 4f / Pixels;
    // GUO_UOHD_WORLD: 0 leaves the 3D views out, 1 adds the unfinished extras. Blank offers the views on Windows,
    // or on any desktop/Deck build where the player opted in via GUO Settings (#3858).
    private static readonly string Gate = System.Environment.GetEnvironmentVariable("GUO_UOHD_WORLD");

    internal static bool BuildIncluded => GuoBuildFeatures.Uohd3DIncluded;
    internal static bool GraphicsSupported => BuildIncluded && RenderingServer.GetRenderingDevice() != null;
    internal static string AdminOverride => Gate is "0" or "1" ? $"GUO_UOHD_WORLD={Gate}" : null;

    /// <summary>Whether Options offers the 3D views. The view itself starts as Original.</summary>
    internal static bool Offered => BuildIncluded && GraphicsSupported &&
        (Gate == "1" || (Gate != "0" &&
            (OperatingSystem.IsWindows() || GuoSettingsStore.Current.EnableUohd3D ||
             (OperatingSystem.IsBrowser() && Array.IndexOf(OS.GetCmdlineUserArgs(), "--uohd-world") >= 0))));

    /// <summary>Whether to show what needs extra files or a UOHD shard: model files, room data, the world clock, ships.</summary>
    internal static bool Extras => Offered &&
        (Gate == "1" || GuoSettingsStore.Current.EnableUohd3D || Network.NetClient.Socket?.PacketsTable?.UsesUohdProtocol == true);

    internal static bool SimulateFailOnce { get; set; }

    internal const string WorldModelsLabel = "Walls and roofs in 3D";
    internal const string PropsLabel = "Furniture in 3D (needs model files)";
    internal const string MobilesLabel = "Characters in 3D (needs model files)";
    internal const string LightingLabel = "Light and shadow in 3D";
    internal const string CycleLabel = "Sun, moons and sky follow the world clock (Perspective)";
    internal const string FollowLabel = "Turn the view with my character";
    internal const string SmoothLabel = "Smooth art (off keeps the original pixels)";
    internal static readonly string[] Views = { "Original", "Classic", "Isometric", "Perspective" };
    internal static WorldProjection Mode(Profile p) => Offered && p.UohdView is >= 1 and <= 3
        ? (WorldProjection)p.UohdView : WorldProjection.Original;

    private readonly SubViewport _viewport = new()
    {
        OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
        CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Nearest
    };
    private readonly Node3D _root = new();
    private readonly Camera3D _camera = new() { Fov = 30, Near = .1f, Far = 320 };
    private Vector3 _daylight = Vector3.One;
    private readonly Godot.Environment _sky = new()
    {
        BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(.11f, .14f, .18f),
        AmbientLightSource = Godot.Environment.AmbientSource.Disabled
    };
    private readonly List<OmniLight3D> _lights = new();
    private readonly List<Source> _sources = new();
    private readonly HashSet<Texture2D> _live = new();
    private readonly List<Texture2D> _unused = new();
    private readonly Dictionary<Texture2D, ShaderMaterial> _materials = new();
    private readonly Shader _shader = GD.Load<Shader>("res://src/Render/Uohd/world.gdshader");
    private readonly Dictionary<Chunk, Batch> _chunks = new();
    private readonly List<Chunk> _retired = new();
    private readonly List<Mobile> _mobiles = new();
    private WorldModels _models;
    private int _packRevision;
    private Basis _stretch;
    private Vector3 _right, _back, _target;
    private float _yaw = 45, _pitch = 35;
    internal float Yaw { get => _yaw; set => _yaw = Mathf.PosMod(value, 360); }
    internal int FacingOffset => (int)MathF.Round((_yaw - 45) / 45);
    internal float Pitch { get => _pitch; set => _pitch = Math.Clamp(value, 0, 80); }
    private int _frame;
    private bool _shaded, _smooth;
    private bool _lowPages, _retireDue;
    private float _gridWeight;
    private WorldProjection _mode;

    internal WorldView(Node host)
    {
        _lightData.SetImage(_lightImage);
        host.AddChild(_viewport);
        _viewport.AddChild(_root);
        _viewport.AddChild(_camera);
        _viewport.AddChild(_sun);
        _camera.Environment = _sky;
        _camera.Current = true;
    }

    internal void Orbit(bool up, bool tilt)
    {
        if (tilt && _mode == WorldProjection.Perspective)
            Pitch += up ? 5 : -5;
        else Yaw += up ? 15 : -15;
    }

    private Vector3 Position(GameObject o)
    {
        if (_deck.TryGetValue(o, out var deck)) return deck.Center;
        float x = o.Offset.X + o.BoatPresentationPixels.X;
        float y = o.Offset.Y + o.BoatPresentationPixels.Y;
        float z = o.Offset.Z;
        // The Isometric view shows every second row of the ground. Half a pixel swaps all of them, so walking made
        // the picture flicker. On the aligned grid people, ships and the camera move by whole pixels, as in UO.
        if (_mode == WorldProjection.Dimetric && _yaw % 90 == 45)
        {
            bool side = _yaw is 135 or 315;     // the camera looks along the other axis
            (x, y, z) = (Whole(x, side ? 2 : 1), Whole(y, side ? 1 : 2), Whole(z, 1));
        }
        return new(o.X + .5f + (x + y) / 44, (o.Z + z / 4) * Height, o.Y + .5f + (y - x) / 44);

        static float Whole(float value, int step) => MathF.Floor(value / step + .5f) * step;
    }

    private void Follow(Mobile player, Camera camera, Vector2I size)
    {
        _viewport.Size = size;
        _target = _helmTarget ?? Position(player);
        if (player.IsJumping) _target.Y += (player.CameraVerticalOffset - player.Offset.Z) / Pixels;
        float yaw = Mathf.DegToRad(_yaw);
        _right = new Vector3(MathF.Sin(yaw), 0, -MathF.Cos(yaw));
        _back = new Vector3(MathF.Cos(yaw), 0, MathF.Sin(yaw));
        bool perspective = _mode == WorldProjection.Perspective;
        _lowPages = perspective ? 1.25f / camera.Zoom <= .6f : camera.Zoom <= 1.5f;
        // Keep crisp texels on aligned diamonds. Ease into mip filtering as
        // the camera leaves the grid instead of flipping the whole atlas.
        float grid = perspective || camera.Zoom > 1.05f ? 0 :
            1 - Mathf.SmoothStep(0, 4, MathF.Abs(_yaw % 90 - 45));
        if (grid != _gridWeight)
        {
            _gridWeight = grid;
            foreach (var material in _materials.Values) material.SetShaderParameter("grid_weight", grid);
        }
        float pitch = perspective ? Mathf.DegToRad(_pitch) : MathF.Atan(_mode == WorldProjection.Classic ? 1 : .5f);
        float cos = MathF.Cos(pitch);
        // The parallel UO projections retain 4 pixels/Z and 22 or 11 pixels
        // per receding tile. Stretch only the camera's depth and vertical axes.
        Basis axes = new(_right, Vector3.Up, _back);
        _stretch = perspective ? Basis.Identity : axes * Basis.FromScale(new(1, 1 / cos, 1 / cos)) * axes.Transposed();
        _root.Transform = new Transform3D(_stretch, -(_stretch * _target));
        float distance = 100;
        if (perspective)
        {
            _camera.Projection = Camera3D.ProjectionType.Perspective;
            float zoom = 1.25f / camera.Zoom;
#if DEBUG
            zoom = Host.UohdShot.CameraZoom ?? zoom;
#endif
            distance = 24.853f / (2 * Math.Max(.1f, zoom) * MathF.Tan(Mathf.DegToRad(15)));
        }
        else
        {
            _camera.Projection = Camera3D.ProjectionType.Orthogonal;
            _camera.Size = size.Y * camera.Zoom / Pixels;
        }
        _camera.Position = (_back * cos + Vector3.Up * MathF.Sin(pitch)) * distance;
        _camera.LookAt(Vector3.Zero);
        // In classic projection every diamond edge passes through a row
        // of pixel centres. Keep that tie off the sample grid on both
        // sides of the aligned yaw, without crossing a texel centre.
        if (_mode == WorldProjection.Classic) _camera.Position += _right * (.125f / Pixels);
    }

    private (Vector3 Origin, Vector3 Direction) Ray(Vector2 pixel)
    {
        Basis inverse = _stretch.Inverse();
        return (_target + inverse * _camera.ProjectRayOrigin(pixel),
            (inverse * _camera.ProjectRayNormal(pixel)).Normalized());
    }

    internal Point MovementVector(int dx, int dy)
    {
        // Work relative to the target to avoid losing small angles at large map coordinates.
        // Multiplying through by -ray.Y also keeps the heading stable near the horizon.
        var pixel = (Vector2)_viewport.Size / 2 + new Vector2(dx, dy);
        Basis inverse = _stretch.Inverse();
        Vector3 origin = inverse * _camera.ProjectRayOrigin(pixel);
        Vector3 ray = inverse * _camera.ProjectRayNormal(pixel);
        Vector3 delta = ray * origin.Y - origin * ray.Y;
        return new Point((int)((delta.X - delta.Z) * 100), (int)((delta.X + delta.Z) * 100));
    }

    /// <summary>Where the middle of an object's tile is in the picture.</summary>
    internal Vector2 OnScreen(GameObject obj) => _camera.UnprojectPosition(_stretch * (Position(obj) - _target));

    private void ProjectAnchor(GameObject obj, Camera camera)
    {
        var pixel = OnScreen(obj);
        var pos = camera.ScreenToWorld(new Point((int)pixel.X, (int)pixel.Y));
        obj.RealScreenPosition = new Point(pos.X - 22 - (int)obj.Offset.X, pos.Y - 22 - (int)(obj.Offset.Y - obj.Offset.Z));
        obj.UpdateTextCoordsV();
    }

    private ShaderMaterial Material(Texture2D texture)
    {
        if (_materials.TryGetValue(texture, out var material)) return material;
        material = new ShaderMaterial { Shader = _shader };
        bool page = _models?.Mask(texture) != null;
        material.SetShaderParameter(page ? "page_art" : "art", texture);
        material.SetShaderParameter("grid_weight", _gridWeight);
        material.SetShaderParameter("smooth_art", _smooth);
        if (page)
        {
            material.SetShaderParameter("packed_page", true);
            material.SetShaderParameter("art_sheet", _models.OwnArt(texture));
            if (_models.Coverage(texture) is { } mask) material.SetShaderParameter("page_coverage", mask);
        }
        material.SetShaderParameter("hues", Client.Game.WorldHueTexture);
        material.SetShaderParameter("light_ramps", Client.Game.WorldLightTexture);
        material.SetShaderParameter("light_data", _lightData);
        if (_lightAtlas != null) material.SetShaderParameter("light_atlas", _lightAtlas);
        material.SetShaderParameter("shaded", _shaded);
        material.SetShaderParameter("daylight", _daylight);
        _materials.Add(texture, material);
        return material;
    }

    private void Illuminate()
    {
        _sources.Sort((a, b) => a.Point.DistanceSquaredTo(_target).CompareTo(b.Point.DistanceSquaredTo(_target)));
        int count = _shaded ? Math.Min(MaxLights, _sources.Count) : 0;
        if (count > 0 || _sun.Visible) UploadLights(count);
        for (int i = 0; i < Math.Max(count, _lights.Count); i++)
        {
            if (i == _lights.Count)
            {
                var lamp = new OmniLight3D
                {
                    // In light(), LIGHT_COLOR / PI identifies this row of
                    // the source table. The UO atlas supplies the actual colour.
                    LightEnergy = i + 1, OmniAttenuation = 0, LightSpecular = 0,
                    ShadowEnabled = true, ShadowBias = .035f, ShadowNormalBias = .45f
                };
                _root.AddChild(lamp);
                _lights.Add(lamp);
            }
            _lights[i].Visible = i < count;
            if (i >= count) continue;
            var source = _sources[i];
            var light = _lights[i];
            light.Position = source.Point;
            light.OmniRange = LightRange(source);
            // A hand-held flame is inside the dressed body's shadow volume.
            // Retain world occlusion without the carrier eclipsing its own torch.
            light.ShadowCasterMask = source.Carried ? 1u : 3u;
        }
    }

    /// <summary>
    ///     The camera's transform, as the original view gives it to the world target. A target has one transform a
    ///     frame, and what lies over the 3D picture (rain, the select box) needs this one, so the picture itself is
    ///     placed by its inverse.
    /// </summary>
    internal static Transform2D Canvas(Camera camera)
    {
        var view = camera.ViewTransform;
        view.Origin -= new Vector2(.25f, .25f);
        return view;
    }

    internal int Draw(World world, Camera camera, UltimaBatcher2D batcher, RenderTargets targets,
        WorldProjection mode, int maxZ, int maxGround, bool hideRoofs)
    {
        if (SimulateFailOnce)
        {
            SimulateFailOnce = false;
            throw new InvalidOperationException("Simulated 3D view initialization failure.");
        }
#if DEBUG
        long start = Host.UohdShot.Measuring ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (Host.UohdShot.FailView)
        {
            Host.UohdShot.FailView = false;
            throw new InvalidOperationException("The view switch check asked for this error.");
        }
#endif
        _frame++;
        _mode = mode;
        var profile = ProfileManager.CurrentProfile;
        if (_shaded != profile.UohdLighting)
        {
            _shaded = profile.UohdLighting;
            foreach (var mat in _materials.Values) mat.SetShaderParameter("shaded", _shaded);
        }
        if (_smooth != profile.UohdSmoothArt)
        {
            _terrain.Smooth = _smooth = profile.UohdSmoothArt;
            foreach (var mat in _materials.Values) mat.SetShaderParameter("smooth_art", _smooth);
            StartOver();    // everything on screen points at the old ground textures
        }
        if (_frame == 1) UohdAssets.Report(world.MapIndex);
        if (profile.UohdWorldModels || profile.UohdProps) _models ??= new WorldModels();
        if (_models?.FollowLibrary(profile.UohdDownloadedModels) == true) StartOver();
        if (_models?.Poll() == true) _packRevision++;
        var output = targets.WorldRenderTarget;
        BeginModels();
        PrepareShips(world);
#if DEBUG
        if (_frame == 1)
        {
            if (Host.UohdShot.CameraYaw is { } yaw) Yaw = yaw;
            if (Host.UohdShot.CameraPitch is { } pitch) _pitch = Math.Clamp(pitch, -89, 89);
        }
        if (Host.UohdShot.Orbit != null) CaptureOrbit();
        if (Host.UohdShot.CheckSteps) CheckSteps(world);
        if (Host.UohdShot.CheckClock) SetProbeTime(world, profile);
#endif
        Follow(world.Player, camera, new Vector2I(output.Width, output.Height));
        var cycle = UpdateDaylight(world, profile);
        _sources.Clear();
        _mobiles.Clear();
        int objects = Gather(world, profile, maxZ, maxGround, hideRoofs);
        UpdateSky(_mode == WorldProjection.Perspective ? cycle : null);
#if DEBUG
        if (_frame == 16 && Host.UohdShot.CheckSeams) CheckTileSeams();
        if (_frame == 16 && Host.UohdShot.RoofCheck == "vesper") CheckGableSurface();
#endif
        _terrain.Flush();
        var mouse = new Vector2(Mouse.Position.X - camera.Bounds.X, Mouse.Position.Y - camera.Bounds.Y);
#if DEBUG
        if (Host.UohdShot.Exercise)
            mouse = _camera.UnprojectPosition(_stretch * Vector3.Up * .95f);
#endif
        var (origin, ray) = Ray(mouse);
        GameObject hit = null;
        float nearest = float.PositiveInfinity;
        float rayScale = 1 / (_stretch * ray).Dot(-_camera.Basis.Z);
        foreach (var chunk in _chunks.Values)
            foreach (var surface in chunk.Surfaces.Values)
                surface.Pick(origin, ray, ref nearest, ref hit, rayScale);
        foreach (var surface in _cards.Surfaces.Values) surface.Pick(origin, ray, ref nearest, ref hit, rayScale);
        foreach (var surface in _dynamic.Surfaces.Values) surface.Pick(origin, ray, ref nearest, ref hit, rayScale);
        DrawMobiles(camera, batcher, origin, ray, ref nearest, ref hit);
        // Not while chunks are waiting to be built: they may be about to use a page that nothing shows yet.
        _retireDue |= _frame % 120 == 0;
        if (_retireDue && !_unseenLeft)
        {
            _retireDue = false;
            RetirePages();
        }
        if (hit != null) ProjectAnchor(hit, camera);
        ProjectAnchors(camera);
        SelectedObject.Object = hit;
        Illuminate();
#if DEBUG
        if (Host.UohdShot.CheckClock) CheckTime(world, cycle);
        if (Host.UohdShot.CrewReplay is { } ship && _frame is 6 or 12 or 18 or 24 or 30) CheckCrew(world, ship);
        if (Host.UohdShot.Exercise) CheckView(world, camera, hit);
#endif
        if (_frame == 1) GD.Print($"[UOHD] {mode}, {output.Width}x{output.Height} bounds={camera.Bounds} zoom={camera.Zoom} day={world.Light.IsometricLevel}, {objects} objects, {_mobiles.Count} mobiles ({_modelCount} skeletal, {_gearCount} equipment), {_sources.Count} lights, {_materials.Count} materials");
        targets.LightOverride = null;
        targets.SpeedLightBlend = null;
        targets.SetLightsConfiguration(null, null);
        batcher.SetRenderTarget(targets.LightRenderTarget);
        batcher.Clear(Colors.Transparent);
        batcher.SetRenderTarget(output);
        var canvas = Canvas(camera);
        batcher.Begin(canvas);
        canvas = canvas.AffineInverse();
        batcher.Draw(_viewport.GetTexture(), canvas.Origin, null, Vector3.Back, 0, Vector2.Zero, canvas.Scale, SpriteEffects.None, 0);
        batcher.End();
        batcher.SetRenderTarget(null);
#if DEBUG
        if (start != 0)
        {
            Host.UohdShot.DrawTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            Host.UohdShot.Draws++;
        }
#endif
        return objects;
    }

    private void StartOver()
    {
        foreach (var chunk in _chunks.Values) chunk.Dispose();
        _chunks.Clear();
        _cardsStale = true;
    }

    private void RetirePages()
    {
        _live.Clear();
        foreach (var key in _dynamic.Surfaces.Keys) _live.Add(key.Texture);
        foreach (var key in _cards.Surfaces.Keys) _live.Add(key.Texture);
        foreach (var batch in _chunks.Values)
            foreach (var key in batch.Surfaces.Keys) _live.Add(key.Texture);
        _unused.Clear();
        foreach (var pair in _actors)
            if (pair.Value.Count == 0) _unused.Add(pair.Key.Texture);
        foreach (var texture in _unused)
        {
            _actors.Remove((texture, false), out var surface);
            surface.Dispose();
        }
        foreach (var key in _actors.Keys) _live.Add(key.Texture);
        RetireModels();
        _unused.Clear();
        foreach (var texture in _materials.Keys)
            if (!_live.Contains(texture)) _unused.Add(texture);
        foreach (var texture in _unused)
        {
            _materials.Remove(texture, out var material);
            material.Dispose();
        }
        _models?.RetireUnused(_live);
    }

    public void Dispose()
    {
        _dynamic.Dispose();
        _cards.Dispose();
        foreach (var chunk in _chunks.Values) chunk.Dispose();
        foreach (var surface in _actors.Values) surface.Dispose();
        DisposeModels();
        if (GodotObject.IsInstanceValid(_viewport)) _viewport.QueueFree();
        foreach (var material in _materials.Values) material.Dispose();
        _models?.Dispose();
        _terrain.Dispose();
        WorldSurface.ForgetSpare();
        _lightData.Dispose();
        _lightImage.Dispose();
        DisposeSky();
        _sky.Dispose();
    }
}
