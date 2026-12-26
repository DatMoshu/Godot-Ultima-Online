// SPDX-License-Identifier: BSD-2-Clause
using System.Collections.Generic;
using Godot;
using GUO.Assets;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using GUO.Game.Managers;
using GUO.Input.Gamepad;

namespace GUO.Renderer.Uohd;

// What ItemView, MultiView and the original's walk over the tiles do besides drawing a picture: tints, swapped art,
// houses that are being placed or edited, and the place on the screen of names and texts.
internal sealed partial class WorldView
{
    [System.Flags]
    private enum Extra : byte { None, Stack = 1, SeeThrough = 2 }

    private readonly List<Item> _corpses = new(), _things = new();
    private readonly List<GameObject> _speaking = new();

    /// <summary>Everyone in view.</summary>
    internal List<Mobile> People => _mobiles;

    /// <summary>What lies in view and can carry a name.</summary>
    internal List<Item> Things => _things;

    // False: the original draws nothing here. A corpse is drawn with the people.
    private bool Look(GameObject o, ref StaticTiles tile, ref ushort color, ref Extra extra)
    {
        switch (o)
        {
            case Item item:
                if (item.IsCorpse || !item.IsMulti && (!item.IsLocked || tile.IsContainer)) _things.Add(item);
                if (item.IsCorpse)
                {
                    _corpses.Add(item);
                    return false;
                }
                if (item.OnGround && tile.IsContainer && SelectedObject.SelectedContainer == item
                    || !item.IsLocked && !item.IsMulti && ReferenceEquals(SelectedObject.Object, item)) color = 0x0035;
                else if (item.IsHidden) color = 0x038E;
                if (!item.IsMulti && !item.IsCoin && item.Amount > 1 && tile.IsStackable) extra |= Extra.Stack;
                if (item.IsMulti && !SerialHelper.IsValid(item.Serial)) extra |= Extra.SeeThrough; // it is being placed
                break;

            case Multi { State: not 0 } or Multi { IsHousePreview: true }:
                var piece = (Multi)o;
                if ((piece.State & CUSTOM_HOUSE_MULTI_OBJECT_FLAGS.CHMOF_IGNORE_IN_RENDER) != 0) return false;
                if ((piece.State & CUSTOM_HOUSE_MULTI_OBJECT_FLAGS.CHMOF_INCORRECT_PLACE) != 0) color = 0x002B;
                if (piece.IsHousePreview || (piece.State & CUSTOM_HOUSE_MULTI_OBJECT_FLAGS.CHMOF_TRANSPARENT) != 0) extra |= Extra.SeeThrough;
                break;
        }
        return !tile.IsInternal;
    }

    // Options > fields as tiles.
    private static bool FieldTile(ushort graphic, ref ushort color)
    {
        int hue = StaticFilters.IsFireField(graphic) ? 0x0020
            : StaticFilters.IsParalyzeField(graphic) ? 0x0058
            : StaticFilters.IsEnergyField(graphic) ? 0x0070
            : StaticFilters.IsPoisonField(graphic) ? 0x0044
            : StaticFilters.IsWallOfStone(graphic) ? 0x038A : 0;
        if (hue != 0) color = (ushort)hue;
        return hue != 0;
    }

    // Names, texts and the pad's radar find a thing by its place on the screen.
    private void ProjectAnchors(Camera camera)
    {
        foreach (var thing in _things)
            if (thing.IsCorpse || thing.ObjectHandlesStatus != ObjectHandlesStatus.NONE || PadRadar.IsOpen) ProjectAnchor(thing, camera);
        foreach (var speaker in _speaking) ProjectAnchor(speaker, camera);
    }
}
