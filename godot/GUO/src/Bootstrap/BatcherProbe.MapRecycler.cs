// SPDX-License-Identifier: BSD-2-Clause
// The field test follows ModernUO Client's MapObjectRecyclerTests (BSD-2-Clause,
// docs/upstream/LICENSE-ModernUO-Client-BSD-2).

namespace GUO.Host;

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Map;
using GUO.Renderer;

public partial class BatcherProbe
{
    /// <summary>
    /// MapObjectRecycler without a client install: every field is reset, an
    /// object comes back only after its quarantine, only a chunk's own map
    /// objects are taken, and no long-lived holder follows one to its new tile.
    /// </summary>
    private void VerifyMapRecycler()
    {
        var pool = (Queue<Chunk>)typeof(Chunk).GetField("_pool", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        Chunk[] savedPool = pool.ToArray();
        long retired = MapObjectRecycler.Retired, reused = MapObjectRecycler.Reused, allocated = MapObjectRecycler.Allocated;
        BaseGameObject selected = SelectedObject.Object, pressed = SelectedObject.LastLeftDownObject;
        pool.Clear();
        try
        {
            VerifyEveryFieldIsReset(FirstLandFixture<World>(), typeof(Land));
            VerifyEveryFieldIsReset(FirstLandFixture<World>(), typeof(Static));
            VerifyRecyclerQuarantine();
            VerifyChunkRetiresItsOwn();
            VerifyHoldersForgetReusedObjects();
            VerifyMapWarmup(pool);
        }
        catch (Exception ex)
        {
            CheckThat("map-recycler unexpected exception", false, ex.ToString());
        }
        finally
        {
            pool.Clear();
            foreach (Chunk chunk in savedPool) pool.Enqueue(chunk);
            MapObjectRecycler.Retired = retired;
            MapObjectRecycler.Reused = reused;
            MapObjectRecycler.Allocated = allocated;
            SelectedObject.Object = selected;
            SelectedObject.LastLeftDownObject = pressed;
        }
    }

    private static GameObject NewMapObject(World world, Type type) =>
        type == typeof(Land) ? Land.NewForRecycler(world) : new Static(world);

    /// <summary>As Chunk.Destroy leaves one: made by a load, destroyed, in no tile list.</summary>
    private static T RetiredMapObject<T>(World world) where T : GameObject
    {
        var obj = (T)NewMapObject(world, typeof(T));
        obj.FromMap = true;
        obj.Destroy();
        return obj;
    }

    private void VerifyEveryFieldIsReset(World world, Type type)
    {
        GameObject fresh = NewMapObject(world, type), used = NewMapObject(world, type);
        int fields = 0;
        foreach (FieldInfo field in MapObjectRecycler.Fields(type))
        {
            if (field.FieldType == typeof(World)) continue;
            object before = field.GetValue(used);
            field.SetValue(used, Dirty(field.FieldType, before, fields++));
            object after = field.GetValue(used);
            // A field this could not change would pass whether or not it is reset.
            CheckThat($"map-recycler can change {type.Name}.{field.Name}",
                field.FieldType.IsValueType ? !Equals(before, after) : after != null && !ReferenceEquals(before, after),
                $"still {after ?? "null"}");
        }

        CheckThat($"map-recycler sees a used {type.Name}", MapObjectRecycler.Difference(fresh, used) != null, "no difference found");
        uint incarnation = used.Incarnation;
        used.ResetForReuse();
        string left = MapObjectRecycler.Difference(fresh, used);
        CheckThat($"map-recycler resets all {fields} fields of {type.Name}", left == null, left);
        CheckThat($"map-recycler counts a new {type.Name} incarnation", used.Incarnation == incarnation + 1, $"{used.Incarnation}");

        // The comparison has to notice any single field that a reset leaves out.
        foreach (FieldInfo field in MapObjectRecycler.Fields(type))
        {
            if (field.FieldType == typeof(World) || field.Name == nameof(GameObject.Incarnation)) continue;
            object clean = field.GetValue(used);
            field.SetValue(used, Dirty(field.FieldType, clean, 1));
            CheckThat($"map-recycler notices {type.Name}.{field.Name} left out", MapObjectRecycler.Difference(fresh, used) != null, "not noticed");
            field.SetValue(used, clean);
        }
    }

    /// <summary>A value of the type that differs from the current one.</summary>
    private static object Dirty(Type type, object current, int salt)
    {
        if (type == typeof(bool)) return !(bool)current;
        if (type == typeof(float)) return (float)current + 7.5f + salt;
        if (type == typeof(double)) return (double)current + 7.5 + salt;
        if (type.IsEnum) return Enum.ToObject(type, Convert.ToInt64(current) + 1);
        if (type.IsPrimitive) return Convert.ChangeType((Convert.ToInt64(current) + 7 + salt % 50) % 100, type);
        if (type.IsValueType)
        {
            object copy = RuntimeHelpers.GetObjectValue(current);
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                field.SetValue(copy, Dirty(field.FieldType, field.GetValue(copy), salt));
            return copy;
        }
        // References: always another object, so one left out of the reset cannot pass by staying null.
        return RuntimeHelpers.GetUninitializedObject(type.IsAbstract ? typeof(Static) : type);
    }

    private void VerifyRecyclerQuarantine()
    {
        World world = FirstLandFixture<World>();
        var recycler = new MapObjectRecycler(world);
        Land a = RetiredMapObject<Land>(world), b = RetiredMapObject<Land>(world);
        recycler.Retire(a, 5000);
        recycler.Retire(b, 5600);
        CheckThat("map-recycler marks a retired land", a.InRecycler && a.IsDestroyed, "not marked");
        CheckThat("map-recycler waits for frames", recycler.TakeLand(9000) == null, "reused before anything was drawn");
        recycler.NextFrame();
        CheckThat("map-recycler waits for a whole frame", recycler.TakeLand(9000) == null, "reused in the first frame after");
        recycler.NextFrame();
        CheckThat("map-recycler waits for time", recycler.TakeLand(5999) == null, "reused before a second passed");
        CheckThat("map-recycler gives the oldest first", ReferenceEquals(recycler.TakeLand(6000), a), "another land, or none");
        CheckThat("map-recycler gives a usable land", !a.IsDestroyed && !a.InRecycler && !a.FromMap, "still marked");
        CheckThat("map-recycler holds the younger one", recycler.TakeLand(6000) == null, "reused too early");
        CheckThat("map-recycler gives the younger one later", ReferenceEquals(recycler.TakeLand(6600), b), "another land, or none");
        CheckThat("map-recycler keeps the kinds apart", recycler.TakeStatic(9000) == null, "a land came back as a static");

        Land late = RetiredMapObject<Land>(world);
        recycler.Retire(late, uint.MaxValue - 100);
        recycler.NextFrame();
        recycler.NextFrame();
        CheckThat("map-recycler waits across the clock's wrap", recycler.TakeLand(800) == null, "reused too early");
        CheckThat("map-recycler reuses across the clock's wrap", ReferenceEquals(recycler.TakeLand(900), late), "lost it");

        void Refused(string what, GameObject obj)
        {
            recycler.Retire(obj, 0);
            CheckThat("map-recycler refuses " + what, !obj.InRecycler && recycler.PooledLands == 0 && recycler.PooledStatics == 0, "taken");
        }

        var live = Land.NewForRecycler(world);
        live.FromMap = true;
        Refused("a live land", live);
        Land linked = RetiredMapObject<Land>(world);
        linked.TNext = live;
        Refused("a land still in a tile list", linked);
        Static made = new(world);
        made.Destroy();
        Refused("a static that no chunk load made", made);
        Refused("another world's land", RetiredMapObject<Land>(FirstLandFixture<World>()));

        Static twice = RetiredMapObject<Static>(world);
        recycler.Retire(twice, 0);
        recycler.Retire(twice, 0);
        CheckThat("map-recycler takes an object once", recycler.PooledStatics == 1, $"{recycler.PooledStatics} entries");

        for (int i = 0; i <= MapObjectRecycler.MaxLands; i++) recycler.Retire(RetiredMapObject<Land>(world), 0);
        CheckThat("map-recycler stops at a full pool", recycler.PooledLands == MapObjectRecycler.MaxLands, $"{recycler.PooledLands} lands");

        var hold = new MapObjectRecycler(world, reuse: false);
        Land held = RetiredMapObject<Land>(world);
        hold.Retire(held, 0);
        hold.NextFrame();
        hold.NextFrame();
        CheckThat("map-recycler hold mode marks and never reuses", held.InRecycler && hold.TakeLand(9000) == null, "reused");
    }

    /// <summary>A world as the chunk code sees it; null leaves the recycler turned off.</summary>
    private static World RecyclerWorld(out MapObjectRecycler recycler, bool enabled = true)
    {
        World world = FirstLandFixture<World>();
        recycler = enabled ? new MapObjectRecycler(world) : null;
        typeof(World).GetField($"<{nameof(World.MapRecycler)}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(world, recycler);
        return world;
    }

    private static Land MapLand(World world, Chunk chunk, int x, int y)
    {
        Land land = Land.NewForRecycler(world);
        land.FromMap = true;
        chunk.AddGameObject(land, x, y);
        return land;
    }

    private void VerifyChunkRetiresItsOwn()
    {
        World world = RecyclerWorld(out MapObjectRecycler recycler);
        var chunk = new Chunk(world);
        Land own = MapLand(world, chunk, 2, 5), probe = Land.NewForRecycler(world);
        chunk.AddGameObject(probe, 6, 1);
        chunk.Walk = new GUO.Game.Scenes.GameScene.ChunkWalk { Reusable = true };
        chunk.Walk.Lights.Add((0, own));
        SelectedObject.Object = own;
        SelectedObject.LastLeftDownObject = own;
        int version = chunk.ObjectsVersion;
        chunk.Destroy();
        CheckThat("map-recycler retires a chunk's land", own.InRecycler && own.IsDestroyed && recycler.PooledLands == 1, $"{recycler.PooledLands} lands");
        CheckThat("map-recycler leaves a probe's land", probe.IsDestroyed && !probe.InRecycler, "taken");
        CheckThat("map-recycler makes the chunk's cached lists stale", chunk.ObjectsVersion != version, "same version");
        CheckThat("map-recycler empties the chunk's walk", !chunk.Walk.Reusable && chunk.Walk.Lights.Count == 0, "still holds a light");
        CheckThat("map-recycler drops the selection", SelectedObject.Object == null && SelectedObject.LastLeftDownObject == null, "still selected");

        // Upstream leaves a tile's anchor in place when the anchor walks away,
        // so destroying the first chunk destroys the other chunk's land, which
        // that chunk still points at. Reusing it would put another tile's list there.
        Chunk left = new(world), other = new(world);
        var walker = FirstLandFixture<FirstLandMobile>();
        left.AddGameObject(walker, 0, 0);
        Land foreign = MapLand(world, other, 3, 4), kept = MapLand(world, other, 7, 7);
        MapLand(world, left, 5, 5);
        walker.AddToTile(other, 3, 4);
        SelectedObject.Object = kept;
        left.Destroy();
        CheckThat("map-recycler reproduces the foreign anchor", foreign.IsDestroyed && ReferenceEquals(other.Tiles[3, 4], foreign), "the case did not arise");
        CheckThat("map-recycler leaves another chunk's land", !foreign.InRecycler && recycler.PooledLands == 2, $"taken, or {recycler.PooledLands} lands");
        CheckThat("map-recycler keeps a live selection", ReferenceEquals(SelectedObject.Object, kept), "dropped");
        other.Destroy();
        CheckThat("map-recycler skips a land destroyed before", !foreign.InRecycler && kept.InRecycler, "taken, or the live one was not");

        World off = RecyclerWorld(out _, enabled: false);
        var plain = new Chunk(off);
        Land old = MapLand(off, plain, 1, 1);
        SelectedObject.Object = old;
        version = plain.ObjectsVersion;
        plain.Destroy();
        CheckThat("map-recycler off is the old path", old.IsDestroyed && !old.InRecycler && plain.ObjectsVersion == version
            && ReferenceEquals(SelectedObject.Object, old), "something changed");
        SelectedObject.Object = null;
    }

    /// <summary>GameScene.MapWarmup.cs: what a login puts in the pools is ready at once and like new.</summary>
    private void VerifyMapWarmup(Queue<Chunk> pool)
    {
        World world = RecyclerWorld(out MapObjectRecycler recycler);
        recycler.Prefill(10, 3, 500); // earlier than the quarantine is long, so the clock wraps
        CheckThat("map-warmup fills both pools", recycler.PooledLands == 10 && recycler.PooledStatics == 3, $"{recycler.PooledLands} and {recycler.PooledStatics}");
        Land land = recycler.TakeLand(500);
        Static st = recycler.TakeStatic(500);
        CheckThat("map-warmup objects need no quarantine", land != null && st != null, "none came");
        if (land != null && st != null)
        {
            string left = MapObjectRecycler.Difference(Land.NewForRecycler(world), land) ?? MapObjectRecycler.Difference(new Static(world), st);
            CheckThat("map-warmup objects are like new", left == null, left);
        }

        recycler.Prefill(4, 1, 500);
        CheckThat("map-warmup leaves a full enough pool", recycler.PooledLands == 9 && recycler.PooledStatics == 2, $"{recycler.PooledLands} and {recycler.PooledStatics}");
        recycler.Prefill(int.MaxValue, int.MaxValue, 500);
        CheckThat("map-warmup stops at a full pool", recycler.PooledLands == MapObjectRecycler.MaxLands
            && recycler.PooledStatics == MapObjectRecycler.MaxStatics, $"{recycler.PooledLands} and {recycler.PooledStatics}");

        var hold = new MapObjectRecycler(world, reuse: false);
        hold.Prefill(10, 10, 500);
        CheckThat("map-warmup leaves hold mode empty", hold.PooledLands == 0 && hold.PooledStatics == 0, "filled");

        var resident = new GUO.Renderer.DepthWorld.DepthWorldResident();
        int room = resident.Quads.Length;
        resident.Quads[room - 1].Aux = new GUO.Renderer.DepthWorld.OrderedWorldDevice.Float4(1, 2, 3, 4);
        resident.Visible[room - 1] = 5;
        resident.Reserve(room * 4);
        bool grown = resident.Quads.Length == room * 4 && resident.Visible.Length == room * 4 && resident.Merged.Length == room * 4;
        resident.Reserve(room);
        CheckThat("map-warmup makes room in the resident world and keeps what it holds", grown && resident.Quads.Length == room * 4
            && resident.Quads[room - 1].Aux.W == 4 && resident.Visible[room - 1] == 5, $"{resident.Quads.Length} quads");

        pool.Clear();
        Chunk.Prefill(world, 3, 100);
        Chunk.Prefill(world, 2, 100);
        CheckThat("map-warmup fills the chunk pool", pool.Count == 3, $"{pool.Count} chunks");
        Chunk chunk = Chunk.Create(world, 5, 6);
        CheckThat("map-warmup chunks are taken", pool.Count == 2 && !chunk.IsDestroyed && chunk.X == 5 && chunk.Y == 6
            && chunk.Mesh.Statics.Vertices.Length >= 100, "not taken, or not usable");
        Chunk.Prefill(world, int.MaxValue, 1);
        CheckThat("map-warmup stops at a full chunk pool", pool.Count == Constants.PREDICTABLE_CHUNKS, $"{pool.Count} chunks");
        pool.Clear();
    }

    private void VerifyHoldersForgetReusedObjects()
    {
        World world = FirstLandFixture<World>();
        Static door = new(world) { FromMap = true };
        var kept = new MapObjectRef(door);
        CheckThat("map-recycler reference finds its object", ReferenceEquals(kept.Object, door), "lost");
        var splat = new SplatObject(null, new SplatPlacement()) { Victim = door };
        try
        {
            CheckThat("map-recycler splat forwards to its victim", ReferenceEquals(SplatObject.Resolve(splat), door), "not forwarded");
            door.Destroy();
            CheckThat("map-recycler splat ignores a destroyed victim", ReferenceEquals(SplatObject.Resolve(splat), splat), "forwarded");
            door.ResetForReuse();
            CheckThat("map-recycler reused static looks alive", !door.IsDestroyed, "the case did not arise");
            CheckThat("map-recycler splat ignores a victim that moved tile", ReferenceEquals(SplatObject.Resolve(splat), splat), "a click would land on another tile");
            CheckThat("map-recycler reference forgets a reused object", kept.Object == null, "still there");
            CheckThat("map-recycler empty reference", default(MapObjectRef).Object == null && new MapObjectRef(null).Object == null, "not null");
        }
        finally
        {
            splat.Mesh.Dispose();
        }
    }
}
