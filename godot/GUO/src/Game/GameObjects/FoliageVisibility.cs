using GUO.Game.Managers;

namespace GUO.Game.GameObjects
{
    // Every view follows the server season, including chunk-owned perspective sprites.
    internal static class FoliageVisibility
    {
        // Classic rigging shares the foliage flag for fading over a player.
        // Only the mast has MultiMovable, so checking that flag alone loses the sails.
        internal static bool IsTreeFoliage(ushort graphic, bool foliage)
            => foliage && graphic is not (>= 0x3E57 and <= 0x3E5C or >= 0x3E6A and <= 0x3E6E
                or >= 0x3E70 and <= 0x3E74 or >= 0x3EC8 and <= 0x3ED2 or >= 0x3EDC and <= 0x3EE3);

        internal static bool IsVisible(ushort graphic, bool foliage, bool movable, Season season)
            => season < Season.Winter || movable || !IsTreeFoliage(graphic, foliage);
    }
}
