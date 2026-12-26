// SPDX-License-Identifier: BSD-2-Clause
using GUO.Game.GameObjects;
using GUO.Game.Map;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    private uint _mapObjectChecks;

    /// <summary>
    /// GUO_MAP_RECYCLE_CHECK=1, once per drawn frame after its lists are built:
    /// nothing this frame draws, lights or picks from may be a retired land or
    /// static (MapObjectRecycler). Every 16th frame also walks the tile lists of
    /// every loaded chunk: links must agree and map objects stand on their tile.
    /// </summary>
    private void CheckMapObjects()
    {
        _renderLists.CheckMapObjects();
        NotRetired(SelectedObject.Object as GameObject, "the selection");
        NotRetired(SelectedObject.LastLeftDownObject as GameObject, "the pressed object");
        NotRetired(_prevMeshHighlight, "the mesh highlight");
        foreach (Static skin in _skinHidden.Keys) NotRetired(skin, "the hidden skins");

        if ((_mapObjectChecks++ & 15) != 0) return;

        foreach (Chunk chunk in _world.Map.GetUsedChunks())
        {
            if (chunk == null || chunk.IsDestroyed) continue;
            if (chunk.Walk != null)
                foreach (var (_, light) in chunk.Walk.Lights) NotRetired(light, "a chunk's lights");
            for (int x = 0; x < 8; x++)
                for (int y = 0; y < 8; y++)
                    for (GameObject obj = chunk.GetHeadObject(x, y); obj != null; obj = obj.TNext)
                    {
                        NotRetired(obj, "a tile list");
                        if (obj.TNext != null && !ReferenceEquals(obj.TNext.TPrevious, obj))
                            MapObjectRecycler.Fail($"broken link in the tile list at {(chunk.X << 3) + x},{(chunk.Y << 3) + y}");
                        // An anchor that moved away leads into another tile's list; that tile checks it.
                        if (obj.FromMap && obj.HasTileMembership(chunk, x, y)
                            && (obj.IsDestroyed || obj.X != (chunk.X << 3) + x || obj.Y != (chunk.Y << 3) + y))
                            MapObjectRecycler.Fail($"{obj.GetType().Name} of {obj.X},{obj.Y} is in the list of {(chunk.X << 3) + x},{(chunk.Y << 3) + y}");
                    }
        }
    }

    internal static void NotRetired(GameObject obj, string holder)
    {
        if (obj is { InRecycler: true })
            MapObjectRecycler.Fail($"{holder} still has a retired {obj.GetType().Name} from {obj.X},{obj.Y},{obj.Z}");
    }
}

internal partial class RenderLists
{
    /// <summary>GameScene.CheckMapObjects for the lists this frame draws.</summary>
    internal void CheckMapObjects()
    {
        foreach (Drawable drawable in _world) GameScene.NotRetired(drawable.Object, "the world list");
        foreach (GameObject obj in _transparentObjects) GameScene.NotRetired(obj, "the transparent list");
        if (_tiles != null) foreach (GameObject obj in _tiles) GameScene.NotRetired(obj, "the land list");
        if (_stretchedTiles != null) foreach (GameObject obj in _stretchedTiles) GameScene.NotRetired(obj, "the land list");
    }
}
