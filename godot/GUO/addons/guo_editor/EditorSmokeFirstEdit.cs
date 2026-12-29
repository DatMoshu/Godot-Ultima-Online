#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.IO;
using System.Linq;
using System.Runtime;

// The first edit must not wait for the compiler: what it calls is compiled while the project opens (WorldEditor.PrepareEdits).
public partial class EditorSmoke
{
    // Names of the methods the runtime compiles while it listens; they arrive a little later, from another thread.
    private sealed class CompiledMethods : EventListener
    {
        public readonly List<string> Names = new();

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x10);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName?.StartsWith("MethodLoadVerbose", StringComparison.Ordinal) != true || e.PayloadNames == null) return;
            string Text(string name) => e.PayloadNames.IndexOf(name) is >= 0 and int i ? e.Payload[i]?.ToString() : "";
            bool jitted = Convert.ToUInt32(e.Payload[e.PayloadNames.IndexOf("MethodFlags")]) is var flags && (flags & 8) != 0;
            if (jitted) lock (Names) Names.Add($"{e.TimeStamp:HH:mm:ss.ffffff}\t{e.OSThreadId}\t{Text("MethodSize")}\t{Text("MethodNamespace")}.{Text("MethodName")}\t{Text("MethodSignature")}");
        }
    }

    private void AddFirstEditSteps(int wait)
    {
        CompiledMethods compiled = null;
        sbyte z = 0;
        void Edit(string name, Func<bool> edit)
        {
            Action run = () =>
            {
                System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(edit); // the check's own code does not count
                long count = JitInfo.GetCompiledMethodCount(currentThread: true);
                TimeSpan time = JitInfo.GetCompilationTime(currentThread: true);
                lock (compiled.Names) compiled.Names.Add($"{DateTime.UtcNow:HH:mm:ss.ffffff}\t== {name} starts");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                bool done = edit();
                double ms = watch.Elapsed.TotalMilliseconds;
                lock (compiled.Names) compiled.Names.Add($"{DateTime.UtcNow:HH:mm:ss.ffffff}\t== {name} ends");
                count = JitInfo.GetCompiledMethodCount(currentThread: true) - count;
                double jit = (JitInfo.GetCompilationTime(currentThread: true) - time).TotalMilliseconds;
                _speedReport[$"{name}_methods"] = count;
                Godot.GD.Print($"[GUO smoke] {name}: {ms:0.0} ms, compiled {count} methods in {jit:0.0} ms");
                SpeedExpect(done && count <= 2, $"{name}_waits_for_no_compiler");
            };
            _steps.Add((wait, run));
        }

        _steps.Add((wait, () =>
        {
            SpeedExpect(WorldEditor.EditsPrepared, "edits_are_compiled_ahead");
            _world.GoTo(0, SpeedX, SpeedY);
            z = _world.Host.World.Map.GetTileZ(SpeedX, SpeedY);
            compiled = new CompiledMethods();
        }));
        Edit("first_edit", () => _world.Editor.Stamp(0, SpeedX, SpeedY, z, 3277, 0));
        Edit("first_undo", () => _world.Editor.Undo());
        Edit("first_redo", () => _world.Editor.Redo());
        Edit("first_raise", () => _world.Editor.Altitude(0, SpeedX, SpeedY, 5));
        Edit("first_erase", () => _world.Editor.Erase(0, SpeedX, SpeedY, z, 3277));
        _steps.Add((60, () =>
        {
            lock (compiled.Names) File.WriteAllLines(Path.Combine(_out, "first_edit_methods.txt"), compiled.Names.Order(StringComparer.Ordinal).ToArray());
            compiled.Dispose();
            while (_world.Editor.UndoCount > 0) _world.Editor.Undo();
        }));
    }
}
#endif
