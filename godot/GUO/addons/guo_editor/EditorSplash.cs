#if TOOLS
namespace GUO.Editor;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using GUO.Host;

/// <summary>
/// The client's own intro (SplashIntro: sigil, shine, letters) over the editor while it settles. It plays once per start, for a person:
/// a run with arguments skips it unless it passes <c>--splash</c>. The choice "intro on start" is the client's.
/// </summary>
internal static class EditorSplash
{
    /// <summary><c>--guo-editor-splash-proof DIR</c>: saves pictures of the intro as it starts with the editor, then quits.</summary>
    private const string ProofFlag = "--guo-editor-splash-proof";
    private static SplashIntro _playing;

    public static void Play()
    {
        string[] args = OS.GetCmdlineUserArgs();
        string proof = EditorSmoke.ArgValue(ProofFlag);
        bool asked = proof != null || Array.IndexOf(args, "--splash") >= 0;
        if (DisplayServer.GetName() == "headless" || !asked && (args.Length > 0 || !SplashIntro.Enabled)) return;
        Control root = EditorInterface.Singleton.GetBaseControl();
        _playing = SplashIntro.Play(root, () => { }, SplashIntro.ReducedMotion, steady: true);
        if (_playing == null) return;
        _playing.Finished += () => _playing = null;
        if (proof != null) _ = ProveAsync(root, proof);
    }

    public static void Stop()
    {
        if (_playing != null && GodotObject.IsInstanceValid(_playing)) _playing.QueueFree();
        _playing = null;
    }

    private static async Task ProveAsync(Control root, string folder)
    {
        Directory.CreateDirectory(folder);
        SceneTree tree = root.GetTree();
        var shots = new List<(Image Picture, ulong At)>();
        ulong start = Godot.Time.GetTicksMsec(), last = 0;
        while (_playing != null || shots.Count == 0 || Godot.Time.GetTicksMsec() - last < 600)
        {
            await tree.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            ulong now = Godot.Time.GetTicksMsec();
            if (_playing != null && now - last < 350 && shots.Count > 0) continue;
            if (_playing == null && now - last < 550) continue;
            last = now;
            shots.Add((root.GetViewport().GetTexture().GetImage(), now - start));
            if (_playing == null) break;
        }
        foreach (var (picture, at) in shots) picture.SavePng(Path.Combine(folder, $"splash_{at:D5}.png"));
        GD.Print($"[GUO editor] splash proof: {shots.Count} pictures");
        tree.Quit();
    }
}
#endif
