// SPDX-License-Identifier: BSD-2-Clause
// GUO addition, not a port: upstream ClassicUO has no gamepad.

using System;
using System.Collections.Generic;
using Godot;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;

namespace GUO.Input.Gamepad
{
    /// <summary>Controller routing preset: Classic (GUO default) or Layered (WoW Forever-inspired quick access).</summary>
    internal enum PadPreset
    {
        Classic = 0,
        Layered = 1
    }

    /// <summary>The four trigger layers of the Layered preset.</summary>
    internal enum PadLayer
    {
        Base = 0,
        LT = 1,
        RT = 2,
        LTRT = 3
    }

    /// <summary>Curated UO activity templates that can be loaded into any Layered set.</summary>
    internal enum PadActivityTemplate
    {
        PvM = 0,
        PvP = 1,
        Boating = 2,
        HarvestCraft = 3,
        Tamer = 4
    }

    /// <summary>The eight physical slots per layer (D-pad + face buttons).</summary>
    internal enum PadSlot
    {
        DpadUp = 0,
        DpadDown = 1,
        DpadLeft = 2,
        DpadRight = 3,
        FaceA = 4,
        FaceB = 5,
        FaceX = 6,
        FaceY = 7
    }

    /// <summary>Metadata for a resolved or cataloged native GUO action.</summary>
    internal readonly record struct PadActionInfo(
        string Id,
        string Label,
        string ShortLabel,
        string Category,
        ushort IconArt,
        bool Available,
        bool SupportsRepeat);

    /// <summary>
    /// Native GUO action catalog and dispatcher for Layered preset slots.
    /// Action IDs are stable strings (e.g. "action:bandage_self", "spell:4",
    /// "skill:17", "macro:HealSelf"). Missing or unknown IDs resolve as
    /// unavailable rather than crashing or losing the saved slot ID.
    /// </summary>
    internal static class PadLayeredActions
    {
        public const string UseContextId = "action:use_context";
        public const string CancelId = "action:cancel";
        public const string AttackSelectedId = "action:attack_selected";
        public const string UseSelectedId = "action:use_selected";
        public const string BandageSelfId = "action:bandage_self";
        public const string BandageTargetId = "action:bandage_target";
        public const string ArmDisarmId = "action:arm_disarm";
        public const string EquipLastWeaponId = "action:equip_last";
        public const string WarModeId = "action:war_mode";
        public const string AlwaysRunId = "action:always_run";
        public const string LastObjectId = "action:last_object";
        public const string LastSpellId = "action:last_spell";
        public const string LastTargetId = "action:last_target";
        public const string TargetSelfId = "action:target_self";
        public const string PrimaryAbilityId = "action:primary_ability";
        public const string SecondaryAbilityId = "action:secondary_ability";
        public const string OpenDoorId = "action:open_door";
        public const string InteractRadarId = "action:interact_radar";
        public const string MenuWheelId = "action:menu_wheel";
        public const string OpenBackpackId = "action:open_backpack";
        public const string OpenPaperdollId = "action:open_paperdoll";
        public const string OpenMapId = "action:open_map";
        public const string OpenSkillsId = "action:open_skills";
        public const string OpenSpellbookId = "action:open_spellbook";
        public const string OpenJournalId = "action:open_journal";
        public const string OpenMacrosId = "action:open_macros";
        public const string OpenBuffsId = "action:open_buffs";
        public const string OpenChatId = "action:open_chat";
        public const string OpenOptionsId = "action:open_options";
        public const string ToggleDrawerId = "action:toggle_drawer";

        /// <summary>For probes: the last action ID dispatched and its result.</summary>
        public static string LastDispatchedId { get; private set; } = "";
        public static string LastDispatchStatus { get; private set; } = "";
        public static int DispatchCount { get; private set; }

        public static void ResetProbeState()
        {
            LastDispatchedId = "";
            LastDispatchStatus = "";
            DispatchCount = 0;
        }

        private static readonly Dictionary<string, PadActionInfo> Builtins = new(StringComparer.Ordinal)
        {
            [UseContextId] = new(UseContextId, "Use (Contextual)", "Use", "Core", 0x0E75, true, false),
            [CancelId] = new(CancelId, "Cancel / Escape", "Cancel", "Core", 0x0E21, true, false),
            [AttackSelectedId] = new(AttackSelectedId, "Attack Target", "Attack", "Combat", 0x0F5E, true, false),
            [UseSelectedId] = new(UseSelectedId, "Use Selected", "Use Tgt", "Combat", 0x0F51, true, false),
            [BandageSelfId] = new(BandageSelfId, "Bandage Self", "Bandage", "Combat", 0x0E21, true, false),
            [BandageTargetId] = new(BandageTargetId, "Bandage Target", "Bndg Tgt", "Combat", 0x0E21, true, false),
            [ArmDisarmId] = new(ArmDisarmId, "Arm / Disarm", "Arm/Dis", "Combat", 0x0F5E, true, false),
            [EquipLastWeaponId] = new(EquipLastWeaponId, "Equip Last Weapon", "Eqp Last", "Combat", 0x0F60, true, false),
            [WarModeId] = new(WarModeId, "Toggle War Mode", "War", "Combat", 0x0F60, true, false),
            [AlwaysRunId] = new(AlwaysRunId, "Toggle Always Run", "Run", "Utility", 0x170B, true, false),
            [LastObjectId] = new(LastObjectId, "Last Object", "Last Obj", "Utility", 0x0E79, true, false),
            [LastSpellId] = new(LastSpellId, "Last Spell", "Last Spl", "Magic", 0x0EFA, true, false),
            [LastTargetId] = new(LastTargetId, "Last Target", "Last Tgt", "Combat", 0x14F5, true, false),
            [TargetSelfId] = new(TargetSelfId, "Target Self", "Tgt Self", "Combat", 0x1517, true, false),
            [PrimaryAbilityId] = new(PrimaryAbilityId, "Primary Ability", "Abil 1", "Combat", 0x0F62, true, false),
            [SecondaryAbilityId] = new(SecondaryAbilityId, "Secondary Ability", "Abil 2", "Combat", 0x0F49, true, false),
            [OpenDoorId] = new(OpenDoorId, "Open Door", "Door", "Utility", 0x06A5, true, false),
            [InteractRadarId] = new(InteractRadarId, "Interact Radar", "Radar", "Utility", 0x14F5, true, false),
            [MenuWheelId] = new(MenuWheelId, "Menu Wheel", "Wheel", "Windows", 0x1EB8, true, false),
            [OpenBackpackId] = new(OpenBackpackId, "Backpack", "Bag", "Windows", 0x0E75, true, false),
            [OpenPaperdollId] = new(OpenPaperdollId, "Paperdoll", "Doll", "Windows", 0x1517, true, false),
            [OpenMapId] = new(OpenMapId, "World Map", "Map", "Windows", 0x14EB, true, false),
            [OpenSkillsId] = new(OpenSkillsId, "Skills", "Skills", "Windows", 0x0E34, true, false),
            [OpenSpellbookId] = new(OpenSpellbookId, "Spellbook", "Spells", "Windows", 0x0EFA, true, false),
            [OpenJournalId] = new(OpenJournalId, "Journal", "Journal", "Windows", 0x0FF2, true, false),
            [OpenMacrosId] = new(OpenMacrosId, "Macros", "Macros", "Windows", 0x1F14, true, false),
            [OpenBuffsId] = new(OpenBuffsId, "Buffs", "Buffs", "Windows", 0x0F0C, true, false),
            [OpenChatId] = new(OpenChatId, "Chat / Say", "Chat", "Windows", 0x0FBF, true, false),
            [OpenOptionsId] = new(OpenOptionsId, "Options", "Options", "Windows", 0x1EB8, true, false),
            [ToggleDrawerId] = new(ToggleDrawerId, "Drawer", "Drawer", "Windows", 0x0E79, true, false),
        };

        public static string[,,] DefaultSets()
        {
            var sets = new string[3, 4, 8];
            CopySet(sets, 0, BuildTemplate(PadActivityTemplate.PvM));
            CopySet(sets, 1, BuildTemplate(PadActivityTemplate.PvP));
            CopySet(sets, 2, BuildTemplate(PadActivityTemplate.HarvestCraft));
            return sets;
        }

        public static string[] DefaultSetNames() => new[]
        {
            TemplateName(PadActivityTemplate.PvM),
            TemplateName(PadActivityTemplate.PvP),
            TemplateName(PadActivityTemplate.HarvestCraft),
        };

        public static string TemplateName(PadActivityTemplate t) => t switch
        {
            PadActivityTemplate.PvM => "PvM",
            PadActivityTemplate.PvP => "PvP",
            PadActivityTemplate.Boating => "Boating",
            PadActivityTemplate.HarvestCraft => "Harvest & Craft",
            PadActivityTemplate.Tamer => "Tamer",
            _ => "Custom",
        };

        private static void CopySet(string[,,] dst, int setIdx, string[,] src)
        {
            for (int l = 0; l < 4; l++)
            {
                for (int k = 0; k < 8; k++)
                {
                    dst[setIdx, l, k] = (l == (int) PadLayer.Base && k == (int) PadSlot.FaceA)
                        ? UseContextId
                        : (src[l, k] ?? "");
                }
            }
        }

        public static string[,] BuildTemplate(PadActivityTemplate template)
        {
            var g = new string[4, 8];
            g[(int) PadLayer.Base, (int) PadSlot.FaceA] = UseContextId;
            g[(int) PadLayer.Base, (int) PadSlot.FaceB] = CancelId;

            switch (template)
            {
                case PadActivityTemplate.Boating:
                    g[(int) PadLayer.Base, (int) PadSlot.DpadUp] = "say:forward";
                    g[(int) PadLayer.Base, (int) PadSlot.DpadDown] = "say:back";
                    g[(int) PadLayer.Base, (int) PadSlot.DpadLeft] = "say:turn left";
                    g[(int) PadLayer.Base, (int) PadSlot.DpadRight] = "say:turn right";
                    g[(int) PadLayer.Base, (int) PadSlot.FaceX] = "say:stop";
                    g[(int) PadLayer.Base, (int) PadSlot.FaceY] = "say:drop anchor";

                    g[(int) PadLayer.LT, (int) PadSlot.DpadUp] = "say:slow forward";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadDown] = "say:slow back";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadLeft] = "say:left";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadRight] = "say:right";
                    g[(int) PadLayer.LT, (int) PadSlot.FaceA] = "say:raise anchor";
                    g[(int) PadLayer.LT, (int) PadSlot.FaceB] = "say:turn around";
                    g[(int) PadLayer.LT, (int) PadSlot.FaceX] = "say:forward left";
                    g[(int) PadLayer.LT, (int) PadSlot.FaceY] = "say:forward right";

                    g[(int) PadLayer.RT, (int) PadSlot.DpadUp] = OpenMapId;
                    g[(int) PadLayer.RT, (int) PadSlot.DpadDown] = InteractRadarId;
                    g[(int) PadLayer.RT, (int) PadSlot.DpadLeft] = OpenBackpackId;
                    g[(int) PadLayer.RT, (int) PadSlot.DpadRight] = OpenSkillsId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceA] = OpenDoorId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceB] = AlwaysRunId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceX] = LastObjectId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceY] = LastTargetId;

                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadUp] = "spell:32"; // Recall
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadDown] = "say:stop";
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadLeft] = WarModeId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadRight] = BandageSelfId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceA] = TargetSelfId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceB] = "potion:cure";
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceX] = "potion:heal";
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceY] = "say:guards";
                    break;

                case PadActivityTemplate.PvP:
                    g[(int) PadLayer.Base, (int) PadSlot.DpadUp] = WarModeId;
                    g[(int) PadLayer.Base, (int) PadSlot.DpadDown] = InteractRadarId; // hold: radar, let go: use
                    g[(int) PadLayer.Base, (int) PadSlot.DpadLeft] = PrimaryAbilityId;
                    g[(int) PadLayer.Base, (int) PadSlot.DpadRight] = SecondaryAbilityId;
                    g[(int) PadLayer.Base, (int) PadSlot.FaceX] = AttackSelectedId;
                    g[(int) PadLayer.Base, (int) PadSlot.FaceY] = BandageSelfId;

                    g[(int) PadLayer.LT, (int) PadSlot.DpadUp] = "potion:heal";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadDown] = "potion:cure";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadLeft] = "potion:strength";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadRight] = "potion:agility";
                    g[(int) PadLayer.LT, (int) PadSlot.FaceA] = TargetSelfId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceB] = LastTargetId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceX] = "spell:29"; // Greater Heal
                    g[(int) PadLayer.LT, (int) PadSlot.FaceY] = "spell:11"; // Cure

                    g[(int) PadLayer.RT, (int) PadSlot.DpadUp] = "spell:42"; // Energy Bolt
                    g[(int) PadLayer.RT, (int) PadSlot.DpadDown] = "spell:43"; // Explosion
                    g[(int) PadLayer.RT, (int) PadSlot.DpadLeft] = "spell:51"; // Flamestrike
                    g[(int) PadLayer.RT, (int) PadSlot.DpadRight] = "spell:38"; // Paralyze
                    g[(int) PadLayer.RT, (int) PadSlot.FaceA] = "spell:20"; // Poison
                    g[(int) PadLayer.RT, (int) PadSlot.FaceB] = "spell:5";  // Magic Arrow
                    g[(int) PadLayer.RT, (int) PadSlot.FaceX] = LastSpellId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceY] = EquipLastWeaponId;

                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadUp] = "spell:22"; // Teleport
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadDown] = "spell:32"; // Recall
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadLeft] = ArmDisarmId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadRight] = BandageTargetId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceA] = UseSelectedId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceB] = "potion:explosion";
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceX] = "spell:36"; // Magic Reflection
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceY] = "spell:44"; // Invisibility
                    break;

                case PadActivityTemplate.HarvestCraft:
                    g[(int) PadLayer.Base, (int) PadSlot.DpadUp] = LastObjectId;
                    g[(int) PadLayer.Base, (int) PadSlot.DpadDown] = LastTargetId;
                    g[(int) PadLayer.Base, (int) PadSlot.DpadLeft] = InteractRadarId;
                    g[(int) PadLayer.Base, (int) PadSlot.DpadRight] = OpenBackpackId;
                    g[(int) PadLayer.Base, (int) PadSlot.FaceX] = UseSelectedId;
                    g[(int) PadLayer.Base, (int) PadSlot.FaceY] = TargetSelfId;

                    g[(int) PadLayer.LT, (int) PadSlot.DpadUp] = "say:bank";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadDown] = "say:vendor buy";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadLeft] = "say:vendor sell";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadRight] = "say:all follow me";
                    g[(int) PadLayer.LT, (int) PadSlot.FaceA] = "say:all stop";
                    g[(int) PadLayer.LT, (int) PadSlot.FaceB] = "say:all guard me";
                    g[(int) PadLayer.LT, (int) PadSlot.FaceX] = OpenPaperdollId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceY] = OpenSkillsId;

                    g[(int) PadLayer.RT, (int) PadSlot.DpadUp] = "spell:32"; // Recall
                    g[(int) PadLayer.RT, (int) PadSlot.DpadDown] = OpenMapId;
                    g[(int) PadLayer.RT, (int) PadSlot.DpadLeft] = OpenDoorId;
                    g[(int) PadLayer.RT, (int) PadSlot.DpadRight] = AlwaysRunId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceA] = BandageSelfId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceB] = "potion:refresh";
                    g[(int) PadLayer.RT, (int) PadSlot.FaceX] = OpenJournalId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceY] = OpenMacrosId;

                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadUp] = "say:guards";
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadDown] = "potion:heal";
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadLeft] = "potion:cure";
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadRight] = WarModeId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceA] = EquipLastWeaponId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceB] = ArmDisarmId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceX] = OpenMacrosId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceY] = OpenOptionsId;
                    break;

                case PadActivityTemplate.Tamer:
                    g[(int) PadLayer.Base, (int) PadSlot.DpadUp] = "say:all kill";
                    g[(int) PadLayer.Base, (int) PadSlot.DpadDown] = InteractRadarId; // hold: radar, let go: use
                    g[(int) PadLayer.Base, (int) PadSlot.DpadLeft] = "say:all guard me";
                    g[(int) PadLayer.Base, (int) PadSlot.DpadRight] = "say:all stop";
                    g[(int) PadLayer.Base, (int) PadSlot.FaceX] = BandageTargetId;
                    g[(int) PadLayer.Base, (int) PadSlot.FaceY] = "spell:29"; // Greater Heal

                    g[(int) PadLayer.LT, (int) PadSlot.DpadUp] = "spell:11"; // Cure
                    g[(int) PadLayer.LT, (int) PadSlot.DpadDown] = "spell:59"; // Resurrection
                    g[(int) PadLayer.LT, (int) PadSlot.DpadLeft] = "say:all stay";
                    g[(int) PadLayer.LT, (int) PadSlot.DpadRight] = "say:all come";
                    g[(int) PadLayer.LT, (int) PadSlot.FaceA] = TargetSelfId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceB] = LastTargetId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceX] = BandageSelfId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceY] = LastObjectId;

                    g[(int) PadLayer.RT, (int) PadSlot.DpadUp] = OpenBackpackId;
                    g[(int) PadLayer.RT, (int) PadSlot.DpadDown] = OpenMapId;
                    g[(int) PadLayer.RT, (int) PadSlot.DpadLeft] = OpenSkillsId;
                    g[(int) PadLayer.RT, (int) PadSlot.DpadRight] = "say:all follow me";
                    g[(int) PadLayer.RT, (int) PadSlot.FaceA] = OpenDoorId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceB] = AlwaysRunId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceX] = "spell:32"; // Recall
                    g[(int) PadLayer.RT, (int) PadSlot.FaceY] = OpenBuffsId;

                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadUp] = "potion:heal";
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadDown] = "potion:cure";
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadLeft] = WarModeId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadRight] = "say:guards";
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceA] = UseSelectedId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceB] = ToggleDrawerId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceX] = OpenMacrosId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceY] = OpenOptionsId;
                    break;

                default: // PvM
                    g[(int) PadLayer.Base, (int) PadSlot.DpadUp] = WarModeId;
                    g[(int) PadLayer.Base, (int) PadSlot.DpadDown] = InteractRadarId;
                    g[(int) PadLayer.Base, (int) PadSlot.DpadLeft] = PrimaryAbilityId;
                    g[(int) PadLayer.Base, (int) PadSlot.DpadRight] = SecondaryAbilityId;
                    g[(int) PadLayer.Base, (int) PadSlot.FaceX] = AttackSelectedId;
                    g[(int) PadLayer.Base, (int) PadSlot.FaceY] = BandageSelfId;

                    g[(int) PadLayer.LT, (int) PadSlot.DpadUp] = OpenBackpackId;
                    g[(int) PadLayer.LT, (int) PadSlot.DpadDown] = OpenMapId;
                    g[(int) PadLayer.LT, (int) PadSlot.DpadLeft] = OpenPaperdollId;
                    g[(int) PadLayer.LT, (int) PadSlot.DpadRight] = OpenSkillsId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceA] = TargetSelfId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceB] = LastTargetId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceX] = LastSpellId;
                    g[(int) PadLayer.LT, (int) PadSlot.FaceY] = LastObjectId;

                    g[(int) PadLayer.RT, (int) PadSlot.DpadUp] = "potion:heal";
                    g[(int) PadLayer.RT, (int) PadSlot.DpadDown] = "potion:cure";
                    g[(int) PadLayer.RT, (int) PadSlot.DpadLeft] = "potion:refresh";
                    g[(int) PadLayer.RT, (int) PadSlot.DpadRight] = OpenBuffsId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceA] = OpenDoorId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceB] = AlwaysRunId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceX] = OpenSpellbookId;
                    g[(int) PadLayer.RT, (int) PadSlot.FaceY] = BandageTargetId;

                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadUp] = "say:all kill";
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadDown] = "say:all follow me";
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadLeft] = "say:all guard me";
                    g[(int) PadLayer.LTRT, (int) PadSlot.DpadRight] = "say:all stop";
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceA] = UseSelectedId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceB] = "spell:32"; // Recall
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceX] = OpenOptionsId;
                    g[(int) PadLayer.LTRT, (int) PadSlot.FaceY] = "say:guards";
                    break;
            }

            return g;
        }

        public static PadActionInfo Resolve(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return new PadActionInfo("", "", "", "", 0, false, false);
            }

            if (Builtins.TryGetValue(id, out PadActionInfo builtin))
            {
                return builtin;
            }

            if (id.StartsWith("say:", StringComparison.Ordinal))
            {
                string phrase = id.Substring(4).Trim();
                if (phrase.Length > 0)
                {
                    return new PadActionInfo(id, $"Say: {phrase}", ShortSay(phrase), "Commands", 0x0FBF, true, false);
                }

                return new PadActionInfo(id, "Unavailable (empty say)", "Unavail", "Unavailable", 0, false, false);
            }

            if (id.StartsWith("potion:", StringComparison.Ordinal))
            {
                string kind = id.Substring(7).Trim().ToLowerInvariant();
                if (TryResolvePotion(kind, out string label, out string shortLbl, out ushort icon, out _))
                {
                    return new PadActionInfo(id, label, shortLbl, "Potions", icon, true, false);
                }

                return new PadActionInfo(id, $"Unavailable ({id})", "Unavail", "Unavailable", 0, false, false);
            }

            if (id.StartsWith("spell:", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), out int spellId))
            {
                SpellDefinition def = SpellsMagery.GetSpell(spellId);
                if (def != null && def.ID > 0 && !string.IsNullOrWhiteSpace(def.Name))
                {
                    return new PadActionInfo(id, $"Spell: {def.Name}", Shorten(def.Name), "Spells", 0x0EFA, true, false);
                }

                return new PadActionInfo(id, $"Unavailable ({id})", "Unavail", "Unavailable", 0, false, false);
            }

            if (id.StartsWith("skill:", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), out int skillIndex))
            {
                World world = Client.Game?.UO?.World;
                Skill[] skills = world?.Player?.Skills;
                if (skills != null && skillIndex >= 0 && skillIndex < skills.Length && skills[skillIndex] != null && skills[skillIndex].IsClickable)
                {
                    string name = skills[skillIndex].Name;
                    return new PadActionInfo(id, $"Skill: {name}", Shorten(name), "Skills", 0x0E34, true, false);
                }

                return new PadActionInfo(id, $"Unavailable ({id})", "Unavail", "Unavailable", 0, false, false);
            }

            if (id.StartsWith("macro:", StringComparison.Ordinal))
            {
                string macroName = id.Substring(6);
                World world = Client.Game?.UO?.World;
                Macro m = world?.Macros?.FindMacro(macroName);
                if (m != null)
                {
                    return new PadActionInfo(id, $"Macro: {macroName}", Shorten(macroName), "Macros", 0x1F14, true, false);
                }

                return new PadActionInfo(id, $"Unavailable (Macro: {macroName})", "Unavail", "Unavailable", 0, false, false);
            }

            return new PadActionInfo(id, $"Unavailable ({id})", "Unavail", "Unavailable", 0, false, false);
        }

        /// <summary>Enumerate all currently bindable native actions (built-ins, spells, usable skills, user macros).</summary>
        public static List<PadActionInfo> Catalog()
        {
            var list = new List<PadActionInfo>();

            foreach (PadActionInfo b in Builtins.Values)
            {
                if (b.Id != UseContextId)
                {
                    list.Add(b);
                }
            }

            foreach (string p in new[] { "heal", "cure", "refresh", "strength", "agility", "explosion", "poison" })
            {
                list.Add(Resolve("potion:" + p));
            }

            foreach (string phrase in new[]
            {
                "forward", "back", "turn left", "turn right", "stop", "drop anchor", "raise anchor",
                "slow forward", "slow back", "left", "right", "forward left", "forward right", "turn around",
                "all kill", "all follow me", "all guard me", "all stop", "all stay", "all come",
                "bank", "guards", "vendor buy", "vendor sell"
            })
            {
                list.Add(Resolve("say:" + phrase));
            }

            // Magery spells 1..64
            foreach (KeyValuePair<int, SpellDefinition> kv in SpellsMagery.GetAllSpells)
            {
                if (kv.Value != null && !string.IsNullOrWhiteSpace(kv.Value.Name))
                {
                    list.Add(new PadActionInfo($"spell:{kv.Key}", $"Spell: {kv.Value.Name}", Shorten(kv.Value.Name), "Spells", 0x0EFA, true, false));
                }
            }

            // Active/clickable skills on current player
            World world = Client.Game?.UO?.World;
            if (world?.Player?.Skills != null)
            {
                for (int i = 0; i < world.Player.Skills.Length; i++)
                {
                    Skill s = world.Player.Skills[i];
                    if (s != null && s.IsClickable && !string.IsNullOrWhiteSpace(s.Name))
                    {
                        list.Add(new PadActionInfo($"skill:{i}", $"Skill: {s.Name}", Shorten(s.Name), "Skills", 0x0E34, true, false));
                    }
                }
            }

            // User macros
            if (world?.Macros != null)
            {
                foreach (Macro m in world.Macros.GetAllMacros())
                {
                    if (m != null && !string.IsNullOrWhiteSpace(m.Name))
                    {
                        list.Add(new PadActionInfo($"macro:{m.Name}", $"Macro: {m.Name}", Shorten(m.Name), "Macros", 0x1F14, true, false));
                    }
                }
            }

            return list;
        }

        /// <summary>Dispatch a bound action ID on press (or press/release for contextual Use/Cancel).</summary>
        public static bool Execute(string id, bool pressed, Func<bool, bool> contextualUse, Func<bool, bool> contextualCancel)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return false;
            }

            if (id == UseContextId)
            {
                if (pressed)
                {
                    LastDispatchedId = id;
                    LastDispatchStatus = "ok";
                    DispatchCount++;
                }

                return contextualUse(pressed);
            }

            if (id == CancelId)
            {
                if (pressed)
                {
                    LastDispatchedId = id;
                    LastDispatchStatus = "ok";
                    DispatchCount++;
                }

                return contextualCancel(pressed);
            }

            if (!pressed)
            {
                return true;
            }

            LastDispatchedId = id;
            DispatchCount++;

            PadActionInfo info = Resolve(id);
            if (!info.Available)
            {
                LastDispatchStatus = "unavailable";
                World w = Client.Game?.UO?.World;
                if (w != null && w.InGame)
                {
                    GameActions.Print(w, $"Action unavailable: {info.Label}", 0x22, MessageType.System);
                }

                GD.Print($"[GUO] pad layered: {id} unavailable");
                return false;
            }

            World world = Client.Game?.UO?.World;
            bool inWorld = world != null && world.InGame && world.Player != null && Client.Game.Scene is Game.Scenes.GameScene;

            if (id.StartsWith("say:", StringComparison.Ordinal))
            {
                string phrase = id.Substring(4).Trim();
                if (inWorld && phrase.Length > 0)
                {
                    ushort hue = Configuration.ProfileManager.CurrentProfile?.SpeechHue ?? 0x003B;
                    GameActions.Say(phrase, hue, MessageType.Regular, 3);
                }

                LastDispatchStatus = inWorld ? "ok" : "offline";
                return true;
            }

            if (id.StartsWith("potion:", StringComparison.Ordinal))
            {
                string kind = id.Substring(7).Trim().ToLowerInvariant();
                if (TryResolvePotion(kind, out _, out _, out _, out MacroSubType sub))
                {
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.UsePotion, sub);
                    LastDispatchStatus = "ok";
                    return true;
                }

                LastDispatchStatus = "unavailable";
                return false;
            }

            if (id.StartsWith("spell:", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), out int spellId))
            {
                if (inWorld) GameActions.CastSpell(spellId);
                LastDispatchStatus = inWorld ? "ok" : "offline";
                return true;
            }

            if (id.StartsWith("skill:", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), out int skillIdx))
            {
                if (inWorld) GameActions.UseSkill(skillIdx);
                LastDispatchStatus = inWorld ? "ok" : "offline";
                return true;
            }

            if (id.StartsWith("macro:", StringComparison.Ordinal))
            {
                string macroName = id.Substring(6);
                Macro m = world?.Macros?.FindMacro(macroName);
                if (m != null && m.Items is MacroObject mo)
                {
                    world.Macros.SetMacroToExecute(mo);
                    LastDispatchStatus = "ok";
                    return true;
                }

                LastDispatchStatus = "unavailable";
                return false;
            }

            switch (id)
            {
                case AttackSelectedId:
                    if (!inWorld) { LastDispatchStatus = "offline"; return true; }
                    // The LB/RB pick; with none, the last target (Classic X, "attack last").
                    if (!ValidateSelectedTarget(world, out Entity atkTarget)
                        && !(world.TargetManager.LastTargetInfo.IsEntity
                             && world.Get(world.TargetManager.LastTargetInfo.Serial) is Mobile lastMob && !lastMob.IsDestroyed
                             && (atkTarget = lastMob) != null))
                    {
                        LastDispatchStatus = "unavailable";
                        GameActions.Print(world, "No target: tap RB to pick a hostile.", 0x22, MessageType.System);
                        return false;
                    }

                    GameActions.Attack(world, atkTarget.Serial);
                    LastDispatchStatus = "ok";
                    return true;

                case UseSelectedId:
                    if (!inWorld) { LastDispatchStatus = "offline"; return true; }
                    if (!ValidateSelectedTarget(world, out Entity useTarget))
                    {
                        LastDispatchStatus = "unavailable";
                        GameActions.Print(world, "Selected target is no longer available.", 0x22, MessageType.System);
                        return false;
                    }

                    GameActions.DoubleClick(world, useTarget.Serial);
                    LastDispatchStatus = "ok";
                    return true;

                case BandageSelfId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.BandageSelf);
                    LastDispatchStatus = "ok";
                    return true;

                case BandageTargetId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.BandageTarget);
                    LastDispatchStatus = "ok";
                    return true;

                case ArmDisarmId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.ArmDisarm, MacroSubType.RightHand);
                    LastDispatchStatus = "ok";
                    return true;

                case EquipLastWeaponId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.EquipLastWeapon);
                    LastDispatchStatus = "ok";
                    return true;

                case WarModeId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.WarPeace);
                    LastDispatchStatus = "ok";
                    return true;

                case AlwaysRunId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.AlwaysRun);
                    LastDispatchStatus = "ok";
                    return true;

                case LastObjectId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.LastObject);
                    LastDispatchStatus = "ok";
                    return true;

                case LastSpellId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.LastSpell);
                    LastDispatchStatus = "ok";
                    return true;

                case LastTargetId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.LastTarget);
                    LastDispatchStatus = "ok";
                    return true;

                case TargetSelfId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.TargetSelf);
                    LastDispatchStatus = "ok";
                    return true;

                case PrimaryAbilityId:
                    if (inWorld) GameActions.UsePrimaryAbility(world);
                    LastDispatchStatus = "ok";
                    return true;

                case SecondaryAbilityId:
                    if (inWorld) GameActions.UseSecondaryAbility(world);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenDoorId:
                    if (inWorld) GameActions.OpenDoor();
                    LastDispatchStatus = "ok";
                    return true;

                case InteractRadarId:
                    if (inWorld) PadRadar.Begin();
                    LastDispatchStatus = "ok";
                    return true;

                case MenuWheelId:
                    if (inWorld) PadWheel.Begin();
                    LastDispatchStatus = "ok";
                    return true;

                case OpenBackpackId:
                    if (inWorld) PadScreen.Open(WheelWindow.Backpack);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenPaperdollId:
                    if (inWorld) PadScreen.Open(WheelWindow.Paperdoll);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenMapId:
                    if (inWorld) PadScreen.Open(WheelWindow.WorldMap);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenSkillsId:
                    if (inWorld) PadScreen.Open(WheelWindow.Skills);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenSpellbookId:
                    if (inWorld) PadScreen.Open(WheelWindow.Spellbook);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenJournalId:
                    if (inWorld) PadScreen.Open(WheelWindow.Journal);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenMacrosId:
                    if (inWorld) PadScreen.Open(WheelWindow.Macros);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenBuffsId:
                    if (world?.Macros != null) PadWheel.RunMacro(world, MacroType.ToggleBuffIconGump);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenChatId:
                    if (inWorld) PadScreen.Open(WheelWindow.Speech);
                    LastDispatchStatus = "ok";
                    return true;

                case OpenOptionsId:
                    if (inWorld) GameActions.OpenSettings(world);
                    LastDispatchStatus = "ok";
                    return true;

                case ToggleDrawerId:
                    Platform.Android.DualScreen.ToggleDrawer();
                    LastDispatchStatus = "ok";
                    return true;
            }

            LastDispatchStatus = "unavailable";
            return false;
        }

        private static bool ValidateSelectedTarget(World world, out Entity target)
        {
            target = null;
            uint serial = world.TargetManager.SelectedTarget;
            if (!SerialHelper.IsValid(serial))
            {
                return false;
            }

            Entity e = world.Get(serial);
            if (e == null || e.IsDestroyed)
            {
                // Clear stale selection on despawn.
                world.TargetManager.SelectedTarget = 0;
                world.TargetManager.NewTargetSystemSerial = 0;
                world.TargetManager.LastTargetInfo.Clear();
                return false;
            }

            target = e;
            return true;
        }

        private static bool TryResolvePotion(string kind, out string label, out string shortLbl, out ushort icon, out MacroSubType sub)
        {
            switch (kind)
            {
                case "heal": label = "Potion: Heal"; shortLbl = "HealPot"; icon = 0x0F0C; sub = MacroSubType.HealPotion; return true;
                case "cure": label = "Potion: Cure"; shortLbl = "CurePot"; icon = 0x0F07; sub = MacroSubType.CurePotion; return true;
                case "refresh": label = "Potion: Refresh"; shortLbl = "RefrPot"; icon = 0x0F0B; sub = MacroSubType.RefreshPotion; return true;
                case "strength": label = "Potion: Strength"; shortLbl = "StrPot"; icon = 0x0F09; sub = MacroSubType.StrengthPotion; return true;
                case "agility": label = "Potion: Agility"; shortLbl = "AgiPot"; icon = 0x0F08; sub = MacroSubType.AgilityPotion; return true;
                case "explosion": label = "Potion: Explosion"; shortLbl = "ExplPot"; icon = 0x0F0D; sub = MacroSubType.ExplosionPotion; return true;
                case "poison": label = "Potion: Poison"; shortLbl = "PsnPot"; icon = 0x0F0A; sub = MacroSubType.PoisonPotion; return true;
                default: label = ""; shortLbl = ""; icon = 0; sub = MacroSubType.MSC_NONE; return false;
            }
        }

        private static string ShortSay(string phrase) => phrase.ToLowerInvariant() switch
        {
            "forward" => "Fwd",
            "back" => "Back",
            "turn left" => "Turn L",
            "turn right" => "Turn R",
            "stop" => "Stop",
            "drop anchor" => "DropAnc",
            "raise anchor" => "RaiseAnc",
            "slow forward" => "SlowFwd",
            "slow back" => "SlowBck",
            "forward left" => "Fwd L",
            "forward right" => "Fwd R",
            "turn around" => "Flip",
            "all kill" => "AllKill",
            "all follow me" => "Follow",
            "all guard me" => "Guard",
            "all stop" => "AllStop",
            "all stay" => "AllStay",
            "all come" => "AllCome",
            "vendor buy" => "Buy",
            "vendor sell" => "Sell",
            _ => Shorten(phrase),
        };

        public static string Shorten(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
            {
                return "";
            }

            s = s.Trim();
            return s.Length <= 8 ? s : s.Substring(0, 8);
        }

        public static string SlotGlyph(PadSlot slot) => slot switch
        {
            PadSlot.DpadUp => "^",
            PadSlot.DpadDown => "v",
            PadSlot.DpadLeft => "<",
            PadSlot.DpadRight => ">",
            PadSlot.FaceA => "A",
            PadSlot.FaceB => "B",
            PadSlot.FaceX => "X",
            PadSlot.FaceY => "Y",
            _ => "?",
        };

        public static string LayerName(PadLayer layer) => layer switch
        {
            PadLayer.Base => "Base",
            PadLayer.LT => "LT",
            PadLayer.RT => "RT",
            PadLayer.LTRT => "LT+RT",
            _ => "Base",
        };
    }
}
