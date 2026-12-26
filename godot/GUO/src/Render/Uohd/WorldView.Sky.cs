// SPDX-License-Identifier: BSD-2-Clause
using System;
using Godot;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    // ClassicUO PerspectiveSky. Store palette keys as display-space bytes,
    // interpolating over the final midnight key before the clock wraps.
    private readonly record struct SkyPalette(float Hour, Vector3 Horizon, Vector3 Middle, Vector3 Zenith,
        Vector3 Glow, Vector3 CloudShade, Vector3 CloudLight);

    private static readonly SkyPalette[] SkyKeys =
    {
        new(0,    new(31, 35, 58),    new(16, 21, 42),   new(10, 15, 34),   Vector3.Zero,
                  new(15, 19, 37),   new(44, 49, 70)),
        new(4.5f, new(53, 52, 77),    new(25, 31, 59),   new(17, 22, 44),   new(20, 10, 13),
                  new(27, 32, 56),   new(70, 64, 88)),
        new(6,    new(174, 119, 105), new(111, 107, 140),new(66, 80, 131),  new(67, 40, 17),
                  new(99, 83, 112),  new(251, 177, 119)),
        new(8,    new(188, 195, 196), new(103, 151, 198),new(64, 100, 160), new(28, 22, 14),
                  new(119, 133, 158),new(237, 231, 206)),
        new(12,   new(174, 198, 214), new(100, 151, 199),new(53, 101, 166), new(17, 17, 15),
                  new(132, 153, 184),new(241, 239, 221)),
        new(16,   new(193, 192, 186), new(111, 149, 188),new(60, 102, 160), new(29, 21, 11),
                  new(122, 135, 157),new(246, 224, 190)),
        new(18,   new(175, 104, 100), new(105, 91, 131), new(54, 65, 115),  new(76, 38, 14),
                  new(86, 68, 102),  new(244, 154, 97)),
        new(20,   new(67, 57, 86),    new(33, 33, 62),   new(17, 23, 49),   new(22, 9, 13),
                  new(25, 29, 53),   new(73, 63, 83)),
        new(24,   new(31, 35, 58),    new(16, 21, 42),   new(10, 15, 34),   Vector3.Zero,
                  new(15, 19, 37),   new(44, 49, 70)),
    };

    private MeshInstance3D _dome;
    private ShaderMaterial _domeMaterial;
    private ArrayMesh _domeMesh;
    private ImageTexture _clouds, _moonAlbedo;
    private CelestialCycle.Frame? _lastSky;

    private void UpdateSky(CelestialCycle.Frame? frame)
    {
        if (frame is not { } sky)
        {
            if (_dome != null) _dome.Visible = false;
            return;
        }

        if (_dome == null)
        {
            _domeMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://src/Render/Uohd/sky.gdshader") };
            _clouds = LoadSkyTexture("sky_clouds.png");
            _moonAlbedo = LoadSkyTexture("moon_albedo.png");
            if (_clouds != null) _domeMaterial.SetShaderParameter("clouds", _clouds);
            if (_moonAlbedo != null) _domeMaterial.SetShaderParameter("moon_albedo", _moonAlbedo);

            // Keep the dome outside the stretched map. It draws behind the
            // world and participates in neither picking nor shadow passes.
            _domeMesh = BuildDome();
            _dome = new MeshInstance3D
            {
                Mesh = _domeMesh, MaterialOverride = _domeMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Scale = Vector3.One * (_camera.Far * .99f)
            };
            _viewport.AddChild(_dome);
        }
        _dome.Visible = true;
        _dome.Position = _camera.Position;
        _domeMaterial.SetShaderParameter("horizon_z", SkyHorizon());
        if (_lastSky == sky) return;
        _lastSky = sky;

        _domeMaterial.SetShaderParameter("sun", new Vector3(sky.Sun.X, sky.Sun.Y, sky.Sun.Z));
        _domeMaterial.SetShaderParameter("wind", sky.Hour / 24f);
        SetMoon("first_moon", "first_tint", sky.First);
        SetMoon("second_moon", "second_tint", sky.Second);
        SetMoon("third_moon", "third_tint", sky.Third);

        int next = 1;
        while (sky.Hour > SkyKeys[next].Hour) next++;
        var from = SkyKeys[next - 1];
        var to = SkyKeys[next];
        float blend = (sky.Hour - from.Hour) / (to.Hour - from.Hour);
        Vector3 Mix(Vector3 a, Vector3 b) => a.Lerp(b, blend) / 255f;
        _domeMaterial.SetShaderParameter("horizon", Mix(from.Horizon, to.Horizon));
        _domeMaterial.SetShaderParameter("middle", Mix(from.Middle, to.Middle));
        _domeMaterial.SetShaderParameter("zenith", Mix(from.Zenith, to.Zenith));
        _domeMaterial.SetShaderParameter("glow", Mix(from.Glow, to.Glow));
        _domeMaterial.SetShaderParameter("cloud_shade", Mix(from.CloudShade, to.CloudShade));
        _domeMaterial.SetShaderParameter("cloud_light", Mix(from.CloudLight, to.CloudLight));

        void SetMoon(string orbit, string tint, CelestialCycle.Moon moon)
        {
            var o = moon.Orbit;
            var c = moon.Color;
            _domeMaterial.SetShaderParameter(orbit, new Vector4(o.X, o.Y, o.Z, o.W));
            _domeMaterial.SetShaderParameter(tint, new Vector4(c.X, c.Y, c.Z, _moonAlbedo == null ? 0 : moon.Surface));
        }
    }

    private static ImageTexture LoadSkyTexture(string name)
    {
        using var stream = typeof(WorldView).Assembly.GetManifestResourceStream("uohd/" + name);
        if (stream == null) return null;
        var png = new byte[stream.Length];
        stream.ReadExactly(png);
        using var image = new Image();
        return image.LoadPngFromBuffer(png) == Error.Ok ? ImageTexture.CreateFromImage(image) : null;
    }

    // The visible horizon is the far edge of gathered land in the camera's
    // forward direction. In Godot, map east and south correspond to X and Z.
    private float SkyHorizon()
    {
        float height = _camera.Position.Y;
        if (height <= 0 || !_footprint.HasArea()) return 0;
        Vector3 eye = _target + _camera.Position;
        float exit = Math.Min(Exit(eye.X, -_back.X, _footprint.Position.X, _footprint.End.X),
                              Exit(eye.Z, -_back.Z, _footprint.Position.Y, _footprint.End.Y));
        float reach = Math.Max(exit, 1);
        return -height / MathF.Sqrt(height * height + reach * reach);

        static float Exit(float start, float step, int lo, int hi) =>
            Math.Abs(step) < 1e-6f ? float.MaxValue : ((step > 0 ? hi : lo) - start) / step;
    }

    private static ArrayMesh BuildDome()
    {
        // Use the same ring elevations and diagonals as PerspectiveSky so
        // interpolation of the horizon gradient and clouds follows its mesh.
        const int segments = 16;
        ReadOnlySpan<int> elevations = [-90, -45, -18, 0, 14, 37, 62, 90];
        var vertices = new Vector3[elevations.Length * segments];
        var indices = new int[(elevations.Length - 1) * segments * 6];
        int index = 0;
        for (int ring = 0; ring < elevations.Length; ring++)
        {
            var (z, radius) = MathF.SinCos(Mathf.DegToRad(elevations[ring]));
            for (int slice = 0; slice < segments; slice++)
            {
                var (y, x) = MathF.SinCos(slice * MathF.Tau / segments);
                int a = ring * segments + slice;
                vertices[a] = new Vector3(x * radius, z, y * radius);
                if (ring == 0) continue;
                int b = ring * segments + (slice + 1) % segments;
                indices[index++] = a;
                indices[index++] = a - segments;
                indices[index++] = b;
                indices[index++] = b;
                indices[index++] = a - segments;
                indices[index++] = b - segments;
            }
        }
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.Index] = indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private void DisposeSky()
    {
        _domeMesh?.Dispose();
        _domeMaterial?.Dispose();
        _moonAlbedo?.Dispose();
        _clouds?.Dispose();
    }
}
