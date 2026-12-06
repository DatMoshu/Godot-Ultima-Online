// SPDX-License-Identifier: BSD-2-Clause

// Debug builds only: these steps place and remove things on a shard, so no exported client carries them.
#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Game.UI.Controls;
using GUO.Game.UI.Gumps;
using GUO.Input.Touch;
using GUO.Input.Touch.Modern;

namespace GUO.Host;

/// <summary>
/// The content review's fixtures (tools/content_review): open one of GUO's own
/// surfaces by name, and write down what is on screen so a picture of it can be
/// checked. Reached only through ShotDump steps (surface:, surfaces:, mark,
/// sweep, use), so nothing here runs unless GUO_SHOT_DUMP is set.
/// </summary>
internal static class ReviewFixtures
{
    private static readonly HashSet<Gump> _before = new();
    private static readonly HashSet<uint> _serials = new();
    private static readonly HashSet<ulong> _nodes = new();
    private const int Reach = 14;

    // Sweep removes only what this case made. It refuses when the character has moved since the
    // mark (everything around a new place looks new) or when there is more than a case can place.
    private const int MaxSweep = 12;
    private static int _markX = -1, _markY = -1;
    private static bool _placed;

    /// <summary>Remember the gumps and the world objects that are here now.</summary>
    public static string Mark(World world)
    {
        _before.Clear();
        _serials.Clear();

        foreach (Gump g in UIManager.Gumps)
        {
            _before.Add(g);
        }

        foreach (uint s in world.Items.Keys)
        {
            _serials.Add(s);
        }

        foreach (uint s in world.Mobiles.Keys)
        {
            _serials.Add(s);
        }

        _nodes.Clear();
        _markX = world.Player.X;
        _markY = world.Player.Y;
        _placed = false;

        foreach (Godot.Node node in Client.Game.GetChildren())
        {
            _nodes.Add(node.GetInstanceId());
        }

        return $"mark: {_before.Count} gumps, {_serials.Count} objects";
    }

    /// <summary>Open the named surface. "clear" and "close" shut what is open.</summary>
    public static string Open(World world, string spec)
    {
        int colon = spec.IndexOf(':');
        string id = colon < 0 ? spec : spec.Substring(0, colon);
        string arg = colon < 0 ? "" : spec.Substring(colon + 1);
        Profile profile = ProfileManager.CurrentProfile;

        switch (id)
        {
            case "clear":
                return Clear(all: true);
            case "close":
                return Clear(all: false);
            case "art":
                {
                    // Stock gump art at 1x, side by side: the reference crops a review compares against.
                    var sheet = new Gump(world, 0, 0) { X = 40, Y = 60, CanMove = false, AcceptMouseInput = false };
                    int x = 0, y = 0, row = 8, wide = 8;

                    foreach (string token in arg.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (token.StartsWith('@'))
                        {
                            string[] at = token.Substring(1).Split('/');
                            sheet.X = int.Parse(at[0]);
                            sheet.Y = int.Parse(at[1]);
                            continue;
                        }

                        ushort graphic = Convert.ToUInt16(token.Trim(), token.Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 16 : 10);

                        if (Client.Game.UO.Gumps.GetGump(graphic).Texture == null)
                        {
                            sheet.Dispose();

                            return $"art: FAIL gump art 0x{graphic:X4} is not in the client data";
                        }

                        var pic = new GumpPic(x, y, graphic, 0);

                        if (x > 0 && x + pic.Width > 640)
                        {
                            x = 0;
                            y += row + 6;
                            row = 8;
                            pic.X = x;
                            pic.Y = y;
                        }

                        sheet.Add(pic);
                        x += Math.Max(pic.Width, 8) + 6;
                        wide = Math.Max(wide, x);
                        row = Math.Max(row, pic.Height);
                    }

                    sheet.Width = wide;
                    sheet.Height = y + row;
                    UIManager.Add(sheet);
                }
                break;
            case "uoplus":
                UoPlusOptionsGump.Open(world, Enum.Parse<GuoSection>(arg.Length == 0 ? "All" : arg, true));
                break;
            case "water_quick":
                WaterQuickGump.Open(world);
                break;
            case "voice":
                UIManager.Add(new VoiceGump(world));
                break;
            case "musiczone":
                UIManager.Add(new MusicZoneGump(world));
                break;
            case "sfxzone":
                UIManager.Add(new MusicZoneGump(world, true));
                break;
            case "splat_placer":
                UIManager.Add(new SplatPlacerGump(world));
                break;
            case "paperdoll":
                GameActions.OpenPaperdoll(world, world.Player);
                break;
            case "status":
                GameActions.OpenStatusBar(world);
                break;
            case "backpack":
                GameActions.OpenBackpack(world);
                break;
            case "journal":
                GameActions.OpenJournal(world);
                break;
            case "worldmap":
                GameActions.OpenWorldMap(world);
                break;
            case "minimap":
                GameActions.OpenMiniMap(world);
                break;
            case "grid_container":
                {
                    Item pack = world.Player.FindItemByLayer(Layer.Backpack);
                    ContainerGump classic = pack == null ? null : UIManager.GetGump<ContainerGump>(pack.Serial);

                    if (classic == null)
                    {
                        return "grid_container: FAIL the backpack is not open (surface:backpack first)";
                    }

                    UIManager.Add(new GridContainerGump(world, pack.Serial, classic.Graphic) { X = classic.X + classic.Width + 20, Y = classic.Y });
                }
                break;
            case "gump_layout":
                {
                    Gump owner = UIManager.GetGump<PaperDollGump>(world.Player.Serial);

                    if (owner == null)
                    {
                        return "gump_layout: FAIL the paperdoll is not open (surface:paperdoll first)";
                    }

                    UIManager.Add(new GumpLayoutGump(owner));
                }
                break;
            case "undo_toast":
                {
                    Gump closed = UIManager.GetGump<PaperDollGump>(world.Player.Serial);

                    if (closed == null)
                    {
                        return "undo_toast: FAIL the paperdoll is not open (surface:paperdoll first)";
                    }

                    UndoToast.Show(closed);
                }
                break;
            case "window_menu":
                {
                    Gump owner = UIManager.GetGump<PaperDollGump>(world.Player.Serial);

                    if (owner == null)
                    {
                        return "window_menu: FAIL the paperdoll is not open (surface:paperdoll first)";
                    }

                    WindowMenu.Open(owner);
                }
                break;
            case "options":
                {
                    profile.ModernGumpsOff = !string.Equals(arg, "modern", StringComparison.OrdinalIgnoreCase);
                    UIManager.GetGump<OptionsGump>()?.Dispose();
                    GameActions.OpenSettings(world);

                    if (int.TryParse(arg, out int page))
                    {
                        UIManager.GetGump<OptionsGump>()?.ChangePage(page);
                    }
                }
                break;
            case "modern_scripts":
                ModernScripts.Show(world);
                break;
            case "modern_authored":
                {
                    string path = arg.Length == 0 ? "res://assets/ui/examples/quest.gump.json" : arg;
                    using Godot.FileAccess file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);

                    if (file == null)
                    {
                        return $"modern_authored: FAIL cannot read {path}";
                    }

                    ModernAuthoredGump.Show(world, GUO.UI.Authoring.GumpDocument.Parse(file.GetAsText()), _ => { });
                }
                break;
            case "store":
                GUO.Store.StoreWindow.Open();
                break;
#if GUO_LABS
            case "lighting_clock":
                UIManager.Add(new GUO.Labs.LightingClock.LiveLightingClockGump(world, profile, save: false));
                break;
            case "mobile_inspector":
                GUO.Labs.MobileDebug.MobileInspector.Open(world);
                break;
#endif
            default:
                return $"surface {id}: FAIL unknown surface";
        }

        return $"surface {spec}: opened";
    }

    /// <summary>A case is about to place something: only then may sweep remove anything.</summary>
    public static void Placing() => _placed = true;

    /// <summary>Put one of TYPE in the player's pack, as a deed or a ball is carried.</summary>
    public static string Give(World world, string type, Action<uint, Action> later)
    {
        uint self = world.Player.Serial;
        _placed = true;
        GameActions.Say($"[addtopack {type}");
        later(500, () => world.TargetManager.Target(self));

        return $"give: {type}";
    }

    /// <summary>Double-click the newest thing put on the ground since the mark, as a player opens a stone or a deed.</summary>
    public static string Use(World world)
    {
        Item best = null;
        uint pack = world.Player.FindItemByLayer(Layer.Backpack)?.Serial ?? 0;

        foreach (Item item in world.Items.Values)
        {
            bool mine = item.OnGround ? item.Distance <= Reach : item.Container == pack;

            if (mine && !_serials.Contains(item.Serial) && (best == null || item.Serial > best.Serial))
            {
                best = item;
            }
        }

        if (best == null)
        {
            Mobile npc = null;

            foreach (Mobile mobile in world.Mobiles.Values)
            {
                if (mobile != world.Player && !_serials.Contains(mobile.Serial) && mobile.Distance <= Reach && (npc == null || mobile.Serial > npc.Serial))
                {
                    npc = mobile;
                }
            }

            if (npc == null)
            {
                return "use: FAIL nothing new in the world";
            }

            GameActions.DoubleClick(world, npc.Serial);

            return $"use: mobile 0x{npc.Graphic:X4} serial 0x{npc.Serial:X8} at {npc.X},{npc.Y},{npc.Z}";
        }

        GameActions.DoubleClick(world, best.Serial);

        return $"use: 0x{best.Graphic:X4} serial 0x{best.Serial:X8} at {best.X},{best.Y},{best.Z}";
    }

    /// <summary>Remove what was put in the world since the mark, one staff command at a time.</summary>
    public static string Sweep(World world, Action<uint, Action> later)
    {
        var mine = new List<uint>();
        uint pack = world.Player.FindItemByLayer(Layer.Backpack)?.Serial ?? 0;

        if (!_placed)
        {
            return "sweep: nothing was placed since the mark";
        }

        if (world.Player.X != _markX || world.Player.Y != _markY)
        {
            return $"sweep: FAIL refused, the character moved since the mark ({_markX},{_markY} to {world.Player.X},{world.Player.Y})";
        }

        foreach (Item item in world.Items.Values)
        {
            if (!_serials.Contains(item.Serial) && (item.OnGround ? item.Distance <= Reach : item.Container == pack))
            {
                mine.Add(item.Serial);
            }
        }

        foreach (Mobile mobile in world.Mobiles.Values)
        {
            if (mobile != world.Player && !_serials.Contains(mobile.Serial) && mobile.Distance <= Reach)
            {
                mine.Add(mobile.Serial);
            }
        }

        if (mine.Count > MaxSweep)
        {
            return $"sweep: FAIL refused, {mine.Count} new objects is more than a case places ({MaxSweep})";
        }

        uint at = 0;

        foreach (uint serial in mine)
        {
            uint target = serial;
            later(at, () => GameActions.Say("[remove"));
            later(at + 450, () => world.TargetManager.Target(target));
            at += 900;
        }

        return $"sweep: {mine.Count} objects, {at} ms";
    }

    /// <summary>What is on screen, for the checks: every visible gump, its controls and whether their art loaded.</summary>
    public static string Dump(World world, string path)
    {
        Godot.Vector2I size = ((Godot.SceneTree)Godot.Engine.GetMainLoop()).Root.Size;
        var gumps = new List<object>();

        foreach (Gump g in UIManager.Gumps)
        {
            if (g.IsDisposed || !g.IsVisible)
            {
                continue;
            }

            var controls = new List<object>();
            int budget = 600;
            Walk(g, 0, controls, ref budget);
            gumps.Add(new
            {
                type = g.GetType().Name,
                x = g.ScreenCoordinateX,
                y = g.ScreenCoordinateY,
                w = g.Width,
                h = g.Height,
                server = g.ServerSerial,
                opened = !_before.Contains(g),
                truncated = budget <= 0,
                controls,
            });
        }

        var objects = new List<object>();

        foreach (Item item in world.Items.Values)
        {
            if (item.OnGround && !_serials.Contains(item.Serial) && item.Distance <= Reach)
            {
                objects.Add(new { kind = item.IsMulti ? "multi" : "item", graphic = (int)item.Graphic, hue = (int)item.Hue, x = (int)item.X, y = (int)item.Y, z = (int)item.Z, name = item.Name });
            }
        }

        foreach (Mobile mobile in world.Mobiles.Values)
        {
            if (mobile != world.Player && !_serials.Contains(mobile.Serial) && mobile.Distance <= Reach)
            {
                objects.Add(new { kind = "mobile", graphic = (int)mobile.Graphic, hue = (int)mobile.Hue, x = (int)mobile.X, y = (int)mobile.Y, z = (int)mobile.Z, name = mobile.Name });
            }
        }

        Mobile player = world.Player;
        var doc = new
        {
            viewport = new[] { size.X, size.Y },
            modern = ModernGump.IsOpen ? ModernGump.Current.GetType().Name : null,
            window_menu = WindowMenu.IsOpen,
            postfx_menu = GUO.Renderer.PostFx.PostFxMenu.IsOpen,
            godot = Overlays().Select(n => n.GetType().Name).ToArray(),
            player = player == null ? null : new int[] { player.X, player.Y, player.Z },
            gumps,
            objects,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(doc));

        return $"surfaces: {gumps.Count} gumps -> {Path.GetFileName(path)}";
    }

    private static void Walk(Control parent, int depth, List<object> into, ref int budget)
    {
        foreach (Control c in parent.Children)
        {
            if (budget-- <= 0)
            {
                return;
            }

            if (c.IsDisposed || !c.IsVisible)
            {
                continue;
            }

            int graphic = c switch
            {
                GumpPic pic => pic.Graphic,
                GumpPicTiled tiled => tiled.Graphic,
                ResizePic frame => frame.Graphic,
                Button button => button.ButtonGraphicNormal,
                _ => -1,
            };
            bool loaded = graphic < 0 || Client.Game.UO.Gumps.GetGump((uint)graphic).Texture != null;
            string text = c switch
            {
                Label label => label.Text,
                _ => null,
            };
            into.Add(new
            {
                type = c.GetType().Name,
                depth,
                x = c.ScreenCoordinateX,
                y = c.ScreenCoordinateY,
                w = c.Width,
                h = c.Height,
                page = c.Page,
                graphic,
                loaded,
                text,
            });

            if (depth < 5)
            {
                Walk(c, depth + 1, into, ref budget);
            }
        }
    }

    /// <summary>Godot windows and layers put up since the mark: the Store, an inspector, a menu.</summary>
    private static List<Godot.Node> Overlays()
    {
        var found = new List<Godot.Node>();

        foreach (Godot.Node node in Client.Game.GetChildren())
        {
            if ((node is Godot.CanvasLayer || node is Godot.Window) && !_nodes.Contains(node.GetInstanceId()) && !node.IsQueuedForDeletion())
            {
                found.Add(node);
            }
        }

        return found;
    }

    private static string Clear(bool all)
    {
        int closed = 0;

        if (GUO.Renderer.PostFx.PostFxMenu.IsOpen)
        {
            GUO.Renderer.PostFx.PostFxMenu.Toggle();
            closed++;
        }

        if (!all)
        {
            foreach (Godot.Node node in Overlays())
            {
                node.QueueFree();
                closed++;
            }
        }

        if (ModernGump.IsOpen)
        {
            ModernGump.Current.Close();
            closed++;
        }

        if (WindowMenu.IsOpen)
        {
            WindowMenu.Close();
            closed++;
        }

        foreach (Gump g in UIManager.Gumps.ToArray())
        {
            if (g.IsDisposed || g is WorldViewportGump || g is TopBarGump)
            {
                continue;
            }

            if (all ? g.CanCloseWithRightClick || g.ServerSerial != 0 : !_before.Contains(g))
            {
                g.Dispose();
                closed++;
            }
        }

        return $"{(all ? "clear" : "close")}: {closed} closed";
    }
}
#endif
