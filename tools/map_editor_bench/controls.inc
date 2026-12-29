// Replace the speed walk in a temporary build. The normal editor never compiles these steps.
_steps.Add((2, () =>
{
    _world.SetFixedSize(new Vector2I(1216, 624));
    _world.ForcedMouse = null;
    _world.ViewState.ShowAll();
    _world.ViewState.Cutaway = _world.ViewState.GhostRoofs = false;
    foreach (string layer in new[] { "Land", "Statics", "Multis", "Roofs", "Animation" }) _world.SetToggle(layer, true);
    _world.GoTo(0, SpeedX, SpeedY);
}));
_steps.Add((8, (Action)(() =>
{
    var host = _world.Host;
    var scene = host.Scene;
    scene.Camera.Zoom = 1;
    var course = BenchCourse.Load(Path.GetFullPath("../../tools/map_editor_bench/course-deck-2.json"));
    var view = BenchCells.Load(CELLS_FILE, course, 1).Edits[("place-one", "undo")];
    var driver = new EditorMapBench(null, null, _world);
    const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
    void Set(string name, object value) => typeof(EditorMapBench).GetField(name, priv).SetValue(driver, value);
    void Call(string name, params object[] args) => typeof(EditorMapBench).GetMethod(name, priv).Invoke(driver, args);
    void Draw()
    {
        host.Tick();
        _world.DrawOnce();
    }

    void Check(string name, bool expected)
    {
        string why = scene.MapBenchCellsShown(view);
        _speedReport[name] = why ?? "visible";
        SpeedExpect(expected == (why == null), name + "_as_expected");
    }

    var listener = typeof(EditorMapBench).GetMethod("OnViewInput", priv).CreateDelegate<Control.GuiInputEventHandler>(driver);
    _world.BenchContainer.GuiInput += listener;
    try
    {
        Set("_course", course);
        // Rules 2.2 item 17: once the driver has prepared its translation, building and running every edit compiles nothing.
        var prepare = (Action)Delegate.CreateDelegate(typeof(Action), driver, typeof(EditorMapBench).GetMethod("PrepareEdits", priv));
        var translate = (Func<BenchCourse.Edit, Dictionary<(int X, int Y), Action<WorldBlock>>>)Delegate.CreateDelegate(
            typeof(Func<BenchCourse.Edit, Dictionary<(int X, int Y), Action<WorldBlock>>>), driver,
            typeof(EditorMapBench).GetMethod("BlockEdits", priv));
        var scratch = new List<WorldBlock>();
        foreach (var edit in course.Edits)
        {
            var block = new WorldBlock();
            foreach (var (x, y) in edit.Cells) block.Statics.Add(new WorldStatic { X = (byte)(x & 7), Y = (byte)(y & 7) });
            scratch.Add(block);
        }

        long before = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        prepare();
        long preparing = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - before;
        before = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        int at = 0;
        foreach (var edit in course.Edits)
        {
            foreach (Action<WorldBlock> change in translate(edit).Values) change(scratch[at]);
            at++;
        }

        long after = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - before;
        _speedReport["edit_translation_compiled"] = $"{preparing} while preparing, {after} after";
        SpeedExpect(preparing > 0 && after == 0, "edit_translation_prepared");
        Set("_newer", new BenchNewer(_world, host));
        Call("Place", 1500d, 1620d);
        host.FinishLoading();
        Draw();
        Check("visible", true);
        // The cells-only walk is for the World view's own checks: it must see a hidden layer too.
        SpeedExpect(scene.MapBenchCellsShown(view.Cells) == null, "cells_only_visible_as_expected");
        foreach (string layer in new[] { "Land", "Statics" })
        {
            _world.SetToggle(layer, false);
            Draw();
            Check("hidden_" + layer, false);
            SpeedExpect(scene.MapBenchCellsShown(view.Cells) != null, "cells_only_hidden_" + layer + "_as_expected");
            _world.SetToggle(layer, true);
            Draw();
            Check("restored_" + layer, true);
        }

        view.Void.Add((1500, 1620), 1);
        Check("wrong_void", false);
        view.Void.Remove((1500, 1620));
        view.StaticCounts[0]++;
        Check("missing_static", false);
        view.StaticCounts[0]--;

        var watch = new BenchWatch
        {
            Pending = () =>
            {
                string why = scene.MapBenchCellsShown(view);
                if (why == null) System.Threading.Thread.Sleep(100);
                return why;
            }
        };
        long now = Stopwatch.GetTimestamp();
        Call("Watch", watch, now, 0L, true);
        double delay = (Stopwatch.GetTimestamp() - now) * 1000d / Stopwatch.Frequency;
        _speedReport["successful_check_ms"] = delay;
        SpeedExpect(delay >= 90 && watch.Visible == now, "visibility_uses_present");
        Call("Place", (double)SpeedX, (double)SpeedY);
        host.FinishLoading();
        Draw();
        Check("wrong_camera", false);
        Set("_endPosted", true);
        Set("_steering", true);
        Set("_recordFrames", true);
        Set("_path", new Func<double, (double, double)>(_ => (SpeedX, SpeedY)));
        foreach (bool active in new[] { false, true })
        {
            _world.BenchNativeKeys(active);
            foreach (var key in new[] { Key.Down, Key.Up })
            {
                var rec = new BenchRoute("probe", 1, 3, false) { Duration = 10, Origin = Stopwatch.GetTimestamp() };
                using var evt = new InputEventKey { Pressed = true, Keycode = key, PhysicalKeycode = key, Device = BenchInjector.DeviceBase };
                var injector = new BenchInjector(new[] { 0d }, new[] { new InputEvent[] { evt } }, 1);
                injector.SentAt[0] = rec.Origin;
                typeof(BenchInjector).GetField("_sent", priv).SetValue(injector, 1);
                Set("_rec", rec);
                Set("_injector", injector);
                Set("_handledSample", -1);
                _world.BenchContainer.EmitSignal(Control.SignalName.GuiInput, evt);
                Call("OnProcessFrame");
                Draw();
                Call("ReadCamera");
                Call("ResolveLatency", Stopwatch.GetTimestamp(), 0);
                string name = $"native_{active}_{key}";
                _speedReport[name] = $"camera {scene.MapBenchCamera()}, credited {rec.SampleIds.Count}, delta {rec.Displacement.FirstOrDefault()}";
                SpeedExpect((int)typeof(EditorMapBench).GetField("_handledSample", priv).GetValue(driver) == 0 &&
                    rec.SampleIds.Count == (active ? 1 : 0), name + "_as_expected");
                Set("_movement", (0, 0));
                Call("OnProcessFrame");
                Draw();
                Call("ReadCamera");
                SpeedExpect(scene.MapBenchCamera() == (SpeedX, SpeedY), name + "_back_on_route");
            }
        }
    }
    finally
    {
        _world.BenchContainer.GuiInput -= listener;
        _world.BenchNativeKeys(true);
        driver.Free();
    }
})));
