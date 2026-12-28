using System.Linq;
using Godot;

namespace GUO.Host;

/// <summary>
/// Shard-free checks of the agent run's option parsing and titles
/// (<c>--agent-options-probe</c>, run by the smoke).
/// </summary>
internal static class AgentOptionsProbe
{
    private static int _failed;

    public static bool Run()
    {
        _failed = 0;
        Main.Options Parse(params string[] args) => Main.Options.Parse(args);

        Main.Options a = Parse("--agent", "worker: check");
        Check("agent: no focus, no splash, no sound, scratch profile", a.NoFocus && a.Splash == false && a.Silent && a.ScratchProfile);
        Check("agent: scripted, full speed behind windows", a.Scripted && !a.ReduceFps);
        Check("agent without an account does not log in", !a.AutoLogin);
        Check("agent with an account logs in", Parse("--agent", "w: x", "--account", "agent01").AutoLogin);
        Check("the saved login is used only when asked",
            !Parse("--agent", "w: x").SavedLogin && Parse("--agent", "w: x", "--saved-login").SavedLogin);
        Check("--no-autologin wins", !Parse("--no-autologin", "--agent", "w: x", "--account", "agent01").AutoLogin);
        Check("a login-screen probe types its own login", !Parse("--agent", "w: x", "--account", "a", "--input-probe").AutoLogin);
        Check("a strict measuring run never autologins",
            !Parse("--agent", "w: x", "--account", "a", "--perf-expect-account", "a").AutoLogin);
        Check("--sound wins in either order",
            !Parse("--sound", "--agent", "w: x").Silent && !Parse("--agent", "w: x", "--sound").Silent);
        Check("--focus, --splash and --reduce-fps win",
            !Parse("--agent", "w: x", "--focus").NoFocus && Parse("--splash", "--agent", "w: x").Splash == true
            && Parse("--agent", "w: x", "--reduce-fps").ReduceFps);
        Check("--fps is taken as a number and is unset otherwise",
            Parse("--agent", "w: x", "--fps", "12").Fps == 12 && Parse("--agent", "w: x").Fps == null
            && Parse("--agent", "w: x", "--fps", "fast").Fps == null);
        Check("--stay does not make an agent run a player's", Parse("--agent", "w: x", "--stay").Scripted);
        Main.Options bare = Parse("--agent", "--silent");
        Check("a missing text is refused and swallows no flag", AgentRun.LabelError(bare.Agent) != null && bare.Silent);
        Check("text without who or what is refused",
            new[] { "", "just words", ": nobody", "who:", "who:   " }.All(t => AgentRun.LabelError(t) != null));
        Check("\"who: what for\" is accepted", AgentRun.LabelError("who: what for") == null);
        Check("--note and --modern are read", Parse("--note", "try the bank").Note == "try the bank" && Parse("--modern").Modern);
        Main.Options plain = Parse();
        Check("without --agent nothing changes", plain.Agent == null && !plain.Silent && plain.Splash == null && !plain.NoFocus);

        Check("agent title", AgentRun.AgentTitle("w: x", "agent01", "b@1234") == "AGENT | w: x | agent01 | b@1234");
        Check("agent title without an account", AgentRun.AgentTitle("w: x", "", "b@1") == "AGENT | w: x | no account | b@1");
        Check("player title", AgentRun.PlayerTitle("try the bank", "b@1") == "PLAYER BUILD | try the bank | b@1");
        Check("player title without a note", AgentRun.PlayerTitle("  ", "b@1") == "PLAYER BUILD | no note given | b@1");
        Check("a title field cannot forge another or break the line",
            AgentRun.AgentTitle("w: a|b\n", "c", "r") == "AGENT | w: a/b | c | r");
        string revision = AgentRun.Revision(ProjectSettings.GlobalizePath("res://"));
        Check($"this checkout's revision is read ({revision})", revision.Contains('@'));

        GD.Print($"[GUO] agent options probe: {(_failed == 0 ? "ok" : _failed + " FAILED")}");

        return _failed == 0;
    }

    private static void Check(string name, bool ok)
    {
        if (!ok)
        {
            _failed++;
        }

        GD.Print($"[GUO] agent options probe: {(ok ? "ok  " : "FAIL")} {name}");
    }
}
