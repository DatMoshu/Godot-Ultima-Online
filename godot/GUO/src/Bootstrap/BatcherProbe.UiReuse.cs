// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Threading.Tasks;
using Godot;
using GUO.Renderer;
using Rectangle = GUO.Compat.Rectangle;

namespace GUO.Host;

public partial class BatcherProbe
{
    // GUO_CACHE_UI_PASS (GameController): an interface drawn the same way twice must change nothing native, text boxes
    // included, and then its last picture is shown again. Whatever was drawn or aborted before, that picture must be the
    // one a batcher makes that clears everything in every frame.
    private async Task VerifyUiReuse(Texture2D palette)
    {
        using var kept = new RenderTarget2D(this, 96, 64);
        using var plain = new RenderTarget2D(this, 96, 64);
        using var live = new RenderTarget2D(this, 8, 8);
        using var ui = new UltimaBatcher2D(kept.CanvasItem, isAuxiliaryUiBatcher: true) { HueTexture = palette, LightTexture = palette };
        using var reference = new UltimaBatcher2D(plain.CanvasItem) { HueTexture = palette, LightTexture = palette };
        var colours = new Texture2D[7];
        for (int i = 0; i < colours.Length; i++) colours[i] = BuildSolid(new[] { (byte)(30 + 31 * i), (byte)(250 - 29 * i), (byte)(17 + 61 * i % 230) });
        var multiply = new BlendState { ColorSourceBlend = Blend.DestinationColor, ColorDestinationBlend = Blend.InverseSourceAlpha };
        int reused = 0;
        bool picture = false;
        long uncached = 0;

        void Sprite(UltimaBatcher2D b, Random r) => b.Draw(colours[r.Next(colours.Length)],
            new Rectangle(r.Next(-8, 90), r.Next(-8, 60), r.Next(1, 40), r.Next(1, 30)), null, new Vector3(0, 0, r.Next(3) == 0 ? 0.5f : 1f), 0);

        void Part(UltimaBatcher2D b, Random r, int depth)
        {
            void Inside() { for (int n = r.Next(0, 4); n > 0; n--) { if (depth > 0) Part(b, r, depth - 1); else Sprite(b, r); } }
            switch (r.Next(7))
            {
                case 0: case 1: Sprite(b, r); break;
                case 2: case 3:
                    if (b.ClipBegin(r.Next(-4, 60), r.Next(-4, 40), r.Next(0, 50), r.Next(1, 40))) { Inside(); b.ClipEnd(); }
                    break;
                case 4:
                    b.PushUiTransform(new Transform2D(0f, new Vector2(r.Next(-9, 20), r.Next(-9, 20))));
                    Inside();
                    b.ClipEnd();
                    break;
                case 5:
                    b.SetBlendState(multiply);
                    Sprite(b, r);
                    b.SetBlendState(null);
                    break;
                case 6:
                    b.Draw(colours[r.Next(colours.Length)], new Vector2(r.Next(80), r.Next(50)), null, new Vector3(0, 0, 1), r.Next(6) * 0.4f,
                        Vector2.Zero, r.Next(1, 20), SpriteEffects.None, 0);
                    break;
            }
        }

        void Interface(UltimaBatcher2D b, int seed)
        {
            var r = new Random(seed);
            for (int batches = r.Next(1, 4); batches > 0; batches--)
            {
                b.Begin();
                for (int parts = r.Next(0, 6); parts > 0; parts--) Part(b, r, 2);
                b.End();
            }
        }

        // Always the same: a picture, and a text box with two words in it, as the chat line has.
        void ChatLine(UltimaBatcher2D b)
        {
            b.Begin();
            b.Draw(colours[0], new Rectangle(2, 2, 60, 20), null, new Vector3(0, 0, 1), 0);
            b.ClipBegin(4, 4, 30, 10);
            b.Draw(colours[1], new Rectangle(0, 0, 20, 30), null, new Vector3(0, 0, 1), 0);
            b.Draw(colours[2], new Rectangle(24, 6, 20, 30), null, new Vector3(0, 0, 1), 0);
            b.ClipEnd();
            b.Draw(colours[3], new Rectangle(50, 10, 6, 6), null, new Vector3(0, 0, 1), 0);
            b.End();
        }

        // One frame as GameController draws it; true when the interface counts as unchanged.
        async Task<bool> Frame(Action<UltimaBatcher2D> draw)
        {
            long items = ui.LocalNativeMutations, sent = RetainedCanvasCommands.Submitted + RetainedCanvasCommands.Clears;
            uncached = RetainedCanvasCommands.Uncached;
            ui.BeginFrame(deferRetainedHiding: true, deferAtlasFlush: true);
            draw(ui);
            ui.EndFrame();
            uncached = RetainedCanvasCommands.Uncached - uncached;
            bool same = ui.LocalNativeMutations == items && RetainedCanvasCommands.Submitted + RetainedCanvasCommands.Clears == sent && uncached == 0;
            kept.ViewportNode.RenderTargetUpdateMode = same ? SubViewport.UpdateMode.Disabled : SubViewport.UpdateMode.Always;
            reference.BeginFrame();
            draw(reference);
            await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
            using Image a = kept.Texture.GetImage(), b = plain.Texture.GetImage();
            picture = a.GetData().AsSpan().SequenceEqual(b.GetData());
            if (same) reused++;
            return same;
        }

        try
        {
            await Frame(ChatLine);
            CheckThat("interface with a text box", picture, "differs from a full redraw");
            for (int i = 0; i < 3; i++)
            {
                bool same = await Frame(ChatLine);
                CheckThat($"a text box that stands still changes nothing native, frame {i}", same && picture, $"unchanged {same}, picture {picture}");
            }

            // An aborted frame clears every item, and with that its clip.
            ui.BeginFrame(deferRetainedHiding: true, deferAtlasFlush: true);
            ui.Begin();
            ui.ClipBegin(10, 10, 5, 5);
            ui.EndFrame(completed: false);
            await Frame(ChatLine);
            CheckThat("the text box still clips after an aborted frame", picture, "differs from a full redraw");

            var random = new Random(1226);
            int last = -1, repeated = 0;
            for (int step = 0; step < 240; step++)
            {
                int seed = last >= 0 && random.Next(5) < 2 ? last : random.Next(100000);
                if (step % 19 == 18)
                {
                    ui.BeginFrame(deferRetainedHiding: true, deferAtlasFlush: true);
                    Interface(ui, random.Next(100000));
                    ui.Begin();
                    ui.ClipBegin(random.Next(40), 3, 20, 20);
                    ui.EndFrame(completed: false);
                    last = -1;
                }
                bool same = await Frame(b => Interface(b, seed));
                CheckThat($"random interface {step} (seed {seed})", picture, "differs from a full redraw");
                if (seed == last && uncached == 0)
                {
                    repeated++;
                    CheckThat($"random interface {step} drawn again (seed {seed})", same, "counts as changed");
                }
                last = seed;
            }
            CheckThat("the random interfaces repeat and are reused", repeated > 20 && reused >= repeated, $"{repeated} repeated, {reused} reused");

            // A viewport's picture changes under the same RID, so it may never count as unchanged.
            for (int i = 0; i < 3; i++)
            {
                bool same = await Frame(b =>
                {
                    b.Begin();
                    b.Draw(colours[0], new Rectangle(0, 0, 9, 9), null, new Vector3(0, 0, 1), 0);
                    b.Draw(live.Texture, new Rectangle(9, 9, 9, 9), null, new Vector3(0, 0, 1), 0);
                    b.End();
                });
                CheckThat($"an interface that shows a viewport is always drawn, frame {i}", !same, "counts as unchanged");
            }
            GD.Print($"[batcher-probe] interface reuse: {repeated} repeated frames, {reused} not drawn again");
        }
        finally
        {
            foreach (Texture2D colour in colours) colour.Dispose();
        }
    }
}
