#if TOOLS
// What the map benchmark reads from the game's scene: how many land tiles and statics the last world frame drew.
// Added here as partial members (editor builds only) so that no ported file changes; no game code calls them.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GUO.Game.GameObjects;
using GUO.Game.Map;

namespace GUO.Game.Scenes;

internal partial class GameScene
{
    /// <summary>Land and static sprites the last world frame queued to draw. Call after the draw, before the next.</summary>
    internal void MapBenchCount(out int land, out int statics) =>
        _renderLists.MapBenchCount(_meshChunks, _maxGroundZ, out land, out statics);
}

internal partial class RenderLists
{
    internal void MapBenchCount(List<Chunk> meshChunks, sbyte maxGroundZ, out int land, out int statics)
    {
        land = 0;
        statics = 0;

        // Chunk meshes hold most land and statics; a set flag means the walk chose to draw that sprite this frame,
        // whichever path (canvas, GPU or resident depth world) then draws it.
        foreach (Chunk chunk in meshChunks)
        {
            var mesh = chunk.Mesh;
            land += mesh.Land.Visible.AsSpan(0, mesh.Land.Count).Count(true);
            statics += mesh.Statics.Visible.AsSpan(0, mesh.Statics.Count).Count(true);
        }

        // Land the meshes leave out (animated water and the like).
        if (_tiles != null)
        {
            foreach (GameObject o in _tiles)
            {
                if (o.Z <= maxGroundZ) land++;
            }
        }

        if (_stretchedTiles != null)
        {
            foreach (GameObject o in _stretchedTiles)
            {
                if (o.Z <= maxGroundZ) land++;
            }
        }

        // Statics queued as sprites of their own rather than from a mesh (the mesh entries are counted above).
        var span = CollectionsMarshal.AsSpan(_world);
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i].Mesh == null && span[i].Object is Static or Multi && span[i].Object.Z <= maxGroundZ) statics++;
        }
    }
}
#endif
