// SPDX-License-Identifier: BSD-2-Clause
using System.Collections.Generic;

#if GODOT
namespace GUO.Game.WorldModels
#else
namespace ClassicUO.Game.WorldModels
#endif
{
    internal static partial class WorldModelPerspectiveGeometry
    {
        // World-space separation, independent of camera angle/distance and submission order:
        // terrain, placed surfaces, art overlays, then ground-contact pixels.
        internal const float SurfaceLift = .0125f, OverlayLift = .025f, ContactLift = .0375f;

        // Five rune shapes, each with two glowing frames and a plain variant.
        // Only some frames carry Surface, but all are painted on their support.
        internal static bool IsFloorRune(ushort graphic) => graphic is >= 0x0E5C and <= 0x0E6A;

        // Runes and virtue symbols, including the four Chaos quadrants. These are
        // painted floor signs, not surfaces, so a supporting bridge's SurfaceLift
        // would otherwise bury a sheet that shares its plane. Keep the same gap
        // art overlays already use.
        internal static bool IsFloorSymbol(ushort graphic) =>
            IsFloorRune(graphic) || graphic >= 0x149F && graphic <= 0x14D6
            || graphic >= 0x14E3 && graphic <= 0x14E6
            || graphic >= 0x150A && graphic <= 0x1511;

        internal static bool IsCarpet(ushort graphic) => graphic >= 0x0ABE && graphic <= 0x0AFA;
        internal enum BillboardPlane { Standing, Floor }

        // Use the base art ID before animation offsets. Zero-height art also
        // includes grasses, signs, curtains and tree crowns. Only mark families
        // painted as seen from above, independent of map or spawn source.
        internal static BillboardPlane Orientation(ushort graphic, int height, string name = null)
        {
            if (graphic == 0x0FAC /* fire pit */ || IsFlatTabletop(graphic) || IsFloorSymbol(graphic) || IsCarpet(graphic)
                || IsLowDecoration(graphic, height))
                return BillboardPlane.Floor;

            // Exact names cover duplicate and expansion art, without matching
            // mounted fish, thrown coins, blood elementals or hanging nets.
            if (height <= 1 && name is ("fish" or "small fish" or "raw fish" or "cooked fish"
                or "fish head" or "fish heads" or "DragonFishDrop EAST" or "DragonFishDrop SOUTH"
                or "blood" or "blood smear" or "goblin blood" or "footprints" or "floor cracks"
                or "sand" or "dirt" or "dirt patch" or "mud" or "stain" or "seaweed"
                or "rug" or "carpet" or "carpet fringe" or "lilypad" or "lilypads"))
                return BillboardPlane.Floor;
            return BillboardPlane.Standing;
        }

        internal static bool IsLowDecoration(ushort graphic, int height) =>
            height <= 3 && graphic is (>= 0x1363 and <= 0x136D or >= 0x1771 and <= 0x177C)
            || height <= 1 && graphic is (
                // Catch, fish steaks, leftovers, bacon, eggs and ribs.
                >= 0x09CC and <= 0x09CF or >= 0x0DD6 and <= 0x0DD9 or >= 0x1E15 and <= 0x1E1E
                or >= 0x0976 and <= 0x097B or 0x09B4 or 0x09B6 or 0x09F1 or 0x09F2
                // Water plants, fallen branches, loose feathers, hay and shells.
                or >= 0x0D06 and <= 0x0D0B or >= 0x0DBA and <= 0x0DBE or >= 0x0DC1 and <= 0x0DC3
                or >= 0x0D3B and <= 0x0D3D or 0x0DFA or 0x0DFB or 0x0DFE
                or 0x0F31 or 0x0F32 or 0x0F34 or 0x0F35 or >= 0x0FC4 and <= 0x0FCC
                // Bandages, coins, gems, keys, cards and workshop scraps.
                or >= 0x0E20 and <= 0x0E22 or >= 0x0EE9 and <= 0x0EF2
                or >= 0x0F0F and <= 0x0F30 or 0x0FA2 or 0x0FA3 or 0x0FB6
                or >= 0x100E and <= 0x1013 or >= 0x1020 and <= 0x1025 or 0x1038
                // Ground litter, bones, blood, fallen leaves, dirt and prints.
                or >= 0x0C2D and <= 0x0C30 or >= 0x0ECA and <= 0x0ED2
                or >= 0x10EE and <= 0x10F3 or >= 0x122A and <= 0x122F or 0x1645
                or >= 0x1B01 and <= 0x1B1C or >= 0x1B1F and <= 0x1B3E
                or >= 0x1DFD and <= 0x1E0E);

        internal static bool IsDisplayDeck(ushort graphic) => graphic is >= 0x0B0F and <= 0x0B17;
        // Flights and their support wedges already share authored tile edges.
        internal static bool ExactBridgeJoints(ushort graphic) => graphic is 0x0738
            or >= 0x0750 and <= 0x0754 or >= 0x0765 and <= 0x0768
            or >= 0x07B3 and <= 0x07B6 or >= 0x087A and <= 0x0889;

        // Chess and backgammon boards, books lying flat, and the upright bottles
        // and loose pieces that share their tables. Decoration Z sits about one
        // or two units below the tabletop, which is where an upright sprite cuts
        // the mesh. Past 2.5 is a different surface, not this one.
        internal const float TabletopRestLimit = 2.5f;
        private static readonly HashSet<ushort> Tabletops = new()
        {
            0x0E15, 0x0E16, 0x0E17, 0x0E18, 0x0E19, 0x0FA6,
            0x0E2D, 0x0E2E, 0x0E2F, 0x0E80, 0x09A8, 0x0FC0,
            0x09AA, 0x0E7D, 0x1078, 0x1079, // Wooden boxes and stacked hides.
            // Basins, wax pots and potions need the fitted counter height.
            0x0E23, 0x0E78, 0x1008, 0x1009, 0x142A, 0x142B,
            0x0F06, 0x0F07, 0x0F08, 0x0F09, 0x0F0A, 0x0F0B, 0x0F0C, 0x0F0D,
            0x12A5, 0x12A6, 0x12A7, 0x12A8, 0x12A9, 0x12AA, 0x12AB, 0x12AC,
            0x0E12, 0x0E13, 0x0E14, 0x0E1A, 0x0E1B, 0x0E1C, 0x0FA4, 0x0FA5, 0x0FA8, 0x0FAD,
            0x0FBD, 0x0FBE, 0x0FEF, 0x0FF0, 0x0FF1, 0x0FF2, 0x0FF3, 0x0FF4,
            0x099B, 0x099C, 0x099D, 0x099E, 0x099F, 0x09A0, 0x09A1, 0x09A2,
            0x09C4, 0x09C5, 0x09C6, 0x09C7,
            0x0E25, 0x0E26, 0x0E27, 0x0E28, 0x0E29, 0x0E2A, 0x0E2B, 0x0E2C,
            0x0EFB, 0x0EFC, 0x0EFD, 0x0EFE, 0x0EFF, 0x0F00, 0x0F01, 0x0F02, 0x0F03, 0x0F04,
            0x0991, 0x0992, 0x09ED, 0x09E2, 0x09E3, 0x09E4, 0x0A1E, 0x0FF6,
            0x099A, 0x09BF, 0x09CB, 0x09F0, 0x1005, 0x1F9D,
            0x0976, 0x0993, 0x09B7, 0x1039, 0x103F, 0x1043,
        };

        // Portable lanterns use an equipment layer, but stand on their base when set down.
        internal static bool IsStandingLantern(ushort graphic) =>
            graphic is >= 0x0A15 and <= 0x0A18 or >= 0x0A22 and <= 0x0A25;

        // Portable candles and lit torches also carry an equipment layer.
        // Keep the loose object upright, including alternate flame frames.
        internal static bool IsStandingLight(ushort graphic) => IsStandingLantern(graphic)
            || graphic is >= 0x0A0F and <= 0x0A14 or >= 0x0A26 and <= 0x0A29;

        internal static bool IsCandleHolder(ushort graphic) => graphic is
            >= 0x0A0F and <= 0x0A11 or >= 0x0A26 and <= 0x0A29
            or >= 0x0B1A and <= 0x0B1F or >= 0x0B26 and <= 0x0B28
            or >= 0x1853 and <= 0x185A or >= 0x142C and <= 0x1437;

        internal static bool IsTabletop(ushort graphic) => Tabletops.Contains(graphic) || IsFlatLeather(graphic)
            || IsPlaceSetting(graphic) || IsStandingLight(graphic) || IsCandleHolder(graphic);

        private static bool IsPlaceSetting(ushort graphic) =>
            graphic is >= 0x09A3 and <= 0x09A6 or 0x09C2 or 0x09C3 or 0x09D7 or >= 0x09F4 and <= 0x09F9;

        private static bool IsFlatLeather(ushort graphic) =>
            graphic is 0x1067 or 0x1068 or 0x1081 or 0x1082 or >= 0x11F4 and <= 0x11FB;

        // Loose pelts, cut leather, spread cards and game boards are painted on a horizontal support.
        // Height=1 in tiledata must not turn them into upright billboards.
        internal static bool IsFlatTabletop(ushort graphic) =>
            graphic is 0x0E12 or 0x0E13 or 0x0E1A or 0x0E1B or 0x0E1C or 0x0FA6 or 0x0FAD
            || graphic >= 0x0E15 && graphic <= 0x0E19
            || IsFlatLeather(graphic) || IsPlaceSetting(graphic)
            || graphic >= 0x12A5 && graphic <= 0x12AC;
    }
}
