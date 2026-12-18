// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GUO.Assets;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Managers;

namespace GUO.Renderer.SpeedMode.PhysicalWorld;

/// <summary>
/// Game-thread snapshot cache. Native loader revisions plus an exact bounded live
/// record sequence certify reuse; hashes alone never decide equality. New snapshots
/// own their arrays, so returning/replacing this cache cannot mutate an older ticket.
/// </summary>
internal sealed class NativePhysicalWorldCache
{
    private readonly List<ulong> _overlayCandidate = new(), _overlayAccepted = new();
    private readonly List<ulong> _coverageCandidate = new(), _coverageAccepted = new();
    private readonly List<ulong> _pendingOverlay = new(), _pendingCoverage = new();
    private readonly byte[] _loadedScratch = new byte[PhysicalWorldBuilder.MaxSide * PhysicalWorldBuilder.MaxSide];
    private World _world;
    private object _map, _files, _staticData, _landData;
    private PhysicalWorldSnapshot _snapshot;
    private PhysicalRect _bounds, _pendingBounds;
    private NativePhysicalWorldProducer.IncrementalCapture _pending;
    private ulong _worldIdentity, _artRevision;
    private long _mapRevision;
    private int _themeRevision, _season, _facet;
    private bool _acceptedComplete, _pendingComplete, _slitsTransmit, _windowWalls;
    public long CacheHits { get; private set; }
    public long CoverageFastHits { get; private set; }
    public long CacheBuilds { get; private set; }
    public double LastBuildMilliseconds => _snapshot?.Diagnostics.BuildMilliseconds ?? 0;

    public PhysicalWorldSnapshot Capture(World world, PhysicalSnapshotKey key, PhysicalRect bounds)
    {
        var files = Client.Game.UO.FileManager;
        long t0 = Stopwatch.GetTimestamp();
        bool staticMatch = _snapshot != null
            && ReferenceEquals(_world, world) && ReferenceEquals(_map, world.Map)
            && ReferenceEquals(_files, files) && ReferenceEquals(_staticData, files.TileData.StaticData)
            && ReferenceEquals(_landData, files.TileData.LandData) && _worldIdentity == key.World && _facet == key.Facet
            && _mapRevision == files.Maps.DataRevision && _artRevision == files.Arts.DataRevision
            && _themeRevision == ThemeManager.Revision && _season == (int)world.Season
            && _slitsTransmit == GUO.Renderer.Lights.LightOpenings.ProbeSlitsTransmit
            && _windowWalls == GUO.Renderer.Lights.LightOpenings.WindowWallsCast;

        // Resume an active chunk-crossing slice without re-scanning live tiles every intermediate frame.
        if (_pending != null && staticMatch && _pendingBounds == bounds)
        {
            PhysicalWorldSnapshot completed = _pending.Step(0.95);
            return completed == null ? _snapshot : CommitPending(bounds, completed);
        }

        bool signatureComplete = BuildLiveSignature(world, bounds, files.TileData);
        bool metadataAndOverlayMatch = signatureComplete && _acceptedComplete && staticMatch
            && _bounds == bounds
            && CollectionsMarshal.AsSpan(_overlayCandidate).SequenceEqual(CollectionsMarshal.AsSpan(_overlayAccepted));

        if (metadataAndOverlayMatch)
        {
            _pending = null;
            if (CollectionsMarshal.AsSpan(_coverageCandidate).SequenceEqual(CollectionsMarshal.AsSpan(_coverageAccepted)))
            {
                CacheHits++;
                return _snapshot;
            }
            double fastMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            _snapshot = _snapshot.WithCoverage(key, _loadedScratch.AsSpan(0, checked(bounds.Width * bounds.Height)), fastMs);
            _coverageAccepted.Clear();
            _coverageAccepted.AddRange(_coverageCandidate);
            CoverageFastHits++;
            return _snapshot;
        }

        // Chunk-boundary crossing: time-slice the new snapshot across frames (~1.1ms/frame)
        // while keeping the previous immutable snapshot active (zero shadow pop or hitch).
        if (staticMatch && _bounds != bounds)
        {
            _pending = NativePhysicalWorldProducer.BeginIncremental(world, key, bounds, !signatureComplete);
            _pendingBounds = bounds;
            _pendingComplete = signatureComplete;
            _pendingOverlay.Clear();
            _pendingCoverage.Clear();
            if (signatureComplete)
            {
                _pendingOverlay.AddRange(_overlayCandidate);
                _pendingCoverage.AddRange(_coverageCandidate);
            }
            double sigMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (sigMs >= 0.85) return _snapshot;
            PhysicalWorldSnapshot completed = _pending.Step(0.95 - sigMs);
            return completed == null ? _snapshot : CommitPending(bounds, completed);
        }

        _pending = null;
        PhysicalWorldSnapshot next = NativePhysicalWorldProducer.Build(world, key, bounds, !signatureComplete);
        _world = world; _map = world.Map; _files = files;
        _staticData = files.TileData.StaticData; _landData = files.TileData.LandData;
        _worldIdentity = key.World; _facet = key.Facet; _bounds = bounds;
        _mapRevision = files.Maps.DataRevision; _artRevision = files.Arts.DataRevision;
        _themeRevision = ThemeManager.Revision; _season = (int)world.Season;
        _slitsTransmit = GUO.Renderer.Lights.LightOpenings.ProbeSlitsTransmit;
        _windowWalls = GUO.Renderer.Lights.LightOpenings.WindowWallsCast;
        _overlayAccepted.Clear();
        _coverageAccepted.Clear();
        if (signatureComplete)
        {
            _overlayAccepted.AddRange(_overlayCandidate);
            _coverageAccepted.AddRange(_coverageCandidate);
        }
        _acceptedComplete = signatureComplete;
        _snapshot = next; CacheBuilds++;
        return next;
    }

    private PhysicalWorldSnapshot CommitPending(PhysicalRect bounds, PhysicalWorldSnapshot completed)
    {
        _pending = null;
        _bounds = bounds;
        _overlayAccepted.Clear();
        _coverageAccepted.Clear();
        if (_pendingComplete)
        {
            _overlayAccepted.AddRange(_pendingOverlay);
            _coverageAccepted.AddRange(_pendingCoverage);
        }
        _acceptedComplete = _pendingComplete;
        _snapshot = completed;
        CacheBuilds++;
        return completed;
    }

    private bool BuildLiveSignature(World world, PhysicalRect bounds, TileDataLoader tileData)
    {
        _overlayCandidate.Clear();
        _coverageCandidate.Clear();
        int visited = 0;
        foreach (Item item in world.Items.Values)
        {
            if (visited++ >= NativePhysicalWorldProducer.MaxSourceRecords) return false;
            if (item.IsDestroyed || !item.OnGround || item.IsMulti || !InHalo(bounds, item.X, item.Y)) continue;
            Record(1, item.Serial, 0, item, tileData);
        }
        foreach (House house in world.HouseManager.Houses)
        {
            if (visited++ >= NativePhysicalWorldProducer.MaxSourceRecords) return false;
            if (house.Serial == 0) continue;
            for (int i = 0; i < house.Components.Count; i++)
            {
                if (visited++ >= NativePhysicalWorldProducer.MaxSourceRecords) return false;
                Multi component = house.Components[i];
                if (component.IsDestroyed || !InHalo(bounds, component.X, component.Y)) continue;
                Record(2, house.Serial, (uint)i, component, tileData);
                _overlayCandidate.Add(house.Revision);
            }
        }
        int cellCount = checked(bounds.Width * bounds.Height);
        Span<byte> loaded = _loadedScratch.AsSpan(0, cellCount);
        NativePhysicalWorldProducer.FillLoadedCoverage(world, bounds, loaded);
        ulong bits = 0; int bit = 0;
        for (int i = 0; i < cellCount; i++)
        {
            if (loaded[i] != 0) bits |= 1UL << bit;
            if (++bit == 64) { _coverageCandidate.Add(bits); bits = 0; bit = 0; }
        }
        if (bit != 0) _coverageCandidate.Add(bits);
        return true;
    }

    private void Record(ulong kind, uint identity, uint component, GameObject obj, TileDataLoader data)
    {
        _overlayCandidate.Add(kind);
        _overlayCandidate.Add(identity | ((ulong)component << 32));
        _overlayCandidate.Add(obj.X | ((ulong)obj.Y << 16) | ((ulong)(byte)obj.Z << 32) | ((ulong)obj.Graphic << 40));
        // Fractional motion is currently explicitly unsupported by the physical producer.
        // Keep its actual state in the signature so a stopped door/boat qualifies immediately.
        _overlayCandidate.Add(BitConverter.SingleToUInt32Bits(obj.Offset.X) | ((ulong)BitConverter.SingleToUInt32Bits(obj.Offset.Y) << 32));
        _overlayCandidate.Add(BitConverter.SingleToUInt32Bits(obj.Offset.Z));
        if (obj.Graphic < data.StaticData.Length)
        {
            _overlayCandidate.Add((ulong)data.StaticData[obj.Graphic].Flags);
            _overlayCandidate.Add(data.StaticData[obj.Graphic].Height);
        }
        else { _overlayCandidate.Add(ulong.MaxValue); _overlayCandidate.Add(ulong.MaxValue); }
    }

    private static bool InHalo(PhysicalRect b, int x, int y) => x >= b.X - 1 && x <= b.Right && y >= b.Y - 1 && y <= b.Bottom;
}
