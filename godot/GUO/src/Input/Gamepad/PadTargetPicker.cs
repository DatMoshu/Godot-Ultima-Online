// SPDX-License-Identifier: BSD-2-Clause
// GUO addition, not a port: upstream ClassicUO has no gamepad.

using System;
using System.Collections.Generic;
using Godot;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Input.Touch;
using GUO.Pregame3D;

namespace GUO.Input.Gamepad
{
    /// <summary>
    /// Friendly (LB) and Hostile (RB) tap-and-hold targeting for the Layered
    /// preset. Tap cycles through native world candidates; hold opens a live
    /// candidate list navigated by D-pad and confirmed on release. Selecting a
    /// target updates GUO's native TargetManager selection ONLY and never fires
    /// an attack or commits an ability.
    /// </summary>
    internal static class PadTargetPicker
    {
        public static readonly Color FriendlyColor = new("85C94F");
        public static readonly Color HostileColor = new("E34F49");
        public const int MaxTargetRange = 18;

        private static readonly List<Mobile> _candidates = new();
        private static bool _isOpen;
        private static bool _hostile;
        private static int _index;

        public static bool IsOpen => _isOpen;
        public static bool IsHostileMode => _hostile;
        public static int CandidateCount => _candidates.Count;
        public static int FocusedIndex => _index;
        public static Mobile FocusedCandidate => _isOpen && _index >= 0 && _index < _candidates.Count ? _candidates[_index] : null;

        /// <summary>For probes: last targeting action ("tap:hostile:0x...", "confirm:friendly:0x...", "cleared", "none").</summary>
        public static string LastResult { get; private set; } = "";
        public static int AttacksTriggeredByTargeting { get; private set; }

        public static void ResetProbeState()
        {
            LastResult = "";
            AttacksTriggeredByTargeting = 0;
        }

        public static bool IsHostileMobile(Mobile m, Mobile player)
        {
            if (m == null || m.IsDestroyed || m == player)
            {
                return false;
            }

            return m.NotorietyFlag is NotorietyFlag.Gray or NotorietyFlag.Criminal
                or NotorietyFlag.Enemy or NotorietyFlag.Murderer;
        }

        public static bool IsFriendlyMobile(Mobile m, Mobile player)
        {
            if (m == null || m.IsDestroyed)
            {
                return false;
            }

            if (m == player)
            {
                return true;
            }

            return m.NotorietyFlag is NotorietyFlag.Innocent or NotorietyFlag.Ally or NotorietyFlag.Invulnerable;
        }

        private static int TileDistance(Mobile a, Mobile b) =>
            a == null || b == null ? int.MaxValue : Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

        public static List<Mobile> GatherCandidates(World world, bool hostile)
        {
            var list = new List<Mobile>();
            if (world == null || world.Player == null)
            {
                return list;
            }

            foreach (Mobile m in world.Mobiles.Values)
            {
                if (m == null || m.IsDestroyed)
                {
                    continue;
                }

                if (m != world.Player && TileDistance(m, world.Player) > MaxTargetRange)
                {
                    continue;
                }

                bool match = hostile ? IsHostileMobile(m, world.Player) : IsFriendlyMobile(m, world.Player);
                if (match)
                {
                    list.Add(m);
                }
            }

            list.Sort((a, b) =>
            {
                // Keep self at the end of friendly list so nearby allies come first.
                if (!hostile)
                {
                    if (a == world.Player && b != world.Player) return 1;
                    if (b == world.Player && a != world.Player) return -1;
                }

                int d = TileDistance(a, world.Player).CompareTo(TileDistance(b, world.Player));
                return d != 0 ? d : a.Serial.CompareTo(b.Serial);
            });

            return list;
        }

        /// <summary>Tap LB/RB: cycle to the next valid friendly or hostile candidate without attacking.</summary>
        public static Mobile CycleNext(bool hostile)
        {
            World world = Client.Game?.UO?.World;
            if (world == null || world.Player == null)
            {
                LastResult = "none";
                return null;
            }

            List<Mobile> list = GatherCandidates(world, hostile);
            bool cursor = world.TargetManager.IsTargeting;
            if (list.Count == 0)
            {
                // A target cursor with nobody of that kind around: aim it at the last target, as Classic LB did.
                if (cursor && world.TargetManager.LastTargetInfo.IsEntity && world.Get(world.TargetManager.LastTargetInfo.Serial) != null)
                {
                    world.TargetManager.TargetLast();
                    LastResult = (hostile ? "tap:hostile" : "tap:friendly") + ":none:sent-last";
                    GD.Print($"[GUO] pad target: {LastResult}");
                    return null;
                }

                LastResult = hostile ? "tap:hostile:none" : "tap:friendly:none";
                if (world.InGame)
                {
                    GameActions.Print(world, hostile ? "No hostile targets nearby." : "No friendly targets nearby.", 0x3B2, MessageType.System);
                }

                return null;
            }

            uint current = world.TargetManager.SelectedTarget;
            int at = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Serial == current)
                {
                    at = i;
                    break;
                }
            }

            // With a target cursor up a tap commits: the current pick if it is of this kind, else the nearest.
            // Without one a tap cycles. (Hold LB/RB for the list to choose someone else for the cursor.)
            Mobile next = cursor ? list[Math.Max(at, 0)] : list[(at + 1) % list.Count];
            SelectOnly(world, next);
            LastResult = $"tap:{(hostile ? "hostile" : "friendly")}:0x{next.Serial:X8}" + SendCursor(world, next);
            GD.Print($"[GUO] pad target: {LastResult} ({NameOf(next)})");
            View.UpdateBanner();
            return next;
        }

        /// <summary>Hold LB/RB: open candidate list for D-pad navigation and release confirmation.</summary>
        public static void Open(bool hostile)
        {
            World world = Client.Game?.UO?.World;
            if (world == null || world.Player == null)
            {
                return;
            }

            _hostile = hostile;
            _candidates.Clear();
            _candidates.AddRange(GatherCandidates(world, hostile));
            _index = 0;

            uint current = world.TargetManager.SelectedTarget;
            for (int i = 0; i < _candidates.Count; i++)
            {
                if (_candidates[i].Serial == current)
                {
                    _index = i;
                    break;
                }
            }

            _isOpen = true;
            View.ShowList();
            GD.Print($"[GUO] pad target picker: open {(hostile ? "HOSTILE" : "FRIENDLY")} ({_candidates.Count} candidates)");
        }

        public static void Navigate(int delta)
        {
            if (!_isOpen || _candidates.Count == 0)
            {
                return;
            }

            _index = ((_index + delta) % _candidates.Count + _candidates.Count) % _candidates.Count;
            View.RefreshList();
        }

        /// <summary>Release LB/RB while picker is open: revalidate candidate and select without attacking.</summary>
        public static Mobile ConfirmRelease()
        {
            if (!_isOpen)
            {
                return null;
            }

            World world = Client.Game?.UO?.World;
            Mobile chosen = _index >= 0 && _index < _candidates.Count ? _candidates[_index] : null;
            Close();

            if (world == null || chosen == null || chosen.IsDestroyed || world.Mobiles.Get(chosen.Serial) == null)
            {
                LastResult = "confirm:stale";
                if (world != null && world.InGame)
                {
                    GameActions.Print(world, "Target is no longer available.", 0x22, MessageType.System);
                }

                return null;
            }

            SelectOnly(world, chosen);
            LastResult = $"confirm:{(_hostile ? "hostile" : "friendly")}:0x{chosen.Serial:X8}" + SendCursor(world, chosen);
            GD.Print($"[GUO] pad target: {LastResult} ({NameOf(chosen)})");
            View.UpdateBanner();
            return chosen;
        }

        /// <summary>
        /// A spell, skill or item asked for a target: send it to the pick (the radar does the same).
        /// Only an open cursor is answered; with none this does nothing, so picking never attacks.
        /// </summary>
        private static string SendCursor(World world, Mobile m)
        {
            if (world?.TargetManager == null || !world.TargetManager.IsTargeting || m == null)
            {
                return "";
            }

            world.TargetManager.Target(m.Serial);
            return ":sent";
        }

        public static void Cancel()
        {
            if (!_isOpen)
            {
                return;
            }

            LastResult = "cancelled";
            Close();
        }

        public static void Close()
        {
            _isOpen = false;
            _candidates.Clear();
            _index = 0;
            View.HideList();
        }

        /// <summary>
        /// Update GUO's native selection fields without attacking or committing any ability.
        /// Mirrors MacroManager.SetLastTarget.
        /// </summary>
        public static void SelectOnly(World world, Mobile m)
        {
            if (world == null || m == null || m.IsDestroyed)
            {
                return;
            }

            world.TargetManager.NewTargetSystemSerial = m.Serial;
            world.TargetManager.SelectedTarget = m.Serial;
            world.TargetManager.LastTargetInfo.SetEntity(m.Serial);

            if (world.InGame && world.Player != null)
            {
                GameActions.MessageOverhead(world, $"Target: {NameOf(m)}", Notoriety.GetHue(m.NotorietyFlag), world.Player);
            }
        }

        /// <summary>Per-frame revalidation: clear stale selection on despawn and refresh UI.</summary>
        public static void Update()
        {
            World world = Client.Game?.UO?.World;
            if (world == null || world.Player == null)
            {
                if (_isOpen) Close();
                View.HideBanner();
                return;
            }

            uint serial = world.TargetManager.SelectedTarget;
            if (SerialHelper.IsValid(serial))
            {
                Entity ent = world.Get(serial);
                if (ent == null || ent.IsDestroyed)
                {
                    world.TargetManager.SelectedTarget = 0;
                    world.TargetManager.NewTargetSystemSerial = 0;
                    world.TargetManager.LastTargetInfo.Clear();
                    LastResult = "cleared:despawn";
                }
            }

            if (_isOpen)
            {
                // Drop despawned entries live while picker is held open.
                for (int i = _candidates.Count - 1; i >= 0; i--)
                {
                    if (_candidates[i] == null || _candidates[i].IsDestroyed || world.Mobiles.Get(_candidates[i].Serial) == null)
                    {
                        _candidates.RemoveAt(i);
                    }
                }

                if (_candidates.Count == 0)
                {
                    _index = 0;
                }
                else
                {
                    _index = Math.Clamp(_index, 0, _candidates.Count - 1);
                }

                View.RefreshList();
            }

            View.UpdateBanner();
        }

        public static string NameOf(Mobile m)
        {
            if (m == null) return "";
            string n = (m.Name ?? "").Trim();
            return n.Length > 0 ? n : $"Mobile 0x{m.Serial:X}";
        }

        private static class View
        {
            private static PanelContainer _listCard;
            private static VBoxContainer _listCol;
            private static PanelContainer _banner;
            private static HBoxContainer _bannerRow;
            private static Label _bannerMarker, _bannerName, _bannerMeta;

            private static StyleBoxFlat DarkBox(Color border) => new()
            {
                BgColor = new Color(0.08f, 0.09f, 0.11f, 0.92f),
                BorderColor = border,
                BorderWidthLeft = 2,
                BorderWidthRight = 2,
                BorderWidthTop = 2,
                BorderWidthBottom = 2,
                CornerRadiusTopLeft = 4,
                CornerRadiusTopRight = 4,
                CornerRadiusBottomLeft = 4,
                CornerRadiusBottomRight = 4,
                ContentMarginLeft = 8,
                ContentMarginRight = 8,
                ContentMarginTop = 5,
                ContentMarginBottom = 5,
            };

            public static void ShowList()
            {
                PadOverlay layer = PadOverlay.Get();
                if (layer == null || !PadArt.Warm())
                {
                    return;
                }

                if (_listCard == null || !GodotObject.IsInstanceValid(_listCard))
                {
                    _listCard = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Name = "PadTargetPicker" };
                    _listCol = Overlay.Column(3);
                    _listCard.AddChild(_listCol);
                    layer.Ui.AddChild(_listCard);
                }

                _listCard.Visible = true;
                RefreshList();
            }

            public static void HideList()
            {
                if (_listCard != null && GodotObject.IsInstanceValid(_listCard))
                {
                    _listCard.Visible = false;
                }
            }

            public static void RefreshList()
            {
                if (_listCard == null || !GodotObject.IsInstanceValid(_listCard) || !_listCard.Visible)
                {
                    return;
                }

                Color accent = _hostile ? HostileColor : FriendlyColor;
                string badge = _hostile ? "[!] HOSTILE TARGETS (RB)" : "[+] FRIENDLY TARGETS (LB)";
                _listCard.AddThemeStyleboxOverride("panel", DarkBox(accent));

                foreach (Node n in _listCol.GetChildren())
                {
                    _listCol.RemoveChild(n);
                    n.QueueFree();
                }

                _listCol.AddChild(Overlay.Text(badge, accent));

                if (_candidates.Count == 0)
                {
                    _listCol.AddChild(Overlay.Text("No candidates in range", Colors.LightGray));
                }
                else
                {
                    int maxShow = Math.Min(8, _candidates.Count);
                    int start = Math.Max(0, Math.Min(_index - 3, _candidates.Count - maxShow));
                    for (int i = start; i < start + maxShow; i++)
                    {
                        Mobile m = _candidates[i];
                        bool lit = i == _index;
                        string hp = m.HitsMax > 0 ? $"  HP {m.Hits}/{m.HitsMax}" : "";
                        string line = $"{(lit ? "> " : "  ")}{NameOf(m)} ({m.Distance}t){hp}";
                        _listCol.AddChild(Overlay.Text(line, lit ? accent : Colors.White));
                    }
                }

                _listCol.AddChild(Overlay.Text("D-pad: select   Release: confirm (no attack)   B: cancel", new Color(0.75f, 0.75f, 0.78f)));

                Rect2 view = PadOverlay.WorldRect;
                _listCard.ResetSize();
                Vector2 sz = _listCard.GetCombinedMinimumSize();
                _listCard.Size = sz;
                _listCard.Position = new Vector2(
                    Mathf.Round(view.GetCenter().X - sz.X / 2f),
                    Mathf.Round(view.Position.Y + 42f));
            }

            public static void UpdateBanner()
            {
                World world = Client.Game?.UO?.World;
                bool show = PadBindings.IsLayered
                    && InputMode.Current == InputKind.Gamepad
                    && world != null && world.InGame && world.Player != null
                    && !PadScreen.IsOpen && !PadWizard.IsOpen && !PadCalibration.IsOpen && !PadLayeredEditor.IsOpen
                    && SerialHelper.IsValid(world.TargetManager.SelectedTarget);

                Mobile target = show ? world.Mobiles.Get(world.TargetManager.SelectedTarget) : null;
                if (target == null || target.IsDestroyed)
                {
                    HideBanner();
                    return;
                }

                PadOverlay layer = PadOverlay.Get();
                if (layer == null || !PadArt.Warm())
                {
                    return;
                }

                if (_banner == null || !GodotObject.IsInstanceValid(_banner))
                {
                    _banner = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Name = "PadTargetBanner" };
                    _bannerRow = Overlay.Row(8);
                    _bannerMarker = Overlay.Text("", Colors.White);
                    _bannerName = Overlay.Text("", Colors.White);
                    _bannerMeta = Overlay.Text("", Colors.LightGray);
                    _bannerRow.AddChild(_bannerMarker);
                    _bannerRow.AddChild(_bannerName);
                    _bannerRow.AddChild(_bannerMeta);
                    _banner.AddChild(_bannerRow);
                    layer.Ui.AddChild(_banner);
                }

                bool hostile = IsHostileMobile(target, world.Player);
                Color accent = hostile ? HostileColor : FriendlyColor;
                _banner.AddThemeStyleboxOverride("panel", DarkBox(accent));
                _bannerMarker.Text = hostile ? "[!] HOSTILE" : "[+] FRIENDLY";
                _bannerMarker.AddThemeColorOverride("font_color", accent);
                _bannerName.Text = NameOf(target);
                _bannerName.AddThemeColorOverride("font_color", Colors.White);
                string hp = target.HitsMax > 0 ? $" | HP {target.Hits}/{target.HitsMax}" : "";
                _bannerMeta.Text = $"{target.Distance}t{hp}";
                _bannerMeta.AddThemeColorOverride("font_color", new Color(0.82f, 0.84f, 0.88f));

                _banner.Visible = true;
                _banner.ResetSize();
                Vector2 sz = _banner.GetCombinedMinimumSize();
                Rect2 view = PadOverlay.WorldRect;
                _banner.Size = sz;
                _banner.Position = new Vector2(
                    Mathf.Round(view.GetCenter().X - sz.X / 2f),
                    Mathf.Round(view.Position.Y + 10f));
            }

            public static void HideBanner()
            {
                if (_banner != null && GodotObject.IsInstanceValid(_banner))
                {
                    _banner.Visible = false;
                }
            }
        }
    }
}
