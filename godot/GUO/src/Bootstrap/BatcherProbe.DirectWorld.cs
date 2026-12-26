// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Threading.Tasks;
using Godot;
using GUO.Renderer;
using GUO.Renderer.DepthWorld;
using Rectangle = GUO.Compat.Rectangle;

namespace GUO.Host;

public partial class BatcherProbe
{
    // GUO_DIRECT_DEPTH_WORLD: the window takes the Depth World's picture itself
    // and the world target is not drawn. Whether that picture exists is known
    // only on the render thread, after the frame was recorded, so a frame whose
    // world draw fails there must bring its own world back through the target.
    // Every frame here has its own colours: an old picture cannot pass. The
    // client's own RenderTargets composes, with the switch off for what is
    // expected and on for what is tested.
    private async Task VerifyDirectWorld(Texture2D palette)
    {
        bool old = OrderedWorldCapture.Enabled, direct = UltimaBatcher2D.DirectDepthWorld;
        var window = new SubViewport { Size = new Vector2I(64, 56), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        var host = new Node2D();
        window.AddChild(host);
        AddChild(window);
        var batcher = new UltimaBatcher2D(host.GetCanvasItem()) { HueTexture = palette, LightTexture = palette };
        var targets = new RenderTargets();
        targets.InitializeBackground(BuildSolid(new byte[] { 60, 61, 62 }));
        var colours = new Texture2D[12];
        for (int i = 0; i < colours.Length; i++)
            colours[i] = BuildSolid(new[] { (byte)(20 + 19 * i), (byte)(240 - 17 * i), (byte)(9 + 53 * i % 240) });
        var one = new Rectangle(0, 0, 1, 1);
        var plain = new Vector3(0, 0, 1);

        async Task<byte[]> Frame(int n, bool over = false, bool reject = false, int fail = 0)
        {
            OrderedWorldCapture.InjectFailure = fail;
            bool complete = false;
            try
            {
                batcher.BeginFrame(deferRetainedHiding: true);
                RenderTarget2D world = targets.WorldRenderTarget;
                batcher.SetRenderTarget(world);
                batcher.Clear(new Color(0, 0, 0, 1));
                batcher.Begin();
                batcher.BeginOrderedWorld(true);
                batcher.Draw(colours[n % 12], new Rectangle(0, 0, world.Width, world.Height), one, plain, 0);
                batcher.Draw(colours[(n + 5) % 12], new Rectangle(3 + n, 7, 9, 13), one, plain, 0);
                batcher.Draw(colours[(n + 7) % 12], new Rectangle(14, 5 + n, 17, 6), one, new Vector3(0, 0, 0.5f), 0);

                if (reject)
                {
                    batcher.ClipBegin(1, 1, 30, 30);
                    batcher.Draw(colours[(n + 9) % 12], new Rectangle(0, 0, 8, 8), one, plain, 0);
                    batcher.ClipEnd();
                }

                batcher.EndOrderedWorld();
                if (over) batcher.Draw(colours[(n + 3) % 12], new Rectangle(20, 22, 7, 9), one, plain, 0);
                batcher.End();
                batcher.SetRenderTarget(targets.UiRenderTarget);
                batcher.Clear(new Color(0, 0, 0, 0));
                batcher.Begin();
                batcher.Draw(colours[(n + 1) % 12], new Rectangle(2, 2, 4, 3), one, plain, 0);
                batcher.End();
                batcher.SetRenderTarget(null);
                targets.Draw(batcher);
                complete = true;
            }
            finally { batcher.EndFrame(complete); }

            await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
            OrderedWorldCapture.InjectFailure = 0;
            using Image image = window.GetTexture().GetImage();
            return image.GetData();
        }

        async Task Same(string what, int n, bool shown = true, bool drawn = true, bool over = false, bool reject = false, int fail = 0)
        {
            UltimaBatcher2D.DirectDepthWorld = false;
            byte[] want = await Frame(n, over, reject);
            // Another frame in between: the target then holds a picture that is not this one.
            await Frame(n + 1);
            UltimaBatcher2D.DirectDepthWorld = true;
            await Frame(n + 2);
            long passes = OrderedWorldCapture.FramesDrawn;
            byte[] got = await Frame(n, over, reject, fail);
            bool usedDirect = targets.WorldRenderTarget.ViewportNode.RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled;
            CheckThat($"direct world, {what}: same picture", want.AsSpan().SequenceEqual(got), $"{Differing(want, got)} pixels differ");
            CheckThat($"direct world, {what}: path", usedDirect == shown && OrderedWorldCapture.FramesDrawn - passes == (drawn ? 1 : 0),
                $"direct={usedDirect}, passes +{OrderedWorldCapture.FramesDrawn - passes}, last fallback: {OrderedWorldCapture.LastFallback}");
        }

        try
        {
            OrderedWorldCapture.Enabled = true;

            foreach ((Rectangle world, float dpi) in new[]
            {
                (new Rectangle(8, 4, 48, 48), 1f), (new Rectangle(0, 0, 64, 56), 1f), (new Rectangle(4, 2, 24, 24), 2f), (new Rectangle(5, 3, 32, 32), 1.5f),
            })
            {
                string size = $"{world.Width}x{world.Height} at {dpi}";
                targets.EnsureSizes(host, new Rectangle(0, 0, 64, 56), world, dpi);
                // The first direct frame of a size: the pass changes its picture's size inside this frame.
                UltimaBatcher2D.DirectDepthWorld = true;
                byte[] first = await Frame(6);
                UltimaBatcher2D.DirectDepthWorld = false;
                byte[] again = await Frame(6);
                CheckThat($"direct world, first frame of {size}: same picture", first.AsSpan().SequenceEqual(again), $"{Differing(first, again)} pixels differ");
                await Same(size, 0);
                await Same($"{size}, failed before the upload", 1, drawn: false, fail: 1);
                await Same($"{size}, failed after recording", 2, drawn: false, fail: 2);
                await Same($"{size}, after a failure", 3);
                await Same($"{size}, something over the world", 4, shown: false, over: true);
                await Same($"{size}, refused while recording", 5, shown: false, drawn: false, reject: true);
                await Same($"{size}, after a refusal", 6);
            }

            // Failures in a row, each with its own world.
            targets.EnsureSizes(host, new Rectangle(0, 0, 64, 56), new Rectangle(8, 4, 48, 48), 1f);
            var expected = new byte[4][];
            UltimaBatcher2D.DirectDepthWorld = false;
            for (int i = 0; i < 4; i++) expected[i] = await Frame(i);
            UltimaBatcher2D.DirectDepthWorld = true;
            for (int i = 0; i < 4; i++)
            {
                byte[] got = await Frame(i, fail: 2);
                CheckThat($"direct world, failure {i + 1} in a row: same picture", expected[i].AsSpan().SequenceEqual(got), $"{Differing(expected[i], got)} pixels differ");
            }

            // What a probe that reads the world target relies on.
            await Frame(7);
            UltimaBatcher2D.DirectDepthWorld = false;
            byte[] shownFrame = await Frame(8);
            using Image target = targets.WorldRenderTarget.Texture.GetImage();
            using Image whole = Image.CreateFromData(64, 56, false, window.GetTexture().GetImage().GetFormat(), shownFrame);
            CheckThat("the world target is drawn again with the switch off", target.GetPixel(40, 40).IsEqualApprox(whole.GetPixel(48, 44)),
                $"{target.GetPixel(40, 40)} against {whole.GetPixel(48, 44)}");
        }
        finally
        {
            OrderedWorldCapture.InjectFailure = 0;
            UltimaBatcher2D.DirectDepthWorld = direct;
            OrderedWorldCapture.Enabled = old;
            batcher.Dispose();
            targets.Dispose();
            foreach (Texture2D colour in colours) colour.Dispose();
            window.QueueFree();
        }
    }

    private static int Differing(byte[] a, byte[] b)
    {
        int size = a.Length / (64 * 56), count = Math.Abs(a.Length - b.Length);
        for (int i = 0; i + size <= Math.Min(a.Length, b.Length); i += size)
            if (!a.AsSpan(i, size).SequenceEqual(b.AsSpan(i, size))) count++;
        return count;
    }
}
