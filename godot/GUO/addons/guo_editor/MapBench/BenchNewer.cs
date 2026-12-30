#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

/// <summary>
/// Members of the World view that newer commits have and older ones don't. This driver is copied over older commits to
/// measure them, so it looks them up by name; what is not there is listed in the result.
/// </summary>
internal sealed class BenchNewer
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly WorldHost _host;
    private readonly PropertyInfo _drawCount, _animate, _drawEveryFrame;
    private readonly object _everyFrameOn;
    private readonly bool _wasAnimating, _wasEveryFrame;

    /// <summary>Moves the camera to a place between cells; null where the view can only step by cells.</summary>
    public readonly Action<double, double> MoveCamera;
    /// <summary>Moves the view by unzoomed pixels, as a drag does, and the point it is centred on now; null together.</summary>
    public readonly Action<double, double> PanBy;
    public readonly Func<(double X, double Y)> Look;
    public readonly List<string> Missing = new();

    /// <summary>The view leaves frames undrawn when nothing changed.</summary>
    public bool SkipsDrawing => _drawCount != null;
    public bool CanDrawEveryFrame => _drawEveryFrame != null;
    public long DrawCount => _drawCount == null ? -1 : Convert.ToInt64(_drawCount.GetValue(_host));

    public bool Animate
    {
        set => _animate?.SetValue(_host, value);
    }

    public bool DrawEveryFrame
    {
        set => _drawEveryFrame?.SetValue(_everyFrameOn, value);
    }

    public BenchNewer(WorldView view, WorldHost host)
    {
        _host = host;
        _drawCount = typeof(WorldHost).GetProperty("DrawCount", Any);
        _animate = typeof(WorldHost).GetProperty("Animate", Any);
        _drawEveryFrame = typeof(WorldHost).GetProperty("DrawEveryFrame", Any);
        _everyFrameOn = host;
        if (_drawEveryFrame == null)
        {
            _drawEveryFrame = typeof(WorldView).GetProperty("DrawEveryFrame", Any);
            _everyFrameOn = view;
        }

        MethodInfo move = typeof(WorldHost).GetMethod("MoveCamera", Any, null, new[] { typeof(double), typeof(double) }, null);
        if (move != null)
        {
            ParameterExpression x = Expression.Parameter(typeof(double)), y = Expression.Parameter(typeof(double));
            MoveCamera = Expression.Lambda<Action<double, double>>(Expression.Call(Expression.Constant(host), move, x, y), x, y).Compile();
        }

        MethodInfo pan = typeof(WorldHost).GetMethod("PanBy", Any, null, new[] { typeof(double), typeof(double) }, null);
        PropertyInfo look = typeof(WorldHost).GetProperty("Look", Any);
        if (pan != null && look != null)
        {
            ParameterExpression x = Expression.Parameter(typeof(double)), y = Expression.Parameter(typeof(double));
            PanBy = Expression.Lambda<Action<double, double>>(Expression.Call(Expression.Constant(host), pan, x, y), x, y).Compile();
            Look = Expression.Lambda<Func<(double, double)>>(Expression.Property(Expression.Constant(host), look)).Compile();
        }

        if (PanBy == null) Missing.Add("WorldHost.PanBy and Look (the camera centres on the ground's own height)");
        if (MoveCamera == null) Missing.Add("WorldHost.MoveCamera (the camera steps by whole cells)");
        if (_animate == null) Missing.Add("WorldHost.Animate (animated statics stand still)");
        if (_drawEveryFrame == null) Missing.Add(SkipsDrawing ? "DrawEveryFrame (frames without a change are not drawn)" : "DrawEveryFrame (every frame is drawn anyway)");
        _wasAnimating = _animate?.GetValue(host) is true;
        _wasEveryFrame = _drawEveryFrame?.GetValue(_everyFrameOn) is true;
    }

    public void Restore()
    {
        Animate = _wasAnimating;
        DrawEveryFrame = _wasEveryFrame;
    }
}
#endif
