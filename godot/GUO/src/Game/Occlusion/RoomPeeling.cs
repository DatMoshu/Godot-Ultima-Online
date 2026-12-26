// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/occlusion/RoomPeeling.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Uohd.Enclosures;

#if GODOT
using GUO.Game.Enclosures;
using GUO.Game.GameObjects;
using GUO.Configuration;
using GUO.Utility;
namespace GUO.Game.Occlusion
#else
using ClassicUO.Game.Enclosures;
using ClassicUO.Game.GameObjects;
using ClassicUO.Configuration;
using ClassicUO.Utility;
namespace ClassicUO.Game.Occlusion
#endif
{
    // One atomic snapshot shared by world visibility and light receivers. Baked room/storey
    // membership owns indoor coverage; live geometry supplies roof attachments.
    internal sealed class RoomPeeling
    {
        private readonly World _world;
        private readonly Dictionary<(int, int), int> _caps = new();
        private Dictionary<(int X, int Y, int Floor, int Cap), uint[]> _weatherCells = new(), _nextWeatherCells;
        internal IEnumerable<(int X, int Y, int Floor, int Cap, uint[] Rows)> WeatherPatches
        {
            get { foreach (var cell in _weatherCells) yield return (cell.Key.X, cell.Key.Y, cell.Key.Floor, cell.Key.Cap, cell.Value); }
        }
        // Pieces the policy lifts beyond its cap columns (roofs, their trim, upper-storey walls), and
        // pieces in its columns it keeps although they are above the cap (a roof continuing into a
        // neighbour's standing roof).
        private HashSet<(int x, int y, int z, int graphic)> _roofRemovals = new(), _roofKept = new();
        private readonly GeometryColumnCache _geometry = new(), _partitions = new(), _doorless = new();
        // HasHorizontalCap's answers, each with the revision it was last checked at and the
        // structure stamp of the chunks under its box.
        private readonly Dictionary<RoomBox,(bool Value,int Structure,ulong Area)> _storeyCaps = new();
        private readonly Func<RoomBox,bool> _hasHorizontalCap;
        private static readonly (int x,int y)[] CardinalNeighbours = { (-1,0),(1,0),(0,-1),(0,1) };
        private static readonly (int x, int y)[] RoofNeighbours = { (-1,-1), (0,-1), (1,-1), (-1,0), (1,0), (-1,1), (0,1), (1,1) };
        private HashSet<(int x, int y, int z, int graphic)> _nextRoofRemovals, _nextRoofKept;
        private object _cacheMap;
        private IEnumerator<bool> _pending;
        private Dictionary<(int, int), int> _nextCaps;
#if PERF_BENCH
        private static readonly bool TracePolicyDiff = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("UOHD_PEEL_DIFF"));
        private int _policyDiffLogs;
#endif
        private Func<EnclosureColumn, int, int, int, SpatialStamp> _pendingLocate;
        private int _x, _y, _z;
        internal SpatialStamp PlayerRoom { get; private set; }
        private SpatialStamp _localPlayerRoom;
        // The located room at the player's tile, and whether that tile is an outer doorway's threshold.
        private SpatialStamp _tileRoom;
        private bool _onThreshold;
        private SpatialStamp _policyRoom, _nextPolicyRoom;
        private int _policyCutoff=EnclosureConstants.Sky, _transitionCutoff=EnclosureConstants.Below;
        private int _observedMap=-1,_observedX,_observedY,_observedZ;
        private SpatialStamp _builtRoom;
        internal SpatialStamp CommittedRoom => _policyRoom;
        internal SpatialStamp BuildRoom => _builtRoom;
        internal bool BuildPending => _pending != null;
        internal int BuildX => _x; internal int BuildY => _y; internal int BuildZ => _z;
        internal int PeelCutoff => _policyCutoff; internal int PeelTransitionCutoff => _transitionCutoff;
        internal int PeeledTiles => _caps.Count;
        internal int CompletedBuilds { get; private set; }
        // Only a room on a storey has a policy. Every outdoor position has the empty key.
        internal readonly record struct PolicyKey(int Map,ulong Volume,ulong Wing,int Floor,int Cap,VolumeType Type,bool RoofTop,(int X,int Y)? Centre=null);
        internal static PolicyKey Key(int map,SpatialStamp room) =>
            !room.Known || room.VolumeId==0 || room.Type==VolumeType.Outdoor ? default
                : new(map,room.VolumeId,room.WingId,room.Floor,room.Cap,room.Type,room.OnRoofTop);
        private sealed record PolicySnapshot(Dictionary<(int,int),int> Caps,
            HashSet<(int,int,int,int)> Removals, HashSet<(int,int,int,int)> Kept, Dictionary<(int,int,int,int),uint[]> Weather,
            SpatialStamp Room, Inputs Inputs);
        private readonly Dictionary<PolicyKey,PolicySnapshot> _policies = new();
        private readonly Queue<(PolicyKey Key,PolicySnapshot Value)> _policyOrder = new();
        private IEnumerator<(SpatialStamp Room,int X,int Y,int Z)> _warm;
        private PolicyKey _pendingKey;
        private PolicyKey? _committedKey;
        private Inputs _pendingInputs;
        private PolicySnapshot _publishedSnapshot;
        private bool _background;
        private int _cacheStructure=-1,_cacheTopology=-1,_cacheRange=-1,_warmX=int.MinValue,_warmY;
        internal int PolicyCacheHits { get; private set; }
        internal int PolicyCacheMisses { get; private set; }
        internal int StaleBuildsDiscarded { get; private set; }
        internal double LastUpdateMs { get; private set; }
        internal double WorstUpdateMs { get; private set; }
        internal bool CurrentPolicyMatches => _caps.Count==0 && (_pending==null || _background)
            || RetainUnknown(PlayerRoom,_caps.ContainsKey((_world.Player.X,_world.Player.Y)))
            || _committedKey==CurrentKey() && (_publishedSnapshot==null || Centred(_publishedSnapshot.Inputs));
        internal void ResetDiagnostics()
        {
            PolicyCacheHits=PolicyCacheMisses=StaleBuildsDiscarded=0;
            LastUpdateMs=WorstUpdateMs=0;
        }
        public int Revision { get; private set; }
        internal int WeatherRevision { get; private set; }
#if GODOT
        public bool Enabled => GUO.Renderer.Uohd.WorldView.Available && ProfileManager.CurrentProfile?.RoomAwareRoofPeeling == true
            && _world.Enclosures.TopologyAvailable;
#else
        public bool Enabled => ProfileManager.CurrentProfile?.RoomAwareRoofPeeling == true;
#endif
        // A classic height cut needs positive local evidence of overhead shelter. An
        // uncertain sample in a boundary wall must not uncover the building next to it.
        public bool ClassicFallback => Enabled && _caps.Count == 0 && CanUseClassicFallback(PlayerRoom,_localPlayerRoom);
        internal static bool CanUseClassicFallback(SpatialStamp room,SpatialStamp local) =>
            !room.Known && local.Known && !local.OnRoofTop && local.Cap!=EnclosureConstants.Sky
            && local.Cap-local.Floor>=EnclosureConstants.RoomClearance;
        public RoomPeeling(World world) { _world = world; _hasHorizontalCap=HasHorizontalCap; }

        public void Invalidate() { WeatherRevision++; _observedMap=-1; _owners.Clear(); _geometry.Clear(); _partitions.Clear(); _doorless.Clear(); ResetPolicies(); ClearPolicy(); }

        // Peeling never removes terrain. Preserve the height cut in basements
        // and on stairs below land, even when a room is known.
        internal bool UseLocalCut(int x, int y, int z) =>
            Enabled && !ClassicFallback && !LandAbovePlayer(x, y, z + 1);

        private bool LandAbovePlayer(int x, int y, int z)
        {
            var chunk = _world.Map.GetChunk(x, y, false);
            for (GameObject obj = chunk?.GetHeadObject(x % 8, y % 8); obj != null; obj = obj.TNext)
                if (obj is Land land)
                    return (land.IsStretched ? land.AverageZ : land.Z) >= z;
            return false;
        }

        public void Update()
        {
            long start=Stopwatch.GetTimestamp();
            try { UpdateCore(); }
            finally
            {
                LastUpdateMs=(Stopwatch.GetTimestamp()-start)*1000.0/Stopwatch.Frequency;
                WorstUpdateMs=Math.Max(WorstUpdateMs,LastUpdateMs);
            }
        }

        private readonly Dictionary<RoomTable,(Inputs Inputs,BuildingGraph Graph)> _graphs=new();

        private BuildingGraph Graph(RoomTable table, Inputs inputs=null)
        {
            if (!_graphs.TryGetValue(table,out var known))
            {
                var reads=new Inputs();
                var graph=BuildingGraph.Build(table,(cx,cy,z)=>
                {
                    if (cx<0 || cy<0) return 0;
                    int tx=cx/22,ty=cy/22;
                    Observe(reads,tx,ty);
                    var column=ReadDoorless(tx,ty);
                    return column==null ? 0 : _world.Enclosures.Locate(column,cx-tx*22-11,cy-ty*22-11,z).VolumeId;
                },OnLand);
                _graphs[table]=known=(reads,graph);
            }
            if (inputs!=null && inputs.Tables.Add(table)) foreach (var pair in known.Inputs) inputs.TryAdd(pair.Key,pair.Value);
            return known.Graph;
        }

        private bool OnLand(int x,int y,int z)
        {
            for (var obj=_world.Map.GetTile(x,y);obj!=null;obj=obj.TNext)
                if (obj is Land land) return Math.Abs(land.Z-z)<=BuildingGraph.StackStep || Math.Abs(land.AverageZ-z)<=BuildingGraph.StackStep;
            return false;
        }

        private void ResetPolicies()
        {
            _graphs.Clear();
            _pending?.Dispose(); _pending=null;
            _policies.Clear(); _policyOrder.Clear(); _warm=null; _warmX=int.MinValue;
            _storeyCaps.Clear(); _buildingSeeds.Clear(); _seedKnown=false;
            _committedKey=null;
        }

        // Where the current storey's policy is built from: the player's room, or for a room of a
        // building (BuildingGraph) that building's own seed on the storey (BuildingSeed).
        private (SpatialStamp Room,int X,int Y,int Z) CurrentSeed()
        {
            var p=_world.Player;
            if (!PlayerRoom.Known || PlayerRoom.Type==VolumeType.Outdoor) return (PlayerRoom,p.X,p.Y,p.Z);
            var input=(PlayerRoom,_world.MapIndex,(int)p.X,(int)p.Y,(int)p.Z);
            if (_seedKnown && _seedInput.Equals(input)) return _seed;
            var tables=_world.Enclosures.Store.AuthoritativeAt(_world.MapIndex,p.X,p.Y);
            _seed=BuildingSeed(tables,CanonicalStorey(tables,PlayerRoom,p.Z,_hasHorizontalCap),p.X,p.Y,p.Z);
            _seedInput=input; _seedKnown=true;
            return _seed;
        }
        // CurrentSeed's last answer; ResetPolicies and structure changes forget it.
        private (SpatialStamp,int,int,int,int) _seedInput;
        private (SpatialStamp Room,int X,int Y,int Z) _seed;
        private bool _seedKnown;

        // Every room of one building's storey builds the same policy, from one seed: the building's
        // enclosed room on that storey with the lowest identity, at its largest box's middle. Built
        // from the player's own room each room lifted a different part of the building (Luna's
        // vault kept the corner shops' roofs, its hall lifted them), and walking from one room to
        // the next rebuilt and changed what lifted. A porch joins only from inside the rooms'
        // bounds under a floor slab (Luna's hall under its upper floor): standing on a porch in
        // front of a building, it does not peel.
        private readonly Dictionary<(ulong,ulong,int,int,VolumeType,int,int),(SpatialStamp Room,int X,int Y,int Z)> _buildingSeeds=new();

        private (SpatialStamp Room,int X,int Y,int Z) BuildingSeed(IEnumerable<RoomTable> tables,SpatialStamp room,int x,int y,int z)
        {
            if (!_world.Enclosures.TopologyAvailable || !room.Known || room.VolumeId==0 || room.OnRoofTop
                || room.Type==VolumeType.Outdoor) return (room,x,y,z);
            if (LowerDeck(tables,room.VolumeId,x,y,z,ReadDoorless) is { } at)
                (room,x,y,z)=(CanonicalStorey(tables,room with { WingId=at.Wing,Floor=at.Z },at.Z,_hasHorizontalCap),at.X,at.Y,at.Z);
            var none=(room,x,y,z);
            bool porch=Porch(room.Type);
            if (porch && room.Cap==EnclosureConstants.Sky) return none;
            var cacheKey=(room.VolumeId,room.WingId,room.Floor,room.Cap,room.Type,porch?x:0,porch?y:0);
            // A room with no building seed builds from where it is asked about: only a found seed
            // is remembered (the first caller's tile, a warm candidate's on the stair, built the
            // gallery from there and lifted the void beyond it).
            if (_buildingSeeds.TryGetValue(cacheKey,out var known)) return known.Room.Known ? known : none;
            var result=none;
            bool found=false;
            foreach (var table in tables)
            {
                var graph=Graph(table);
                // A porch tile under the building's porch storey (the hall under Luna's upper floor).
                ulong building=porch ? graph.StoreyOver(x,y,room.Cap) : graph.Holds(room.VolumeId) ? graph.BuildingOf(room.VolumeId) : 0;
                if (building==0) continue;
                int x0=int.MaxValue,y0=int.MaxValue,x1=int.MinValue,y1=int.MinValue;
                var single=new[] { table };
                var candidates=new List<(ulong Volume,RoomRecord Record,RoomBox Box)>();
                foreach (var record in table.Rooms)
                {
                    if (record.Boundary || !Indoor(record)) continue;
                    ulong volume=Volume(table,record);
                    if (graph.BuildingOf(volume)!=building) continue;
                    // Only a room with its main floor on this storey: a hall's pillar topped at the
                    // gallery is no seed of the gallery (Castle Britain's throne hall).
                    if (!MainFloorOnStorey(single,volume,room.Floor)) continue;
                    foreach (var box in record.Boxes)
                    {
                        if (Math.Abs(box.Floor-room.Floor)>StoreyStep || box.Cap-box.Floor<EnclosureConstants.RoomClearance) continue;
                        x0=Math.Min(x0,box.X0/22); y0=Math.Min(y0,box.Y0/22); x1=Math.Max(x1,(box.X1-1)/22); y1=Math.Max(y1,(box.Y1-1)/22);
                        candidates.Add((volume,record,box));
                    }
                }
                if (candidates.Count==0) break;
                // The box whose middle is nearest the building's middle, so the whole building lies
                // in the seed's reach (then the larger box, then the lower identity).
                static (int X,int Y) Middle(RoomBox box) => ((box.X0+box.X1)/2/22,(box.Y0+box.Y1)/2/22);
                int Span((int X,int Y) at) => Math.Max(Math.Max(at.X-x0,x1-at.X),Math.Max(at.Y-y0,y1-at.Y));
                (int,long,ulong) Rank((ulong Volume,RoomRecord Record,RoomBox Box) c) =>
                    (Span(Middle(c.Box)),-(long)(c.Box.X1-c.Box.X0)*(c.Box.Y1-c.Box.Y0),c.Volume);
                var best=candidates[0];
                foreach (var candidate in candidates) if (Rank(candidate).CompareTo(Rank(best))<0) best=candidate;
                // A building of one room builds from where the player stands, as any room does: a
                // seed at its middle walked Nujel'm's gallery from the far side and lifted the slab
                // over the hall's void, which the gallery keeps.
                if (!porch && candidates.TrueForAll(c => c.Volume==room.VolumeId)) break;
                if (porch && (x<x0 || x>x1 || y<y0 || y>y1 || StoreyRoof(_world.Map,x,y,room.Cap,room.Floor))) break;
                // The policy is built within the view range of its seed: a building larger than that
                // (a palace, a castle) builds from the player's own room, or the room the player
                // stands in could lie beyond the seed's reach and keep its roof.
                var (sx,sy)=Middle(best.Box);
                if (Span((sx,sy))>(_cacheRange<0 ? 24 : _cacheRange)-2) break;
                var seed=CanonicalStorey(single,new SpatialStamp { Known=true,Type=best.Record.Type,VolumeId=best.Volume,
                    WingId=Wing(table,best.Record),Floor=best.Box.Floor,Cap=best.Box.Cap },best.Box.Floor,_hasHorizontalCap);
                result=(seed,sx,sy,best.Box.Floor); found=true;
                break;
            }
            _buildingSeeds[cacheKey]=found ? result : default;
            return result;
        }
        private PolicyKey CurrentKey() => Key(_world.MapIndex,CurrentSeed().Room);

        internal static bool RetainUnknown(SpatialStamp actual,bool ownedFootprint) => !actual.Known && ownedFootprint;

        private void UpdateCore()
        {
            var p=_world.Player;
            if(p==null) return;
            if(!Enabled)
            {
                ResetPolicies(); ClearPolicy(); PlayerRoom=default;
                _owners.Clear(); _geometry.Clear(); _partitions.Clear(); _doorless.Clear(); return;
            }
#if PERF_BENCH
            using var perfPeel=Uohd.ClientPerf.PerfHooks.Measure(Uohd.ClientPerf.Stage.RoofPeeling);
#endif
#if GODOT
            Movement.ClientFootprintSource.EnsureShapes();
#else
            Pathfinder.EnsureFootprints();
#endif
            if(!ReferenceEquals(_cacheMap,_world.Map)) { Invalidate(); _cacheMap=_world.Map; }
            int structure=GameObject.StructureRevision,topology=_world.Enclosures.TopologyVersion;
            int range=Math.Min(24,(int)_world.ClientViewRange);
            bool changed=topology!=_cacheTopology || range!=_cacheRange;
            if(changed)
            {
                ResetPolicies();
                _cacheTopology=topology;_cacheRange=range;
            }
            if(structure!=_cacheStructure)
            {
                // Map blocks streaming in move the global revision all the time; each of them used
                // to throw every policy away and rebuild the current one with a 16 ms budget.
                if(!changed) DropChangedPolicies();
                _buildingSeeds.Clear(); _seedKnown=false;
                _cacheStructure=structure; changed=true;
            }
            if(changed || _observedMap!=_world.MapIndex || _observedX!=p.X || _observedY!=p.Y || _observedZ!=p.Z)
            {
                _tileRoom=LocatePlayerTile(p.X,p.Y,p.Z);
                _onThreshold=Indoor(_tileRoom)
                    && Threshold(p.X,p.Y,p.Z);
                _observedMap=_world.MapIndex;_observedX=p.X;_observedY=p.Y;_observedZ=p.Z;
            }
            // A doorway is not yet inside: a baked room's box reaches into its threshold, and the
            // tower lifted with the player still under the lintel (Luna's gate tower). There the
            // player is outdoors, unless the building's policy already owns the tile: stepping back
            // out through it from inside keeps the roof lifted.
            PlayerRoom=_onThreshold && !_caps.ContainsKey((p.X,p.Y))
                ? _tileRoom with { Type=VolumeType.Outdoor,VolumeId=0,WingId=0,Cap=EnclosureConstants.Sky,OnRoofTop=false }
                : _tileRoom;
            // An unknown tile inside the last footprint gives no reason to lower its roof.
            if (RetainUnknown(PlayerRoom,_caps.ContainsKey((p.X,p.Y))))
            {
                UpdateTransitionCutoff(p.Z+p.Offset.Z/4.0);
                return;
            }
            var key=CurrentKey();
            if (key==default)
            {
                // Outdoor steps have no policy. Leave work on the approaching building intact.
                if (_publishedSnapshot!=null) ClearPolicy();
                if (!_world.Enclosures.TopologyAvailable) return;
                if (_committedKey==null) CompletedBuilds++;
                _committedKey=key;
            }
            else if (_committedKey!=key || !Centred(_publishedSnapshot.Inputs))
            {
                var seed=CurrentSeed();
                if (Cached(key,seed.X,seed.Y) is { } cached)
                {
                    PolicyCacheHits++; Publish(key,cached);
                }
                else
                {
                    if (ShouldDiscardSnapshot(seed.Room,_caps.ContainsKey((p.X,p.Y)))) ClearPolicy();
                    if (_pending==null || _pendingKey!=key)
                    {
                        _pending?.Dispose();
                        PolicyCacheMisses++;
                        StartBuild(seed.X,seed.Y,seed.Z,seed.Room,range);
                    }
                    _background=false;
                    Advance(16);
                    UpdateTransitionCutoff(p.Z+p.Offset.Z/4.0);
                    return;
                }
            }
            // Resolve one nearby room at a time, only when the previous one has finished.
            _background=true;
            if (_pending==null)
            {
                if (_warmX!=p.X || _warmY!=p.Y)
                {
                    _warmX=p.X; _warmY=p.Y;
                    _warm=WarmCandidates(p.X,p.Y,p.Z).GetEnumerator();
                }
                if (_warm.MoveNext())
                {
                    var candidate=_warm.Current;
                    StartBuild(candidate.X,candidate.Y,candidate.Z,candidate.Room,range);
                }
            }
            if (_pending!=null) Advance(1);
            UpdateTransitionCutoff(p.Z+p.Offset.Z/4.0);
        }

        // Recheck only the columns read. Their stamps are dirty bits, not evidence of a change.
        private sealed class Inputs : Dictionary<(int X,int Y,bool Edge),(int Stamp,ulong Hash)>
        {
            internal readonly HashSet<RoomTable> Tables=new();
            internal (int X,int Y)? Centre;
        }

        private PolicySnapshot Cached(PolicyKey key,int x,int y) =>
            _policies.GetValueOrDefault(key) ?? _policies.GetValueOrDefault(key with { Centre=(x,y) });
        private bool Centred(Inputs inputs) => inputs.Centre is not { } at || at==(CurrentSeed().X,CurrentSeed().Y);

        private void Observe(Inputs inputs,int x,int y,bool edge=false)
        {
            if (inputs.ContainsKey((x,y,edge))) return;
            ulong hash=Fingerprint(x,y,edge,ownerOnly:true);
            inputs[(x,y,edge)]=(ColumnStamp(x,y),hash);
        }

        private bool Changed(Inputs inputs)
        {
            foreach (var (at,old) in inputs)
            {
                int stamp=ColumnStamp(at.X,at.Y);
                if (stamp==old.Stamp) continue;
                if (_world.Map.GetChunk(at.X,at.Y,false)==null || Fingerprint(at.X,at.Y,at.Edge,ownerOnly:true)!=old.Hash) return true;
                inputs[at]=(stamp,old.Hash);
            }
            return false;
        }

        private void DropChangedPolicies()
        {
            foreach (var pair in _graphs.Where(p=>Changed(p.Value.Inputs)).ToArray()) _graphs.Remove(pair.Key);
            foreach (var pair in _policies.Where(p=>Changed(p.Value.Inputs)).ToArray()) _policies.Remove(pair.Key);
            if (_publishedSnapshot!=null && Changed(_publishedSnapshot.Inputs)) _committedKey=null;
            if (_pending!=null && Changed(_pendingInputs)) { _pending.Dispose(); _pending=null; StaleBuildsDiscarded++; }
            _warmX=int.MinValue;
        }

        private IEnumerable<(SpatialStamp Room,int X,int Y,int Z)> WarmCandidates(int x,int y,int z)
        {
            var tables=new HashSet<RoomTable>();
            for(int dy=-6;dy<=6;dy+=3) for(int dx=-6;dx<=6;dx+=3)
                foreach(var table in _world.Enclosures.Store.AuthoritativeAt(_world.MapIndex,x+dx,y+dy)) tables.Add(table);
            var candidates=new List<(RoomTable,RoomRecord,RoomBox,int,int,int,int Distance)>();
            foreach (var table in tables) foreach (var room in table.Rooms)
            {
                if (room.Boundary || room.Type==VolumeType.Outdoor) continue;
                foreach (var box in room.Boxes)
                {
                    int tx=Math.Clamp(x,box.X0/22,(box.X1-1)/22),ty=Math.Clamp(y,box.Y0/22,(box.Y1-1)/22);
                    int distance=Math.Max(Math.Abs(tx-x),Math.Abs(ty-y));
                    if (distance>6 || Math.Abs(box.Floor-z)>40) continue;
                    int feet=z+8>=box.Floor && z<box.Cap ? z : box.Floor;
                    candidates.Add((table,room,box,tx,ty,feet,distance+Math.Abs(feet-z)));
                }
            }
            var seen=new HashSet<(ulong,ulong,int)>();
            foreach (var (table,room,box,tx,ty,feet,_) in candidates.OrderBy(c=>c.Distance))
            {
                ulong volume=Volume(table,room),wing=Wing(table,room);
                if (!seen.Add((volume,wing,feet))) continue;
                var stamp=new SpatialStamp { Known=true,Type=room.Type,Floor=box.Floor,Cap=box.Cap,VolumeId=volume,WingId=wing };
                var single=new[] { table };
                var seed=BuildingSeed(single,CanonicalStorey(single,stamp,feet,_hasHorizontalCap),tx,ty,feet);
                if (Cached(Key(_world.MapIndex,seed.Room),seed.X,seed.Y)==null) yield return seed;
            }
        }

        private void StartBuild(int x,int y,int z,SpatialStamp originRoom,int viewRange)
        {
            _x=x;_y=y;_z=z;
            _builtRoom=originRoom;
            _pendingKey=Key(_world.MapIndex,originRoom);
            var inputs=_pendingInputs=new Inputs();
            _nextCaps=new();_nextWeatherCells=new();
            // The storey walk passes every door. Only a leaf outside the reached floor
            // can still bound a ceiling, where the walk supplies no evidence of a passage.
            var columns=new Dictionary<(int,int),EnclosureColumn>();
            var walked=new HashSet<(int,int)>();
            var stood=new HashSet<(int,int)>();
            EnclosureColumn Read(int x,int y)
            {
                if (x<0 || y<0) return null;
                if (columns.TryGetValue((x,y),out var column)) return column;
                Observe(inputs,x,y);
                return columns[(x,y)]=ReadDoorless(x,y);
            }
            bool Boundary(int x,int y)
            {
                if (stood.Contains((x,y))) return false;
                Observe(inputs,x,y,true);
                return RoomPeeling.Pieces(_world.Map,x,y).Any(p=>p.Shape?.Class==PieceClass.Door);
            }
            EnclosureColumn Edge(int x,int y) => Boundary(x,y) ? ReadColumn(x,y) : Read(x,y);
            EnclosureColumn PartitionColumn(int x,int y) => ReadCached(_partitions,x,y,true,doors:Boundary(x,y));
            IEnumerable<(GameObject Obj,StructuralShape Shape)> Pieces(int x,int y)
            {
                Observe(inputs,x,y);
                return RoomPeeling.Pieces(_world.Map,x,y);
            }
            bool Partition(int x, int y, int cx, int cy, int floor, int cap) => BlocksPartition(PartitionColumn(x, y)?.At(cx, cy), floor, cap);
            _pendingLocate = (c, sx, sy, z) =>
            {
                var stamp=_world.Enclosures.Locate(c, sx, sy, z);
                foreach (var known in _graphs.Values) if (known.Graph.Nooks.Contains(stamp.VolumeId)) stamp.Type=VolumeType.ArcadeOrPorch;
                return stamp;
            };
            _nextRoofRemovals = new(); _nextRoofKept = new();
            IEnumerable<bool> Work()
            {
                var caps=_nextCaps;
                RoomTable[] Tables(int x,int y) => _world.Enclosures.Store.AuthoritativeAt(_world.MapIndex,x,y);
                var seed=CanonicalStorey(Tables(_x,_y),originRoom,_z,_hasHorizontalCap);
                var drops=new StoreyDrops(seed.Floor,Read);
                bool chunkCut=false;
                // A porch is only the covered ground a body walks to from the player: its volume may
                // run on under a stilt house's deck or past posts no one passes (Papua).
                if (AddTopologyRoom(Tables(_x,_y),seed,_z,caps,_nextWeatherCells,()=>chunkCut=true,StoreyStep,(_x,_y,viewRange))
                    && (chunkCut || Porch(seed.Type)))
                {
                    // A clipped walk answers for its centre only. Never publish it for another position.
                    if (caps.Keys.Any(t=>Math.Max(Math.Abs(t.Item1-x),Math.Abs(t.Item2-y))>viewRange)) inputs.Centre=(x,y);
                    foreach (var step in KeepReachableSteps(caps,_x,_y,0,0,seed.Floor,Read,_nextWeatherCells,viewRange,drops)) yield return step;
                }
                // The buildings whose rooms lift: the seed's own (BuildingGraph); for a porch, the one whose
                // open storey it is, or runs under (Castle Britain's).
                var buildings=new HashSet<ulong>();
                foreach (var table in Tables(_x,_y))
                    if (Porch(seed.Type))
                    {
                        foreach (int level in new[] { seed.Floor,seed.Cap })
                            if (Graph(table,inputs).StoreyOver(_x,_y,level) is var storey && storey!=0) buildings.Add(storey);
                    }
                    else if (Graph(table,inputs).Holds(seed.VolumeId)) buildings.Add(Graph(table,inputs).BuildingOf(seed.VolumeId));
                // A room standing on a porch's ceiling makes the porch a recess of that building, not a
                // canopy of its own: lifting only its columns would cut a hole through the storey above.
                // Not the hall below whose stair climbs past the ceiling under the roof (Luna's bank).
                bool recess=false;
                if (Porch(seed.Type))
                    foreach (var step in RoomOnCeilingSteps(Read,_pendingLocate,caps.Keys,seed.Cap,()=>recess=true,
                        (x,y,volume)=>StandsOnCeiling(Tables(x,y),volume,seed.Cap))) yield return step;
                // Under one ceiling with a room: a verge over outdoor air is that room's roof and never
                // lifts alone; a broad covered hall is a hall of its building (Magincia's stores).
                if (Porch(seed.Type) && SharesRoomCeiling(Read,_pendingLocate,caps,seed))
                    if (IsRoofVerge(caps)) caps.Clear(); else recess=true;
                // A chunk-cut storey was walked only as far as doors are known: ownership may not
                // spread past that walk, through a doorway whose door is beyond the view range.
                var domain=chunkCut ? (X:_x,Y:_y,Radius:viewRange) : OwnershipDomain(Tables(_x,_y),seed,_x,_y,viewRange);
                int walkCap=seed.Cap;
                foreach (int value in caps.Values) walkCap=Math.Min(walkCap,value);
                bool Ceiling(int x,int y,int cap)
                {
                    foreach (var (obj,shape) in Pieces(x,y))
                        if (shape!=null && shape.Class is PieceClass.Floor or PieceClass.Roof && obj.Z+shape.Top>=cap) return true;
                    return false;
                }
                // A roof over the storey: any roof piece rising above head height, down to a low eave.
                bool PitchedRoof(int x,int y,int cap)
                {
                    foreach (var (obj,shape) in Pieces(x,y))
                        if (shape?.Class==PieceClass.Roof && obj.Z+shape.Top>=Math.Min(cap,seed.Floor+EnclosureConstants.RoomClearance)) return true;
                    return false;
                }
                // With its doors open the walk would leave the building: out of a door onto the porch
                // under its eave, and in at the next building's door (the armourer, the merchants' guild
                // and Strength and Steel share one). Porch or street air under the storey's own roof is
                // outside; under a flat slab it is the building's open storey (Castle Britain's, Sweet
                // Dreams Inn's porch under its upper rooms, Luna's ground-floor hall).
                bool EaveOutside(int x,int y)
                {
                    if (!StoreyRoof(_world.Map,x,y,walkCap,seed.Floor)) return false;
                    var column=Read(x,y);
                    foreach (var (region,air) in Airs(column))
                        if (air.Supported && Math.Abs(air.Floor-seed.Floor)<=StoreyStep
                            && _pendingLocate(column,region.X0-11,region.Y0-11,air.Floor) is { Known: true } stamp && !Indoor(stamp)) return true;
                    return false;
                }
                // The storey as walked under its ceiling, from the seed, through its doorways (Read leaves
                // doors out); under a flat slab, ownership crosses a wall or into another room only onto it.
                // Walked also holds the walls that bound it; stood, only where a body stands.
                // The walk asks about every cell's edge: answer each tile once.
                var storeyTiles=new Dictionary<(int,int),bool>();
                bool StoreyTile(int x,int y)
                {
                    if (caps.ContainsKey((x,y))) return true;
                    if (!storeyTiles.TryGetValue((x,y),out bool known))
                        storeyTiles[(x,y)]=known=Ceiling(x,y,walkCap) && !EaveOutside(x,y);
                    return known;
                }
                // A room the walk enters brings its building too, across a covered passage between two
                // wings (Magincia's stores).
                if (caps.Count!=0 && (Indoor(seed) || recess || buildings.Count!=0))
                    foreach (var step in WalkStoreySteps(_x,_y,0,0,seed.Floor,Read,StoreyTile,walked,domain.Radius,drops,
                        visit:(x,y,region,floor)=>
                        {
                            stood.Add((x,y));
                            if (_pendingLocate(Read(x,y),region.X0-11,region.Y0-11,floor) is not { Known: true } stamp || !Indoor(stamp)) return;
                            foreach (var table in Tables(x,y))
                                if (Graph(table,inputs).Holds(stamp.VolumeId)) buildings.Add(Graph(table,inputs).BuildingOf(stamp.VolumeId));
                        })) yield return step;
                bool stilts=recess && buildings.Count==0;
                if (stilts)
                {
                    // Under a raised building nobody walks into from here (a stilt house over the
                    // swamp) only the cover over the player lifts: beside the posts, under the
                    // eaves, the deck and the house on it stay (Papua).
                    var local=LocateTopology(Tables(_x,_y),_x,_y,_z,default);
                    int over=local.Known && local.Cap!=EnclosureConstants.Sky ? local.Cap : seed.Cap;
                    // Under its roof's edge the player stands outside: nothing lifts.
                    bool eave=false;
                    foreach (var (obj,shape) in Pieces(_x,_y)) eave|=shape?.Class==PieceClass.Roof && Math.Abs(obj.Z-over)<=3;
                    foreach (var tile in new List<(int,int)>(caps.Keys)) if (eave || caps[tile]<over-3) caps.Remove(tile);
                    seed.Cap=Math.Max(seed.Cap,over);
                }
                // Every room of the building on this storey lifts: its rooms joined by doorways and
                // stacked storeys (BuildingGraph), behind closed doors too, never a neighbour sharing its
                // table (a row house behind a party wall, Ocllo).
                var architecture=new HashSet<(int,int)>();
                var volumes=new HashSet<ulong>{seed.VolumeId};
                if (caps.Count!=0)
                    foreach (var table in Tables(_x,_y))
                    {
                        var graph=Graph(table,inputs);
                        foreach (var room in table.Rooms)
                        {
                            yield return true;
                            ulong volume=Volume(table,room),wing=Wing(table,room);
                            if (volume!=seed.VolumeId && !graph.InBuildings(volume,buildings)) continue;
                            volumes.Add(volume);
                            bool entered=room.Boundary || !Indoor(room) || volume==seed.VolumeId && wing==seed.WingId;
                            foreach (var box in room.Boxes)
                            {
                                if (box.Cap<=seed.Floor) continue;
                                bool reached=false;
                                for (int y=Math.Max(domain.Y-domain.Radius,box.Y0/22);y<=Math.Min(domain.Y+domain.Radius,(box.Y1-1)/22);y++)
                                    for (int x=Math.Max(domain.X-domain.Radius,box.X0/22);x<=Math.Min(domain.X+domain.Radius,(box.X1-1)/22);x++)
                                    { architecture.Add((x,y)); reached=true; }
                                if (entered || !reached || Math.Abs(box.Floor-seed.Floor)>StoreyStep) continue;
                                entered=true;
                                var own=new[] { table };
                                var storey=CanonicalStorey(own,new SpatialStamp { Known=true,Type=room.Type,VolumeId=volume,WingId=wing,
                                    Floor=box.Floor,Cap=box.Cap },seed.Floor,_hasHorizontalCap);
                                // Only a room with floor on this storey: a pillar topped at the gallery is the
                                // throne hall's, but the hall is not entered from the gallery.
                                if (MainFloorOnStorey(own,volume,seed.Floor))
                                    AddTopologyRoom(own,storey,seed.Floor,caps,_nextWeatherCells,floorReach:StoreyStep,near:(_x,_y,viewRange));
                            }
                        }
                    }
                var rooms=new HashSet<(int,int)>(stilts ? Array.Empty<(int,int)>() : caps.Keys);
                if (stilts) stood.Clear();
                rooms.UnionWith(stood);
                foreach (var step in ExpandCeilingOwnershipSteps(Edge,_pendingLocate,seed,domain.X,domain.Y,
                    domain.Radius,caps,Partition,(x,y)=>architecture.Contains((x,y)),Ceiling,_nextWeatherCells,
                    pitchedRoof:PitchedRoof,walked:walked,stood:stood,ownVolume:volumes.Contains,drops:drops)) yield return step;
                bool OwnWall(int x,int y)
                {
                    int own=caps.TryGetValue((x,y),out int known)?known:seed.Cap;
                    return PartitionColumn(x,y) is { } column && Array.Exists(column.Regions,region => BlocksPartition(region,seed.Floor,own));
                }
                // A balcony: the storey line's floor carried on past the walls over open or porch air,
                // with no other building's room under or beside it, goes with the storey (Umbra's
                // cantilevered south balcony stood alone over the street).
                if ((Indoor(seed) || recess) && caps.Count!=0)
                {
                    int line=seed.Cap;
                    // Under the slab, or standing on it: a neighbour's raised room on the same floor.
                    bool ForeignRoom(int x,int y)
                    {
                        var column=Read(x,y);
                        foreach (var (region,air) in Airs(column))
                            if (air.Floor<=line+StoreyStep && air.Cap>seed.Floor-EnclosureConstants.RoomClearance
                                && _pendingLocate(column,region.X0-11,region.Y0-11,air.Floor) is { Known: true } stamp
                                && Indoor(stamp) && !volumes.Contains(stamp.VolumeId)) return true;
                        return false;
                    }
                    // Open or porch air under the slab, or the building's wall it rests on. A room's air
                    // under it makes the slab that room's ceiling: the cap over Nujel'm's hall, seen from
                    // the gallery around it.
                    bool Balcony(int x,int y)
                    {
                        bool slab=false;
                        foreach (var (obj,shape) in Pieces(x,y)) slab|=obj.Z==line && shape?.Class==PieceClass.Floor;
                        if (!slab || Read(x,y) is not { } column) return false;
                        bool under=Array.Exists(column.Regions,region => BlocksPartition(region,seed.Floor,line));
                        foreach (var (region,air) in Airs(column))
                        {
                            if (air.Floor>=line || air.Cap>line+3 || air.Cap<=air.Floor) continue;
                            if (_pendingLocate(column,region.X0-11,region.Y0-11,air.Floor) is { Known: true } stamp && Indoor(stamp)) return false;
                            under=true;
                        }
                        return under && !ForeignRoom(x,y) && !Array.Exists(RoofNeighbours,side => ForeignRoom(x+side.x,y+side.y));
                    }
                    var frontier=new List<(int,int)>();
                    foreach (var entry in caps) if (entry.Value<=line) frontier.Add(entry.Key);
                    for (int depth=0;depth<BalconyTiles && frontier.Count!=0;depth++)
                    {
                        var next=new List<(int,int)>();
                        foreach (var tile in frontier) foreach (var side in CardinalNeighbours)
                        {
                            yield return true;
                            var at=(tile.Item1+side.x,tile.Item2+side.y);
                            if (caps.ContainsKey(at) || !Balcony(at.Item1,at.Item2)) continue;
                            caps[at]=line; next.Add(at);
                        }
                        frontier=next;
                    }
                }
                var roofs=new Dictionary<(int,int),List<RoofPiece>>();
                List<RoofPiece> Roofs(int x,int y)
                {
                    if (roofs.TryGetValue((x,y),out var placed)) return placed;
                    roofs[(x,y)]=placed=new();
                    if (x>=0 && y>=0)
                        foreach (var (obj,shape) in Pieces(x,y))
                            if (shape?.Class==PieceClass.Roof) placed.Add(new(x,y,obj.Z,obj.Z+shape.Top,obj.Graphic));
                    return placed;
                }
                void Trim(int x,int y,int lowestRoof,int roofTop)
                {
                    foreach (var (obj,shape) in Pieces(x,y))
                        if (RoofTrimMatches(shape,obj.Z,lowestRoof,roofTop)) _nextRoofRemovals.Add((x,y,obj.Z,obj.Graphic));
                }
                foreach (var step in BuildRoofPolicySteps(Edge,_pendingLocate,seed,caps,rooms,volumes.Contains,Roofs,_nextRoofRemovals,_nextRoofKept,
                    Trim,OwnWall,(x,y)=>walked.Contains((x,y)) || PitchedRoof(x,y,seed.Cap))) yield return step;
                bool Placed(int x,int y,int z,int graphic)
                {
                    foreach (var (obj,_) in Pieces(x,y)) if (obj.Z==z && obj.Graphic==graphic) return true;
                    return false;
                }
                foreach (var step in KeepBoundaryFloorsSteps(Read,caps,seed.Floor,_nextRoofRemovals,_nextRoofKept,Placed)) yield return step;
                CutWells(caps,seed);
                _nextPolicyRoom=seed;
            }
            _pending = Work().GetEnumerator();
        }

        // A stairwell, light well or tall hall reaches higher than the player's storey. What stands above
        // the storey line there belongs to the next storey and goes with the rest: its walls, which may
        // start within the floor's beam, and a gallery's railing (Castle Britain's over the throne
        // hall). The line is the building's lowest ceiling, not the ceiling over the player, who on a
        // stair stands in the well's tall air (Sweet Dreams Inn).
        internal static void CutWells(Dictionary<(int,int),int> caps,SpatialStamp seed)
        {
            int line=seed.Cap;
            foreach (int cap in caps.Values) if (cap>seed.Floor+EnclosureConstants.CapClearance) line=Math.Min(line,cap);
            foreach (var tile in new List<(int,int)>(caps.Keys)) if (caps[tile]>line) caps[tile]=line-3;
        }

        // A tile the committed policy owns is never a reason to drop it: its replacement publishes
        // atomically when built. Clearing first showed the whole roof for the frames a replacement
        // took to build (Luna's rooms, 2026-12-19).
        internal bool ShouldDiscardSnapshot(SpatialStamp actualRoom,bool ownedColumn=false) =>
            actualRoom.Known && actualRoom.VolumeId!=0 && _policyRoom.VolumeId!=0
                && actualRoom.VolumeId!=_policyRoom.VolumeId
                && !ownedColumn;

        internal static int TransitionCutoff(int committedCutoff,SpatialStamp actual,ulong committedVolume,double visualFeet,bool ownedColumn=false)
        {
            if(committedCutoff==EnclosureConstants.Sky || visualFeet<committedCutoff) return EnclosureConstants.Below;
            if(actual.Known && actual.Cap==EnclosureConstants.Sky && actual.Floor>=committedCutoff)
                return EnclosureConstants.Sky; // arriving on an open rooftop
            if(actual.Known && (actual.VolumeId==committedVolume || ownedColumn) && actual.Cap>committedCutoff)
                return actual.Cap;
            // Even if the next air is still uncertain, a stale lower cutoff must not
            // hide the supporting floor or a same-height wall beneath the drawn feet.
            return Math.Min(EnclosureConstants.Sky,(int)Math.Floor(visualFeet)+1);
        }

        private void UpdateTransitionCutoff(double visualFeet)
        {
            var player=_world?.Player;
            bool owned=player!=null && _caps.ContainsKey((player.X,player.Y));
            int next=TransitionCutoff(_policyCutoff,PlayerRoom,_policyRoom.VolumeId,visualFeet,owned);
            if(Math.Max(_policyCutoff,next)!=Math.Max(_policyCutoff,_transitionCutoff))
            { Revision++;WeatherRevision++; }
            _transitionCutoff=next;
        }

        private void Advance(int milliseconds)
        {
            long start=Stopwatch.GetTimestamp(),budget=Stopwatch.Frequency*milliseconds/1000;
            for(int steps=1;;steps++)
            {
                if(!_pending.MoveNext())
                {
                    _pending.Dispose();_pending=null;CompletedBuilds++;
                    if(_cacheTopology!=_world.Enclosures.TopologyVersion || Changed(_pendingInputs))
                    { StaleBuildsDiscarded++; return; }
                    var snapshot=new PolicySnapshot(_nextCaps,_nextRoofRemovals,_nextRoofKept,
                        _nextWeatherCells,_nextPolicyRoom,_pendingInputs);
                    var key=_pendingKey with { Centre=_pendingInputs.Centre };
                    _policyOrder.Enqueue((key,snapshot));
                    _policies[key]=snapshot;
                    if (_policyOrder.Count>64)
                    {
                        var oldest=_policyOrder.Dequeue();
                        if (ReferenceEquals(_policies.GetValueOrDefault(oldest.Key),oldest.Value)) _policies.Remove(oldest.Key);
                    }
                    // Even a foreground build can finish after the next logical step.
                    // Store it for later, never publish it under a different origin key.
                    if (CanPublish(_pendingKey,CurrentKey()) && Centred(_pendingInputs)) Publish(_pendingKey,snapshot);
                    else if(!_background) StaleBuildsDiscarded++;
                    return;
                }
                if((steps&15)==0 && Stopwatch.GetTimestamp()-start>=budget) break;
            }
#if PERF_BENCH
            PerfProbe.Count("occlusion.budgetYields");
#endif
        }

        internal static bool CanPublish(PolicyKey completed,PolicyKey current) => completed==current;

        private void Publish(PolicyKey key,PolicySnapshot snapshot)
        {
            if(!ReferenceEquals(_publishedSnapshot,snapshot))
            {
                CommitPolicy(snapshot.Caps,snapshot.Removals,snapshot.Kept,snapshot.Weather,snapshot.Room);
                _publishedSnapshot=snapshot;
            }
            _committedKey=key;
        }

        // Rendering/light receivers depend only on caps and visible architecture.
        // Weather's fine shelter spans can change independently as the floor seed moves.
        internal void CommitPolicy(Dictionary<(int,int),int> caps,
            HashSet<(int x,int y,int z,int graphic)> removals,
            HashSet<(int x,int y,int z,int graphic)> kept,
            Dictionary<(int,int,int,int),uint[]> weather,SpatialStamp policyRoom=default)
        {
            _policyRoom=caps.Count!=0?policyRoom:default;
            _policyCutoff=EnclosureConstants.Sky;
            foreach(int cap in caps.Values) _policyCutoff=Math.Min(_policyCutoff,cap);
            bool changed=!_roofRemovals.SetEquals(removals) || !_roofKept.SetEquals(kept) || caps.Count!=_caps.Count;
            foreach(var entry in caps)
                if (!_caps.TryGetValue(entry.Key,out int cap) || cap!=entry.Value) { changed=true; break; }
            bool weatherChanged=changed || !SameWeather(_weatherCells,weather);
#if PERF_BENCH
            if(changed) TracePolicyChanges(caps,removals,kept,"commit");
#endif
            _roofRemovals=removals; _roofKept=kept; _weatherCells=weather;
            if(changed)
            {
                _caps.Clear(); foreach(var entry in caps) _caps.Add(entry.Key,entry.Value);
                RebuildGrid();
                Revision++;
            }
            if(weatherChanged) WeatherRevision++;
        }

        internal void ClearPolicy()
        {
            bool changed=_caps.Count!=0 || _roofRemovals.Count!=0 || _roofKept.Count!=0;
#if PERF_BENCH
            if(changed && TracePolicyDiff) TracePolicyChanges(new(),new(),new(),"clear");
#endif
            if(changed) Revision++;
            if(changed || _weatherCells.Count!=0) WeatherRevision++;
            _caps.Clear(); _roofRemovals=new(); _roofKept=new(); _gridW=_gridH=0;
            _weatherCells=new(); _policyRoom=default;_committedKey=null;_publishedSnapshot=null;
            _policyCutoff=EnclosureConstants.Sky;_transitionCutoff=EnclosureConstants.Below;
        }

#if PERF_BENCH
        private void TracePolicyChanges(Dictionary<(int,int),int> caps,
            HashSet<(int x,int y,int z,int graphic)> removals,
            HashSet<(int x,int y,int z,int graphic)> kept,string reason)
        {
            if(!TracePolicyDiff || _policyDiffLogs++>=64) return;
            var text=new System.Text.StringBuilder();
            int details=0,total=0;
            void Detail(string value) { total++; if(details++<32) text.Append(' ').Append(value); }
            foreach(var entry in _caps)
                if(!caps.TryGetValue(entry.Key,out int cap)) Detail($"cap{entry.Key}:{entry.Value}->none");
                else if(cap!=entry.Value) Detail($"cap{entry.Key}:{entry.Value}->{cap}");
            foreach(var entry in caps)
                if(!_caps.ContainsKey(entry.Key)) Detail($"cap{entry.Key}:none->{entry.Value}");
            foreach(var key in _roofRemovals) if(!removals.Contains(key)) Detail($"remove-{key}");
            foreach(var key in removals) if(!_roofRemovals.Contains(key)) Detail($"remove+{key}");
            foreach(var key in _roofKept) if(!kept.Contains(key)) Detail($"kept-{key}");
            foreach(var key in kept) if(!_roofKept.Contains(key)) Detail($"kept+{key}");
            var player=_world?.Player;
            Console.WriteLine($"peel-diff {reason} rev={Revision} player={player?.X},{player?.Y},{player?.Z} origin={_x},{_y},{_z} room={PlayerRoom.Type}:{PlayerRoom.VolumeId} caps={_caps.Count}->{caps.Count} remove={_roofRemovals.Count}->{removals.Count} kept={_roofKept.Count}->{kept.Count} changes={total}{text}");
        }
#endif

        private static bool SameWeather(Dictionary<(int,int,int,int), uint[]> a, Dictionary<(int,int,int,int), uint[]> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var entry in a)
            {
                if (!b.TryGetValue(entry.Key, out var rows)) return false;
                for (int y = 0; y < 22; y++) if (entry.Value[y] != rows[y]) return false;
            }
            return true;
        }

        internal static bool SharesRoomCeiling(Func<int,int,EnclosureColumn> read,
            Func<EnclosureColumn,int,int,int,SpatialStamp> locate, Dictionary<(int,int),int> caps, SpatialStamp seed)
        {
            foreach (var tile in caps.Keys)
            {
                var column=read(tile.Item1,tile.Item2);
                if (column==null || column.Slabs.Length==0) continue;
                foreach (var side in CardinalNeighbours)
                {
                    var next=read(tile.Item1+side.x,tile.Item2+side.y);
                    if (next==null) continue;
                    bool joins=false;
                    foreach (var a in column.Slabs) foreach (var b in next.Slabs)
                        if (a.Top>seed.Floor && b.Top>seed.Floor && Math.Abs(a.Z-b.Z)<=8 && Math.Abs(a.Top-b.Top)<=8) joins=true;
                    if (!joins) continue;
                    foreach (var (region,air) in Airs(next))
                    {
                        if (air.Floor>=seed.Cap || air.Cap<=seed.Floor) continue;
                        var room=locate(next,region.X0-11,region.Y0-11,air.Floor);
                        if (Indoor(room) && room.VolumeId!=0 && room.VolumeId!=seed.VolumeId && !room.OnRoofTop
                            && room.Cap!=EnclosureConstants.Sky
                            && Math.Min(room.Cap,seed.Cap)-Math.Max(room.Floor,seed.Floor)>=EnclosureConstants.RoomClearance) return true;
                    }
                }
            }
            return false;
        }

        // A verge has no interior footprint: every tile borders its edge. A broad
        // covered hall/arcade can share a roof with an enclosed side room without
        // becoming that room's outside eave. This is independent of the build seed.
        internal static bool IsRoofVerge(Dictionary<(int,int),int> caps)
        {
            foreach (var tile in caps.Keys)
                if (Array.TrueForAll(RoofNeighbours,side => caps.ContainsKey((tile.Item1+side.x,tile.Item2+side.y)))) return false;
            return true;
        }

        // Shelter evidence for the classic fallback: the air at the tile's centre, unless open sky
        // lies within a body's reach of it. The centre can fall on a one-cell sliver under a
        // ceiling's edge while the player stands in the open beside it (the sewer at 1494,1635).
        internal static SpatialStamp LocalShelter(EnclosureColumn column,int z)
        {
            var centre=EnclosureQueries.Locate(column,0,0,z);
            if (!centre.Known) return centre;
            int r=Uohd.World.Shapes.BodyRadius;
            foreach (var (dx,dy) in new[] { (-r,0),(r,0),(0,-r),(0,r) })
            {
                var region=column.At(11+dx,11+dy);
                if (region==null) continue;
                foreach (var air in region.Air)
                    if (z>=air.Floor && z<air.Cap && air.Cap==EnclosureConstants.Sky) return default;
            }
            return centre;
        }

        // An outer doorway's threshold at (X, Y) for feet at Z: the first piece over the head is a
        // wall (the lintel), and open sky lies beside the tile at the feet.
        private bool Threshold(int x,int y,int z)
        {
            int over=int.MaxValue; PieceClass overClass=PieceClass.None;
            foreach (var (obj,shape) in Pieces(x,y))
            {
                if (obj.Z<=z+8 || obj.Z>over || shape==null || shape.Class is PieceClass.None or PieceClass.Fire or PieceClass.Light) continue;
                // A wall at the lowest height overhead is a lintel, whatever floor it carries.
                bool wall=shape.Class is PieceClass.Wall or PieceClass.Opening or PieceClass.LowWall;
                if (obj.Z==over && !wall) continue;
                over=obj.Z; overClass=shape.Class;
            }
            if (overClass is not (PieceClass.Wall or PieceClass.Opening or PieceClass.LowWall)) return false;
            foreach (var (dx,dy) in CardinalNeighbours)
            {
                // Sky over walkable air at the feet' height: not the open top of a wall beside them.
                var region=ReadColumn(x+dx,y+dy)?.At(11,11);
                if (region==null) continue;
                foreach (var air in region.Air)
                    if (air.Supported && Math.Abs(air.Floor-z)<=8 && air.Cap==EnclosureConstants.Sky)
                        return true;
            }
            return false;
        }

        // The logical tile and Z are the only player samples. In particular neither
        // animation Offset nor fine walking offsets participate in architectural membership.
        private SpatialStamp LocatePlayerTile(int x, int y, int z)
        {
            var column=ReadColumn(x,y);
            _localPlayerRoom=LocalShelter(column,z);
            var local = _world.Enclosures.Locate(column, 0, 0, z);
            if (!_world.Enclosures.TopologyAvailable) return local;
            return LocateTopology(_world.Enclosures.Store.AuthoritativeAt(_world.MapIndex,x,y), x,y,z,local);
        }

        internal static SpatialStamp LocateTopology(IEnumerable<RoomTable> tables, int x, int y, int z, SpatialStamp fallback)
        {
            // Open sky over the player's own feet is outside, whatever room's box reaches into the
            // tile: a baked box overlaps a tile anywhere in it, and an eave or a stilt house's deck
            // beside the player covered the tile's edge (Papua: the whole house peeled from the street).
            if (fallback.Known && fallback.Cap==EnclosureConstants.Sky && !fallback.OnRoofTop) return fallback;
            var candidates=new List<RoomTable>(tables);
            RoomTable owner=null;
            RoomRecord member=null;
            for (int tolerance=0;tolerance<=8 && member==null;tolerance+=8)
            foreach (var table in candidates) foreach (var room in table.Rooms)
            {
                if (room.Boundary || room.Type==VolumeType.Outdoor) continue;
                foreach (var box in room.Boxes)
                    if (box.X0<(x+1)*22 && box.X1>x*22 && box.Y0<(y+1)*22 && box.Y1>y*22
                        && z+tolerance>=box.Floor && z<box.Cap)
                    {
                        // A genuine shared boundary needs the exact local query. Never choose
                        // arbitrarily between two buildings just because archive order changed.
                        if (member!=null && (!ReferenceEquals(owner,table) || member.Volume!=room.Volume || member.Wing!=room.Wing))
                            return fallback;
                        owner=table; member=room;
                        break;
                    }
            }
            if (member==null) return fallback;
            int floor=EnclosureConstants.Sky, cap=EnclosureConstants.Sky;
            foreach (var box in member.Boxes)
                if (box.X0<(x+1)*22 && box.X1>x*22 && box.Y0<(y+1)*22 && box.Y1>y*22
                    && z+8>=box.Floor && z<box.Cap)
                { floor=Math.Min(floor,box.Floor); cap=Math.Min(cap,box.Cap); }
            return new SpatialStamp { Known=true,Type=member.Type,Floor=floor,Cap=cap,
                VolumeId=Volume(owner,member),
                WingId=Wing(owner,member) };
        }

        internal static (int X,int Y,int Radius) OwnershipDomain(IEnumerable<RoomTable> tables,
            SpatialStamp member,int fallbackX,int fallbackY,int fallbackRadius)
        {
            var fallback=(fallbackX,fallbackY,fallbackRadius);
            if (!member.Known || member.VolumeId==0 || member.Type==VolumeType.Outdoor) return fallback;
            foreach (var table in tables) foreach (var room in table.Rooms)
            {
                if (Volume(table,room)!=member.VolumeId
                    || Wing(table,room)!=member.WingId) continue;
                int x0=int.MaxValue,y0=int.MaxValue,x1=int.MinValue,y1=int.MinValue;
                void Include(RoomBox b)
                {
                    x0=Math.Min(x0,b.X0/22); y0=Math.Min(y0,b.Y0/22);
                    x1=Math.Max(x1,(b.X1-1)/22); y1=Math.Max(y1,(b.Y1-1)/22);
                }
                foreach (var sibling in table.Rooms) foreach (var box in sibling.Boxes) Include(box);
                if ((long)(x1-x0+1)*(y1-y0+1)>16384)
                {
                    x0=y0=int.MaxValue; x1=y1=int.MinValue;
                    foreach (var box in room.Boxes) Include(box);
                }
                if (x0>x1 || (long)(x1-x0+1)*(y1-y0+1)>16384) return fallback;
                return ((x0+x1)/2,(y0+y1)/2,Math.Max(24,(Math.Max(x1-x0+1,y1-y0+1)+1)/2+2));
            }
            return fallback;
        }

        // Air can end at a window lintel or a wall course. Only a horizontal floor/roof
        // above that air establishes the storey line used to remove upper walls.
        // Cache by immutable topology box; ResetPolicies clears it on map or topology changes,
        // and a structure change sweeps a box again only if the chunks under it changed, so
        // steady-state policy checks never sweep map columns.
        private bool HasHorizontalCap(RoomBox box)
        {
            int structure=GameObject.StructureRevision;
            int x0=box.X0/22,y0=box.Y0/22,x1=(box.X1-1)/22,y1=(box.Y1-1)/22;
            if (_storeyCaps.TryGetValue(box,out var known))
            {
                if (known.Structure==structure) return known.Value;
                ulong now=_world.Map.StructureArea(x0-1,y0-1,x1+1,y1+1);
                if (known.Area==now) { _storeyCaps[box]=(known.Value,structure,now); return known.Value; }
            }
            bool supported=HorizontalCapUnder(box,x0,y0,x1,y1);
            _storeyCaps[box]=(supported,structure,_world.Map.StructureArea(x0-1,y0-1,x1+1,y1+1));
            return supported;
        }

        private bool HorizontalCapUnder(RoomBox box,int x0,int y0,int x1,int y1)
        {
            if (x0>x1 || (long)(x1-x0+1)*(y1-y0+1)>16384) return false;
            // Include offset floor/roof items whose origin is in an adjacent tile,
            // just as LocalEnclosureGeometry does when reconstructing this air.
            for (int y=Math.Max(0,y0-1);y<=y1+1;y++)
                for (int x=Math.Max(0,x0-1);x<=x1+1;x++)
                    foreach (var (obj,shape) in Pieces(x,y))
                    {
                        if (obj.Z!=box.Cap) continue;
                        int sx=obj is Item placed?placed.SubX:0,sy=obj is Item placedY?placedY.SubY:0;
                        if (HorizontalCapOverlaps(box,x,y,obj.Z,shape,sx,sy))
                            return true;
                    }
            return false;
        }

        internal static bool HorizontalCapOverlaps(RoomBox box,int x,int y,int z,StructuralShape shape,int subX=0,int subY=0)
        {
            if (z!=box.Cap || shape?.Class is not (PieceClass.Floor or PieceClass.Roof)) return false;
            int left=Math.Max(0,box.X0-x*22-subX),right=Math.Min(22,box.X1-x*22-subX);
            int top=Math.Max(0,box.Y0-y*22-subY),bottom=Math.Min(22,box.Y1-y*22-subY);
            if (left>=right || top>=bottom) return false;
            if (shape.Footprint==null) return true;
            uint bits=((1u<<(right-left))-1)<<left;
            for (int row=top;row<bottom;row++) if ((shape.Footprint[row]&bits)!=0) return true;
            return false;
        }

        // StoreyWings for the storey at Z, remembered per table: Luna's upper floor is 33 wings of
        // some 1,500 boxes, and merging them on every step cost milliseconds.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RoomTable,Dictionary<(ulong,ulong,int),List<RoomRecord>>> _storeyWings=new();
        private static List<RoomRecord> StoreyWingsAt(RoomTable table,SpatialStamp member,int z)
        {
            var known=_storeyWings.GetValue(table,_=>new());
            lock (known)
            {
                if (known.TryGetValue((member.VolumeId,member.WingId,z),out var wings)) return wings;
                if (known.Count>4096) known.Clear();
                return known[(member.VolumeId,member.WingId,z)]=StoreyWings(table,member,box=>z+8>=box.Floor && z<box.Cap);
            }
        }

        internal static SpatialStamp CanonicalStorey(IEnumerable<RoomTable> tables, SpatialStamp member, int z,
            Func<RoomBox,bool> hasHorizontalCap=null)
        {
            if (!member.Known || member.VolumeId==0) return member;
            foreach (var table in tables) foreach (var room in table.Rooms)
            {
                if (Volume(table,room)!=member.VolumeId
                    || Wing(table,room)!=member.WingId) continue;
                int floor=member.Floor,cap=EnclosureConstants.Sky,distance=int.MaxValue;
                // A volume cut into wings at chunk borders is one room on its storey (StoreyWings):
                // its storey line is the whole room's, or one chunk of Luna's upper floor cut at
                // -10 and the next at -4, leaving a slab standing over the first.
                var wings=StoreyWingsAt(table,member,z);
                // An atrium may connect several floors in one volume. Select the support
                // plane nearest logical Z, not the lowest floor anywhere in that volume.
                foreach (var box in room.Boxes)
                    if (z+8>=box.Floor && z<box.Cap)
                    {
                        int d=Math.Abs(box.Floor-z);
                        if (d<distance || d==distance && box.Floor<floor) { floor=box.Floor; distance=d; }
                    }
                // A ceiling lower than a body over the storey's floor is not that storey's: the
                // underside of a stilt house's deck beside its eaves (Papua), which as the storey line
                // cut the whole house away.
                foreach (var wing in wings) foreach (var box in wing.Boxes)
                    if (z+8>=box.Floor && z<box.Cap && (ReferenceEquals(wing,room) || Math.Abs(box.Floor-floor)<=8)
                        && box.Cap-Math.Max(floor,box.Floor)>=EnclosureConstants.RoomClearance)
                        if (box.Cap<cap && hasHorizontalCap?.Invoke(box)!=false) cap=box.Cap;
                if (cap!=EnclosureConstants.Sky) { member.Floor=floor; member.Cap=cap; }
                return member;
            }
            return member;
        }

        // Walk a storey's fine-cell regions from (X, Y) over supported floor with headroom, never
        // through a wall, window or a closed door READ holds, over the tiles ALLOWED admits and within RADIUS.
        // KEEP receives the tiles walked plus the barriers bounding the walk, and small drops: a
        // stairwell goes with the storey. A larger drop is left out: a balustrade's far side (Castle
        // Britain's gallery over the throne hall) is not the storey's.
        // A barrier just past the tiles ALLOWED admits is kept too, but never walked through: a
        // basement's outer wall under no ceiling of its own (the Sea Dog's) bounds it all the same.
        internal static IEnumerable<bool> WalkStoreySteps(int x,int y,int sx,int sy,int floor,
            Func<int,int,EnclosureColumn> read,Func<int,int,bool> allowed,HashSet<(int,int)> keep,int radius=int.MaxValue,StoreyDrops drops=null,
            Action<int,int,CellRegion,int> visit=null)
        {
            if (!allowed(x,y)) yield break;
            keep.Add((x,y));
            var seen=new HashSet<CellRegion>();
            drops??=new StoreyDrops(floor,read);
            var queue=new Queue<(int tx,int ty,CellRegion region,int floor,bool edge)>();
            void Offer(int tx,int ty,CellRegion region,int from)
            {
                if (region!=null && seen.Add(region)) queue.Enqueue((tx,ty,region,from,!allowed(tx,ty)));
            }
            var column0=read(x,y);
            var start=column0?.At(Math.Clamp(sx+11,0,21),Math.Clamp(sy+11,0,21));
            if (start!=null && StoreyWalk(start,floor,floor)!=int.MinValue)
                Offer(x,y,start,floor);
            else if (column0!=null)
                // Standing in a doorway or against a post: leave from any walkable region of the tile.
                foreach (var region in column0.Regions)
                    if (StoreyWalk(region,floor,floor)!=int.MinValue) Offer(x,y,region,floor);
            while (queue.Count>0)
            {
                yield return true;
                var n=queue.Dequeue();
                var region=n.region;
                int walk=StoreyWalk(region,n.floor,floor);
                if (walk==int.MinValue)
                {
                    var drop=Drop(region,floor);
                    if (drop==null) keep.Add((n.tx,n.ty));
                    else if (!n.edge && drop.Cap!=EnclosureConstants.Sky)
                        foreach (var step in drops.Measure((n.tx,n.ty),keep)) yield return step;
                    continue;
                }
                if (n.edge) continue;
                keep.Add((n.tx,n.ty));
                visit?.Invoke(n.tx,n.ty,region,walk);
                // Preserve the order around the perimeter, jumping over repeated contacts
                // with the same pair of neighbouring rectangles.
                CellRegion Next(int cx,int cy)
                {
                    int tx=n.tx,ty=n.ty;
                    if (cx<0) { tx--; cx+=22; } else if (cx>=22) { tx++; cx-=22; }
                    if (cy<0) { ty--; cy+=22; } else if (cy>=22) { ty++; cy-=22; }
                    if (tx<0 || ty<0 || Math.Abs(tx-x)>radius || Math.Abs(ty-y)>radius) return null;
                    var next=read(tx,ty)?.At(cx,cy);
                    Offer(tx,ty,next,walk);
                    return next;
                }
                for (int cx=region.X0;cx<region.X1;)
                    cx=Math.Min(Next(cx,region.Y0-1)?.X1 ?? cx+1,Next(cx,region.Y1)?.X1 ?? cx+1);
                for (int cy=region.Y0;cy<region.Y1;)
                    cy=Math.Min(Next(region.X0-1,cy)?.Y1 ?? cy+1,Next(region.X1,cy)?.Y1 ?? cy+1);
            }
        }

        // The walk and the ceiling share whole openings, including portions outside either
        // search. A hall fits a BroadDrop square somewhere, even at the far end of a narrow run.
        internal sealed class StoreyDrops(int floor,Func<int,int,EnclosureColumn> read)
        {
            private readonly Dictionary<(int,int),Opening> _at=new();
            private sealed record Opening(HashSet<(int X,int Y)> Tiles,bool Hall);
            internal bool Hall(int x,int y) => _at.GetValueOrDefault((x,y))?.Hall==true;

            internal IEnumerable<bool> Measure((int X,int Y) tile,HashSet<(int,int)> keep=null)
            {
                if (!_at.TryGetValue(tile,out var opening))
                {
                    if (!Open(tile.X,tile.Y)) yield break;
                    var tiles=new HashSet<(int X,int Y)>{tile};
                    var queue=new Queue<(int X,int Y)>(tiles);
                    while (queue.TryDequeue(out var at))
                        foreach (var (dx,dy) in CardinalNeighbours)
                        {
                            yield return true;
                            var next=(X:at.X+dx,Y:at.Y+dy);
                            if (tiles.Contains(next) || !Open(next.X,next.Y)) continue;
                            tiles.Add(next); queue.Enqueue(next);
                        }
                    opening=new Opening(tiles,tiles.Any(Broad));
                    foreach (var at in tiles) _at.Add(at,opening);

                    bool Broad((int X,int Y) at)
                    {
                        for (int y=0;y<BroadDrop;y++) for (int x=0;x<BroadDrop;x++)
                            if (!tiles.Contains((at.X+x,at.Y+y))) return false;
                        return true;
                    }
                }
                if (!opening.Hall) keep?.UnionWith(opening.Tiles);
            }

            // A wall on the edge can leave the tile open. Check the air at its centre,
            // but never join across a strip of the storey's floor elsewhere on the tile.
            private bool Open(int x,int y) => x>=0 && y>=0 && read(x,y) is { } column
                && column.At(11,11) is { } centre && Drop(centre,floor) is { Cap: not EnclosureConstants.Sky }
                && !Array.Exists(column.Regions,r=>Array.Exists(r.Air,a=>Math.Abs(a.Floor-floor)<=StoreyStep && a.Cap>floor));
        }

        // The floor holding most of a room's area: over all its storeys, the ground floor of a hall whose
        // stairs climb under the roof past the upper floor; around Z (boxes Z stands in or a step
        // below), Castle Britain's throne hall stands on z50, though a pillar's top is level with the
        // gallery at z72. Null when there is none.
        internal static int? MainFloor(IEnumerable<RoomTable> tables,ulong volume,int? z=null)
        {
            var area=new Dictionary<int,long>();
            foreach (var table in tables) foreach (var record in table.Rooms)
                if (Volume(table,record)==volume)
                    foreach (var box in record.Boxes)
                        if (z==null || z+8>=box.Floor && z<box.Cap)
                            area[box.Floor]=area.GetValueOrDefault(box.Floor)+(long)(box.X1-box.X0)*(box.Y1-box.Y0);
            return area.Count==0 ? null : area.MaxBy(p=>p.Value).Key;
        }

        // Keep the current seed within a step of a deck. Farther up, use the highest floor
        // below with ground or a slab in this volume. A landing of stair blocks has neither.
        internal static (int X,int Y,int Z,ulong Wing)? LowerDeck(IEnumerable<RoomTable> tables,ulong volume,int x,int y,int z,
            Func<int,int,EnclosureColumn> read)
        {
            (int X,int Y,int Z,ulong Wing)? best=null;
            int distance=int.MaxValue;
            foreach (var table in tables) foreach (var room in table.Rooms)
            {
                if (room.Boundary || Volume(table,room)!=volume) continue;
                foreach (var box in room.Boxes)
                {
                    int floor=box.Floor;
                    if (floor>Uohd.World.Shapes.FloorReach(z) || box.Cap<=z || floor<best?.Z) continue;
                    int tx=Math.Clamp(x,box.X0/22,(box.X1-1)/22),ty=Math.Clamp(y,box.Y0/22,(box.Y1-1)/22);
                    int d=Math.Abs(x-tx)+Math.Abs(y-ty);
                    if (floor==best?.Z && d>=distance) continue;
                    var column=read(tx,ty);
                    if (column==null || column.Land?.HeightAt(11.5,11.5)!=floor && !Array.Exists(column.Slabs,s=>s.Top==floor)) continue;
                    if (z-floor<=StoreyStep) return null;
                    best=(tx,ty,floor,Wing(table,room));
                    distance=d;
                }
            }
            return best;
        }

        // A room built on a ceiling has most of its floor near it, not a storey or more below.
        internal static bool StandsOnCeiling(IEnumerable<RoomTable> tables,ulong volume,int ceiling) =>
            !(MainFloor(tables,volume)<ceiling-StoreyStep);

        internal static bool MainFloorOnStorey(IEnumerable<RoomTable> tables,ulong volume,int z) =>
            MainFloor(tables,volume,z) is int floor && Math.Abs(floor-z)<=StoreyStep;

        // The side of the square that fits in a hall below a gallery, and in no stairwell or light well.
        internal const int BroadDrop=5;
        // How far a walked floor may sit from the storey's floor and still be that storey (a stair's top steps).
        internal const int StoreyStep=12;
        // The deepest balcony carried past a building's walls on its storey line, in tiles.
        internal const int BalconyTiles=3;

        // A chunk-cut volume's wings join wherever the baked links did, and those links may run
        // where no one walks (a sealed room joined Castle Britain's open storey). Keep only the
        // tiles a walk of the storey from the player reaches, and what bounds it.
        internal static IEnumerable<bool> KeepReachableSteps(Dictionary<(int,int),int> caps,int x,int y,int sx,int sy,
            int floor,Func<int,int,EnclosureColumn> read,
            Dictionary<(int,int,int,int),uint[]> weather=null,int radius=int.MaxValue,StoreyDrops drops=null)
        {
            if (!caps.ContainsKey((x,y))) yield break;
            var keep=new HashSet<(int,int)>();
            foreach (var step in WalkStoreySteps(x,y,sx,sy,floor,read,(tx,ty)=>caps.ContainsKey((tx,ty)),keep,radius,drops))
                yield return step;
            var drop=new List<(int,int)>();
            foreach (var tile in caps.Keys) if (!keep.Contains(tile)) drop.Add(tile);
            foreach (var tile in drop) caps.Remove(tile);
            if (weather!=null && drop.Count!=0)
            {
                var gone=new List<(int,int,int,int)>();
                foreach (var key in weather.Keys) if (!keep.Contains((key.Item1,key.Item2))) gone.Add(key);
                foreach (var key in gone) weather.Remove(key);
            }
        }

        // The floor a body walks on in REGION, stepping from FROM and staying on the storey whose
        // floor is STOREY; MinValue when nobody walks there (a wall, a closed door, a window's
        // hole, a drop).
        internal static int StoreyWalk(CellRegion region,int from,int storey)
        {
            foreach (var air in region.Air)
                if (air.Supported && Math.Abs(air.Floor-from)<=8 && Math.Abs(air.Floor-storey)<=12
                    && air.Cap>=air.Floor+EnclosureConstants.RoomClearance) return air.Floor;
            return int.MinValue;
        }

        // A drop runs from below the storey past it, measured from the floor, not a nearby tread.
        private static AirSpan Drop(CellRegion region,int floor) =>
            Array.Find(region.Air,air => air.Floor<floor-8 && air.Cap>floor+8);

        internal static bool AddTopologyRoom(IEnumerable<RoomTable> tables,SpatialStamp seed,int z,
            Dictionary<(int,int),int> caps,Dictionary<(int,int,int,int),uint[]> weather,Action chunkCut=null,int floorReach=int.MaxValue,(int X,int Y,int Radius)? near=null)
        {
            if (!seed.Known
                || seed.Type==VolumeType.Outdoor) return false;
            bool found=false;
            // A porch is the covered air a body stands in: not a crawl space under a deck that shares
            // its volume (a stilt house's underside, joined to the strip under its eaves).
            bool Storey(RoomBox box) => z+8>=box.Floor && z<box.Cap && Math.Abs(box.Floor-z)<=floorReach
                && Math.Min(seed.Cap,box.Cap)-Math.Max(seed.Floor,box.Floor)>=EnclosureConstants.LinkOverlap
                && (!Porch(seed.Type) || box.Cap-Math.Max(seed.Floor,box.Floor)>=EnclosureConstants.RoomClearance);
            foreach (var table in tables)
                foreach (var room in StoreyWings(table,seed,Storey,chunkCut))
                {
                    int x0=int.MaxValue,y0=int.MaxValue,x1=int.MinValue,y1=int.MinValue;
                    foreach (var box in room.Boxes)
                    {
                        if (!Storey(box)) continue;
                        x0=Math.Min(x0,box.X0/22); y0=Math.Min(y0,box.Y0/22);
                        x1=Math.Max(x1,(box.X1-1)/22); y1=Math.Max(y1,(box.Y1-1)/22);
                    }
                    if (x0>x1) continue;
                    // An oversized room (a cave) lifts around NEAR only; without it, a malformed
                    // record is rejected whole.
                    if ((long)(x1-x0+1)*(y1-y0+1)<=16384) (x0,y0,x1,y1)=(0,0,int.MaxValue,int.MaxValue);
                    else if (near is { } at) (x0,y0,x1,y1)=(at.X-at.Radius,at.Y-at.Radius,at.X+at.Radius,at.Y+at.Radius);
                    else return false;
                    foreach (var box in room.Boxes)
                    {
                        if (!Storey(box)) continue;
                        found=true;
                        // Lintel air retains its exact weather span, but cannot lower
                        // peeling below the verified horizontal storey ceiling.
                        int peelCap=Math.Max(seed.Cap,box.Cap);
                        for (int ty=Math.Max(Math.Max(0,y0),box.Y0/22);ty<=Math.Min(y1,(box.Y1-1)/22);ty++)
                            for (int tx=Math.Max(Math.Max(0,x0),box.X0/22);tx<=Math.Min(x1,(box.X1-1)/22);tx++)
                            {
                                caps[(tx,ty)]=caps.TryGetValue((tx,ty),out int previous)?Math.Min(previous,peelCap):peelCap;
                                var key=(tx,ty,box.Floor,box.Cap);
                                if (!weather.TryGetValue(key,out var shelter)) weather[key]=shelter=new uint[22];
                                int left=Math.Max(0,box.X0-tx*22), right=Math.Min(22,box.X1-tx*22);
                                uint bits=((1u<<(right-left))-1)<<left;
                                for (int cy=Math.Max(0,box.Y0-ty*22);cy<Math.Min(22,box.Y1-ty*22);cy++)
                                    shelter[cy]|=bits;
                            }
                    }
                }
            return found;
        }

        // A large volume (VolumeBuilder's "mega" canopy) is cut into wings at every chunk border.
        // That cut is storage, not architecture: a castle keep's open storey (Castle British,
        // 52 x 71 tiles) became a dozen wings, and peeling only the player's wing left the next
        // chunk's ceiling row standing. Wings of the seed's volume meeting the seed's along a chunk
        // border, on the seed's storey, are one room. Wings split by a pinch never meet on a chunk
        // border, so they stay apart, and an oversized merge falls back to the seed wing alone.
        internal static List<RoomRecord> StoreyWings(RoomTable table,SpatialStamp seed,Func<RoomBox,bool> storey,Action mergedWings=null)
        {
            var own=new List<RoomRecord>(); var others=new List<RoomRecord>();
            foreach (var room in table.Rooms)
            {
                if (room.Boundary || Volume(table,room)!=seed.VolumeId) continue;
                (Wing(table,room)==seed.WingId ? own : others).Add(room);
            }
            if (own.Count==0 || others.Count==0) return own;
            const int chunk=EnclosureConstants.ChunkSize*EnclosureConstants.Cells;
            static bool Overlaps(int a0,int a1,int b0,int b1) => Math.Min(a1,b1)>Math.Max(a0,b0);
            bool Across(RoomBox a,RoomBox b) =>
                Math.Min(a.Cap,b.Cap)-Math.Max(a.Floor,b.Floor)>=EnclosureConstants.LinkOverlap
                && ((a.X1==b.X0 || b.X1==a.X0) && (a.X1==b.X0 ? a.X1 : a.X0)%chunk==0 && Overlaps(a.Y0,a.Y1,b.Y0,b.Y1)
                    || (a.Y1==b.Y0 || b.Y1==a.Y0) && (a.Y1==b.Y0 ? a.Y1 : a.Y0)%chunk==0 && Overlaps(a.X0,a.X1,b.X0,b.X1));
            // Boxes of the other wings by the chunk border they lie on (each face's coordinate):
            // a cave of hundreds of wings rescanned them all for every wing it took in.
            var byX=new Dictionary<int,List<(int Wing,RoomBox Box)>>(); var byY=new Dictionary<int,List<(int Wing,RoomBox Box)>>();
            void Index(Dictionary<int,List<(int,RoomBox)>> at,int key,int wing,RoomBox box)
            { if (key%chunk==0) (at.TryGetValue(key,out var list) ? list : at[key]=new()).Add((wing,box)); }
            for (int w=0;w<others.Count;w++)
                foreach (var box in others[w].Boxes)
                {
                    if (!storey(box)) continue;
                    Index(byX,box.X0,w,box); Index(byX,box.X1,w,box); Index(byY,box.Y0,w,box); Index(byY,box.Y1,w,box);
                }
            var accepted=new Queue<RoomBox>();
            var merged=new List<RoomRecord>(own);
            var taken=new bool[others.Count];
            int x0=int.MaxValue,y0=int.MaxValue,x1=int.MinValue,y1=int.MinValue;
            void Accept(RoomBox box)
            {
                accepted.Enqueue(box);
                x0=Math.Min(x0,box.X0/22); y0=Math.Min(y0,box.Y0/22);
                x1=Math.Max(x1,(box.X1-1)/22); y1=Math.Max(y1,(box.Y1-1)/22);
            }
            foreach (var room in own) foreach (var box in room.Boxes) if (storey(box)) Accept(box);
            // An oversized merge falls back to the seed wing: stop as soon as it is one.
            bool TooLarge() => x0<=x1 && (long)(x1-x0+1)*(y1-y0+1)>16384;
            while (accepted.Count>0 && !TooLarge())
            {
                var a=accepted.Dequeue();
                foreach (var (index,key) in new[] { (byX,a.X0),(byX,a.X1),(byY,a.Y0),(byY,a.Y1) })
                {
                    if (!index.TryGetValue(key,out var candidates)) continue;
                    foreach (var (w,b) in candidates)
                    {
                        if (taken[w] || !Across(a,b)) continue;
                        taken[w]=true; merged.Add(others[w]);
                        foreach (var box in others[w].Boxes) if (storey(box)) Accept(box);
                    }
                }
            }
            if (x0>x1 || TooLarge()) return own;
            if (merged.Count>own.Count) mergedWings?.Invoke();
            return merged;
        }

        private EnclosureColumn ReadColumn(int x, int y) => ReadCached(_geometry, x, y, false);

        private EnclosureColumn ReadDoorless(int x,int y) => ReadCached(_doorless,x,y,false,doors:false);

        /// <summary>The enclosure column at a tile, from the same cache room peeling reads.</summary>
        internal EnclosureColumn Column(int x, int y) => ReadColumn(x, y);

        // A column is trusted while the chunks its fingerprint reads keep their structure stamps
        // (the global revision moved with every map block streaming in, which made every read
        // fingerprint its neighbourhood again). Hits avoid allocating delegates.
        private EnclosureColumn ReadCached(GeometryColumnCache cache, int x, int y, bool partitionsOnly, bool doors = true)
        {
            int stamp=ColumnStamp(x,y) ^ (doors ? 0 : int.MinValue); // partitions are read both ways
            return cache.Get(x,y,stamp,(peel:this,x,y,doors,partitionsOnly),
                static s=>s.peel.Fingerprint(s.x,s.y,s.doors),
                static s=>LocalEnclosureGeometry.Read(s.peel._world,s.x,s.y,partitionsOnly:s.partitionsOnly,doors:s.doors,owner:s.peel.Owner));
        }

        // Neighbouring gathers and the three column variants read the same placed objects.
        private sealed record Source(int Stamp)
        {
            public ColumnInput Input;
            public ulong? Doorless;
        }
        private readonly Dictionary<(int,int),Source> _owners=new();
        private Source SourceAt(int x,int y)
        {
            int stamp=ColumnStamp(x,y);
            if (_owners.TryGetValue((x,y),out var found) && found.Stamp==stamp) return found;
            if (_owners.Count>=GeometryColumnCache.Capacity) _owners.Clear();
            return _owners[(x,y)]=new Source(stamp);
        }
        private ColumnInput Owner(int x,int y) => SourceAt(x,y).Input ??= LocalEnclosureGeometry.ReadOwned(_world,x,y);

        private int ColumnStamp(int x, int y)
        {
            int reach = Math.Max(1, Uohd.World.Shapes.GeometryTileReach);
            ulong area = _world.Map.StructureArea(x - reach, y - reach, x + reach, y + reach);
            int stamp = unchecked((int)(area ^ (area >> 32)));
            return stamp == int.MinValue ? int.MinValue + 1 : stamp; // MinValue means "no revision"
        }

        // An unclassified map static can still form a rock shelter. Door leaves matter
        // only for live columns and partitions outside the storey walk.
        internal static bool PolicyGeometry(PieceClass? kind,bool mapStatic,bool doors=false) => kind==null ? mapStatic
            : kind==PieceClass.Door ? doors : kind is not (PieceClass.None or PieceClass.Light);

        private ulong Fingerprint(int x,int y,bool doors,bool ownerOnly=false)
        {
            var source=doors ? null : SourceAt(x,y);
            if (source?.Doorless is ulong cached) return cached;
            ulong hash = 14695981039346656037UL;
            void Add(int value) { hash = unchecked((hash ^ (uint)value) * 1099511628211UL); }
            var map = _world.Map;
            for (int dy=0;dy<=1;dy++) for (int dx=0;dx<=1;dx++)
                Add(map.GetTileZ(x+dx,y+dy));
            // Match the finite-owner search used by LocalEnclosureGeometry.
            int reach=Uohd.World.Shapes.GeometryTileReach;
            for (int dy=-reach;dy<=reach;dy++) for (int dx=-reach;dx<=reach;dx++)
                for (var obj = map.GetTile(x + dx, y + dy); obj != null; obj = obj.TNext)
                {
                    if (obj is Land or Mobile or GameEffect or Item { OnGround:false } or Item { IsMulti:true }) continue;
                    var kind=ShapeAdapter.Get(obj.Graphic)?.Class;
                    if (!PolicyGeometry(kind,obj is Static,doors && (!ownerOnly || dx==0 && dy==0))) continue;
                    Add(dx); Add(dy); Add(obj.Graphic); Add(obj.Z);
                    if (obj is Item item) { Add(item.SubX); Add(item.SubY); }
                }
            if (source!=null) source.Doorless=hash;
            return hash;
        }

        // Called for every visible object, often more than once per frame. Without a committed
        // policy, which is every frame unless room-aware peeling is on, it costs one inlined test.
        public bool ShouldPeel(GameObject obj) => _gridW != 0 && Peels(obj);

        private bool Peels(GameObject obj)
        {
            // The policy's dense column grid rejects untouched columns with a single array read.
            int i = GridIndex(obj.X, obj.Y);
            if (i < 0 || _gridKind[i] == 0 || !Enabled
                || obj is Land || obj is GameEffect || ReferenceEquals(obj,_world?.Player)) return false;
            if ((_gridKind[i] & GridObjects) != 0)
            {
                var key = ((int)obj.X, (int)obj.Y, (int)obj.Z, (int)obj.Graphic);
                // A gable's lowest short course can begin below the visual
                // transition cutoff. It belongs to its removed roof. Keep the
                // cutoff for ordinary roofs/floors during a storey transition.
                if(!OwnedObjectAtCutoff(obj.Z,_transitionCutoff,obj.Z<_transitionCutoff?ShapeAdapter.Get(obj.Graphic):null))return false;
                if (_roofKept.Contains(key)) return false;
                if (_roofRemovals.Contains(key)) return true;
            }
            if(obj.Z < _transitionCutoff)return false;
            return (_gridKind[i] & GridCap) != 0 && obj.Z >= Math.Max(_gridCap[i], _transitionCutoff);
        }

        internal static bool OwnedObjectAtCutoff(int z,int cutoff,StructuralShape shape) => z>=cutoff
            || shape?.Class==PieceClass.LowWall&&shape.Top<EnclosureConstants.RoomClearance;

        private const byte GridCap = 1, GridObjects = 2;
        private int _gridX, _gridY, _gridW, _gridH;
        private byte[] _gridKind = Array.Empty<byte>();
        private int[] _gridCap = Array.Empty<int>();

        private int GridIndex(int x, int y)
        {
            x -= _gridX; y -= _gridY;
            return (uint)x < (uint)_gridW && (uint)y < (uint)_gridH ? y * _gridW + x : -1;
        }

        private void RebuildGrid()
        {
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
            void Include(int x, int y) { x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); }
            foreach (var key in _caps.Keys) Include(key.Item1, key.Item2);
            foreach (var key in _roofRemovals) Include(key.x, key.y);
            foreach (var key in _roofKept) Include(key.x, key.y);
            if (x0 > x1) { _gridW = _gridH = 0; return; }
            _gridX = x0; _gridY = y0; _gridW = x1 - x0 + 1; _gridH = y1 - y0 + 1;
            int size = _gridW * _gridH;
            if (_gridKind.Length < size) { _gridKind = new byte[size]; _gridCap = new int[size]; }
            else Array.Clear(_gridKind, 0, size);
            foreach (var entry in _caps) { int i = GridIndex(entry.Key.Item1, entry.Key.Item2); _gridKind[i] |= GridCap; _gridCap[i] = entry.Value; }
            foreach (var key in _roofRemovals) _gridKind[GridIndex(key.x, key.y)] |= GridObjects;
            foreach (var key in _roofKept) _gridKind[GridIndex(key.x, key.y)] |= GridObjects;
        }

        internal static bool BlocksPartition(CellRegion region, int floor, int cap)
        {
            if (region == null) return false;
            // An arch's lintel is structural, but its passable opening connects rooms.
            return !Array.Exists(region.Intervals, span => span.Kind == IntervalKind.Opening && span.Passable
                    && span.Bottom <= floor + 8 && span.Top > floor + 8)
                && Array.Exists(region.Intervals, span => Stands(span) && span.Top >= floor + EnclosureConstants.RoomClearance && span.Bottom < cap);
        }

        private static bool Stands(ColumnInterval span) => span.Kind is IntervalKind.Solid or IntervalKind.LowWall
            || span.Kind == IntervalKind.Opening && !span.Passable;

        // An upper-storey wall standing on the peeled ceiling's edge or on a storey above it, e.g. above
        // a porch railing too low to be a partition itself, or a tower's corner battlement (Umbra).
        // Without the ceiling it would float.
        internal static bool RestsOnCeiling(CellRegion region, int cap) =>
            region != null && Array.Exists(region.Intervals, span => Stands(span) && span.Bottom >= cap - 3
                && (span.Kind == IntervalKind.LowWall || span.Top - span.Bottom >= EnclosureConstants.RoomClearance / 2)); // a floor slab is no wall

        internal static bool SameRoofMaterial(int a, int b) => WorldModels.RoofRegistration.SameRoofMaterial(a, b);

        // How far, in tiles, a roof runs on past the rooms under it: walls, an overhang and the tile the
        // last course is placed out.
        internal const int RoofOverhang = 4;

        // A roof piece where it is placed (a column's Roofs also hold its neighbours' reaching into it).
        internal readonly record struct RoofPiece(int X, int Y, int Z, int Top, int Graphic);

        // Follows the roofs of REACHED through the pieces that continue them, same material and height,
        // up to REACH tiles. Each piece records its distance and its source, the most north-western of
        // the nearest.
        private static IEnumerable<bool> FollowRoofSteps(Func<int, int, List<RoofPiece>> roofs, int floor, int reach,
            Dictionary<RoofPiece, (int Distance, int Source)> reached)
        {
            var pending = new Queue<RoofPiece>(reached.Keys);
            while (pending.Count > 0)
            {
                var from = pending.Dequeue();
                var (distance, source) = reached[from];
                if (distance >= reach) continue;
                foreach (var side in RoofNeighbours)
                {
                    yield return true;
                    foreach (var roof in roofs(from.X + side.x, from.Y + side.y))
                    {
                        if (roof.Top <= floor || Math.Abs(roof.Z - from.Z) > 8 || Math.Abs(roof.Top - from.Top) > 8
                            || !SameRoofMaterial(roof.Graphic, from.Graphic)) continue;
                        bool known = reached.TryGetValue(roof, out var before);
                        if (known && (before.Distance, before.Source).CompareTo((distance + 1, source)) <= 0) continue;
                        reached[roof] = (distance + 1, source);
                        if (!known) pending.Enqueue(roof);
                    }
                }
            }
        }

        internal static IEnumerable<bool> BuildRoofPolicySteps(Func<int, int, EnclosureColumn> read,
            Func<EnclosureColumn, int, int, int, SpatialStamp> locate, SpatialStamp seed,
            Dictionary<(int, int), int> caps, HashSet<(int, int)> rooms, Func<ulong, bool> ownVolume, Func<int, int, List<RoofPiece>> roofs,
            HashSet<(int x, int y, int z, int graphic)> removals,
            HashSet<(int x, int y, int z, int graphic)> kept,
            Action<int, int, int, int> trim = null, Func<int, int, bool> wallTile = null,
            Func<int, int, bool> walked = null)
        {
            // A room on the storey that is not of the building lifting.
            var foreignTiles = new Dictionary<(int,int), bool>();
            bool Foreign(int x, int y)
            {
                if (caps.ContainsKey((x,y))) return false;
                if (foreignTiles.TryGetValue((x,y), out bool known)) return known;
                var column = read(x,y);
                foreach (var (region, air) in Airs(column))
                    if (Math.Min(seed.Cap, air.Cap) > Math.Max(seed.Floor, air.Floor)
                        && locate(column, region.X0 - 11, region.Y0 - 11, air.Floor) is { Known: true } stamp
                        && stamp.VolumeId != 0 && Indoor(stamp) && !ownVolume(stamp.VolumeId)) return foreignTiles[(x,y)] = true;
                return foreignTiles[(x,y)] = false;
            }
            // A wall of the storey under CUT, or one standing on its ceiling.
            bool Bounds((int, int) at, int cut) => !Foreign(at.Item1, at.Item2) && read(at.Item1, at.Item2) is { } column
                && Array.Exists(column.Regions, region => BlocksPartition(region, seed.Floor, cut) || RestsOnCeiling(region, cut));
            // Solid wall columns have no capped air of their own. Inherit the current
            // storey cutoff from immediately adjacent reached air, but never from an
            // unrelated room on the other side. This removes stacked upper walls too.
            var boundaryCaps = new Dictionary<(int,int),int>();
            foreach (var entry in caps)
            {
                // A reached column holding a wall already carries its own cut: what stands beyond
                // that wall (the stair mass behind Castle Britain's throne hall) is another room's,
                // unless the storey walks on to it.
                bool ownWall = wallTile?.Invoke(entry.Key.Item1, entry.Key.Item2) == true;
                foreach (var side in RoofNeighbours)
                {
                    yield return true;
                    var tile = (entry.Key.Item1 + side.x, entry.Key.Item2 + side.y);
                    if (ownWall && walked?.Invoke(tile.Item1, tile.Item2) != true) continue;
                    if (caps.ContainsKey(tile) || boundaryCaps.TryGetValue(tile,out int inherited) && inherited<=entry.Value) continue;
                    // Walls are cut at the player's own storey even beside a taller stairwell or
                    // light well: an upper-storey wall must not stand alone above the cutoff line.
                    if (Bounds(tile, entry.Value)) boundaryCaps[tile] = Math.Min(entry.Value, Math.Max(seed.Cap, seed.Floor + EnclosureConstants.RoomClearance)); // wall cutoffs do not move the roof envelope
                }
            }
            // A corner where two cut walls meet, out of reach of the air diagonally (a thick
            // corner pier: Umbra's upper storey stood on its four corners alone).
            var corners = new Dictionary<(int,int),int>();
            foreach (var entry in boundaryCaps)
                foreach (var side in CardinalNeighbours)
                {
                    yield return true;
                    var tile = (entry.Key.Item1 + side.x, entry.Key.Item2 + side.y);
                    if (caps.ContainsKey(tile) || boundaryCaps.ContainsKey(tile) || corners.ContainsKey(tile)) continue;
                    // The other cut wall meets it across the corner: beside the tile in the other axis.
                    int other = int.MaxValue;
                    foreach (var turn in CardinalNeighbours)
                    {
                        var meets = (tile.Item1 + turn.x, tile.Item2 + turn.y);
                        if ((turn.x == 0) != (side.x == 0) && (boundaryCaps.TryGetValue(meets, out int across)
                                || caps.TryGetValue(meets, out across) && wallTile?.Invoke(meets.Item1, meets.Item2) == true))
                            other = Math.Min(other, across);
                    }
                    if (other != int.MaxValue && Bounds(tile, Math.Min(entry.Value, other))) corners[tile] = Math.Min(entry.Value, other);
                }
            foreach (var entry in corners) boundaryCaps[entry.Key] = entry.Value;
            foreach (var entry in boundaryCaps) caps[entry.Key] = entry.Value;
            // Every roof piece has one owner: the room under the same roof nearest to it, whichever
            // building asks; halfway, the north-west one, over whose wall the piece's art reaches back
            // (RoofRegistration). So a roof's edge, or the seam of a row's shared roof, never leaves a
            // strip standing or takes one from next door: this comes last, over the wall columns too.
            var ours = new Dictionary<RoofPiece, (int Distance, int Source)>();
            foreach (var overRooms in new[] { true, false })
            {
                foreach (var entry in caps)
                    if (rooms.Contains(entry.Key) == overRooms)
                        foreach (var roof in roofs(entry.Key.Item1, entry.Key.Item2))
                            if (roof.Top >= entry.Value && roof.Top > seed.Floor) ours.TryAdd(roof, (overRooms ? 0 : RoofOverhang / 2, roof.X + roof.Y));
                foreach (var step in FollowRoofSteps(roofs, seed.Floor, 2 * RoofOverhang, ours)) yield return step;
            }
            var theirs = new Dictionary<RoofPiece, (int Distance, int Source)>();
            foreach (var roof in ours.Keys) if (Foreign(roof.X, roof.Y)) theirs[roof] = (0, roof.X + roof.Y);
            foreach (var step in FollowRoofSteps(roofs, seed.Floor, 2 * RoofOverhang, theirs)) yield return step;
            // A roof running on out of reach (a street's covered walk) is cut at the overhang; one that
            // ends within reach lifts to its end.
            bool Theirs(RoofPiece roof) => theirs.TryGetValue(roof, out var other) && other.CompareTo(ours[roof]) < 0;
            var runsOn = new Dictionary<RoofPiece, (int Distance, int Source)>();
            foreach (var (roof, at) in ours) if (at.Distance >= 2 * RoofOverhang && !Theirs(roof)) runsOn[roof] = (0, 0);
            foreach (var step in FollowRoofSteps((x, y) => roofs(x, y).FindAll(roof => ours.TryGetValue(roof, out var at)
                && at.Distance > RoofOverhang && !Theirs(roof)), seed.Floor, int.MaxValue, runsOn)) yield return step;
            var owned = new Dictionary<(int, int), int>(); // each owned roof column's top
            int lowestRoof = int.MaxValue;
            foreach (var roof in ours.Keys)
                if (Theirs(roof))
                {
                    // Under a neighbour's roof only our rooms and walls are ours, not its eave's open air.
                    if (!rooms.Contains((roof.X, roof.Y)) && !boundaryCaps.ContainsKey((roof.X, roof.Y))) caps.Remove((roof.X, roof.Y));
                    if (caps.ContainsKey((roof.X, roof.Y))) kept.Add((roof.X, roof.Y, roof.Z, roof.Graphic));
                }
                else if (!runsOn.ContainsKey(roof))
                {
                    removals.Add((roof.X, roof.Y, roof.Z, roof.Graphic));
                    owned[(roof.X, roof.Y)] = Math.Max(roof.Top, owned.GetValueOrDefault((roof.X, roof.Y), int.MinValue));
                    lowestRoof = Math.Min(lowestRoof, roof.Z);
                }
            foreach (var entry in owned)
            {
                yield return true;
                trim?.Invoke(entry.Key.Item1, entry.Key.Item2, lowestRoof, entry.Value);
            }
        }

        // Keep the bearing course at a cut edge of a shared flat floor. Removing
        // only the tiles directly on the wall punches isolated holes in the
        // surviving floor and exposes the lighter masonry caps underneath.
        // A column's slabs include pieces of the next tiles that reach into it: the floor beyond
        // the wall is only one PLACED there (PLACED: x, y, z, graphic). Otherwise the wall's own
        // course, reaching over the street, stood for a floor continuing outside, and a flat
        // roof's edge stayed over the outer walls (the West Bank of Britain).
        internal static IEnumerable<bool> KeepBoundaryFloorsSteps(
            Func<int, int, EnclosureColumn> read, Dictionary<(int, int), int> caps, int roomFloor,
            HashSet<(int x, int y, int z, int graphic)> removals,
            HashSet<(int x, int y, int z, int graphic)> kept,
            Func<int, int, int, int, bool> placed = null)
        {
            foreach (var ((x, y), cutoff) in caps)
            {
                yield return true;
                var column = read(x, y);
                if (column == null || !Array.Exists(column.Walls, wall =>
                    wall.Class == PieceClass.Wall && wall.Bottom <= roomFloor && wall.Top == cutoff))
                    continue;
                foreach (var slab in column.Slabs)
                {
                    if (slab.Z != cutoff || !IsFloor(column, slab)) continue;
                    if (Continues(1, 0) || Continues(0, 1))
                        kept.Add((x, y, slab.Z, slab.Graphic));

                    bool Continues(int dx, int dy)
                    {
                        return Standing(x + dx, y + dy) && Cut(x - dx, y - dy)
                            || Standing(x - dx, y - dy) && Cut(x + dx, y + dy);
                    }

                    bool Standing(int nx, int ny) =>
                        (!caps.TryGetValue((nx, ny), out int cap) || cap > cutoff)
                        && MatchingFloor(nx, ny, standing: true);

                    bool Cut(int nx, int ny) =>
                        caps.TryGetValue((nx, ny), out int cap) && cap <= cutoff
                        && MatchingFloor(nx, ny, standing: false);

                    bool MatchingFloor(int nx, int ny, bool standing)
                    {
                        var neighbour = read(nx, ny);
                        return neighbour != null && Array.Exists(neighbour.Slabs, other =>
                            other.Z == cutoff && other.Top == slab.Top && IsFloor(neighbour, other)
                            && SameRoofMaterial(slab.Graphic, other.Graphic)
                            && placed?.Invoke(nx, ny, other.Z, other.Graphic) != false
                            && (!standing || !removals.Contains((nx, ny, other.Z, other.Graphic))));
                    }
                }
            }

            static bool IsFloor(EnclosureColumn column, RoofSurface slab) =>
                slab.Normal == RoofNormal.Flat && slab.Top == slab.Z && !Array.Exists(column.Roofs,
                    roof => roof.Z == slab.Z && roof.Graphic == slab.Graphic);
        }

        // Ceiling ownership is deliberately separate from walkable-room traversal.
        // Furniture and stairs may occupy every lower air cell while still supporting
        // a ceiling belonging to this building; no floor mask is fabricated for them.
        internal static IEnumerable<bool> ExpandCeilingOwnershipSteps(
            Func<int,int,EnclosureColumn> read, Func<EnclosureColumn,int,int,int,SpatialStamp> locate,
            SpatialStamp seed,int px,int py,int radius,Dictionary<(int,int),int> caps,
            Func<int,int,int,int,int,int,bool> partition,Func<int,int,bool> architecture,
            Func<int,int,int,bool> ceiling,Dictionary<(int,int,int,int),uint[]> weather=null,
            Func<int,int,int,bool> pitchedRoof=null,
            HashSet<(int,int)> walked=null,HashSet<(int,int)> stood=null,Func<ulong,bool> ownVolume=null,StoreyDrops drops=null)
        {
            if (caps.Count==0) yield break;
            int cap=seed.Cap;
            foreach (int value in caps.Values) cap=Math.Min(cap,value);
            // What the storey walked under its ceiling is the storey's, whatever its rooms are called.
            var accepted=new List<(int x,int y)>();
            if (stood!=null) foreach (var tile in stood) if (caps.TryAdd(tile,cap)) accepted.Add(tile);
            var queue=new Queue<(int,int)>(caps.Keys);
            var seen=new HashSet<(int,int)>(caps.Keys);
            bool WallTile((int X,int Y) at) => partition!=null && read(at.X,at.Y) is { } column
                && Array.Exists(column.Regions,r=>partition(at.X,at.Y,r.X0,r.Y0,seed.Floor,cap));
            drops??=new StoreyDrops(seed.Floor,read);
            while (queue.Count>0)
            {
                var tile=queue.Dequeue();
                foreach (var side in CardinalNeighbours)
                {
                    yield return true;
                    int x=tile.Item1+side.x,y=tile.Item2+side.y;
                    if (!seen.Add((x,y))) continue;
                    var column=read(x,y);
                    if (column==null || !ceiling(x,y,cap)) continue;
                    bool member=architecture?.Invoke(x,y)==true;
                    // An occupied masonry column may have no air box. It can bridge
                    // verified sibling support on both sides, but never bridge a street.
                    if (!member && architecture!=null)
                        member=architecture(x-1,y) && architecture(x+1,y)
                            || architecture(x,y-1) && architecture(x,y+1);
                    bool own=false,foreign=false,wall=WallTile((x,y));
                    foreach (var (region,air) in Airs(column))
                        if (air.Floor<cap && air.Cap>seed.Floor && locate(column,region.X0-11,region.Y0-11,air.Floor) is { Known: true } stamp
                            && stamp.VolumeId!=0 && Indoor(stamp))
                        {
                            if (stamp.VolumeId==seed.VolumeId || ownVolume?.Invoke(stamp.VolumeId)==true) own=true;
                            else foreign=true;
                        }
                    // Only the building's own rooms continue beyond the view.
                    if (!own && Math.Max(Math.Abs(x-px),Math.Abs(y-py))>radius) continue;
                    // A verified sibling room belongs to the same roof assembly. Without
                    // that evidence a closed partition or independent room is a fence.
                    if (!member && (foreign || wall)) continue;
                    // A pitched roof spanning both rooms makes them one assembly. Under a flat slab
                    // (the next storey's floor, a flat roof) a wall, a closed door or another room is
                    // crossed only where the storey walks on without passing a closed door; a room's
                    // own boundary tiles hold its walls, so stepping off one counts as crossing it
                    // (Castle Britain's door-bounded chambers keep their ceilings; the Sweet Dreams
                    // Inn's rooms, joined by open doorways, lift together).
                    if (pitchedRoof!=null && !pitchedRoof(x,y,cap) && (foreign || wall || WallTile(tile))
                        && walked?.Contains((x,y))!=true)
                    {
                        // Refused only for stepping off a wall: an open side may still reach it (the
                        // lone tile over a stair top in Trinsic and Britain, its twin lifted).
                        if (!foreign && !wall) seen.Remove((x,y));
                        continue;
                    }
                    if (walked?.Contains((x,y))!=true)
                    {
                        foreach (var step in drops.Measure((x,y))) yield return step;
                        if (drops.Hall(x,y)) continue;
                    }
                    caps[(x,y)]=cap; accepted.Add((x,y)); queue.Enqueue((x,y));
                }
            }
            if (weather==null) yield break;
            foreach (var tile in accepted)
            {
                yield return true;
                // This is shelter, not invented walkable air. Counters and shelves may
                // occupy the whole span and still need to hide rain beneath their ceiling.
                var key=(tile.x,tile.y,seed.Floor,cap);
                if (!weather.TryGetValue(key,out var mask)) weather[key]=mask=new uint[22];
                for(int y=0;y<22;y++) mask[y]=0x3fffff;
            }
        }

        // A pitched roof over the storey standing on FLOOR whose ceiling is CAP at (X, Y): a roof piece
        // rising above head height (down to a low eave) with no floor slab over the storey below it.
        internal static bool StoreyRoof(Map.Map map,int x,int y,int cap,int floor)
        {
            int low=Math.Min(cap,floor+EnclosureConstants.RoomClearance);
            int roof=int.MaxValue,slab=int.MaxValue;
            foreach (var (obj,shape) in Pieces(map,x,y))
            {
                if (shape==null || obj.Z+shape.Top<low) continue;
                if (shape.Class==PieceClass.Roof) roof=Math.Min(roof,obj.Z);
                else if (shape.Class==PieceClass.Floor && obj.Z>floor+StoreyStep) slab=Math.Min(slab,obj.Z);
            }
            return StoreyRoofBelowSlab(roof,slab);
        }

        // The lowest roof piece is this storey's unless a floor slab lies under it.
        internal static bool StoreyRoofBelowSlab(int lowestRoof,int lowestSlab) =>
            lowestRoof!=int.MaxValue && lowestRoof<=lowestSlab;

        // Thin gable strips are LowWall pieces stacked above the roof's eave line.
        // Keep walls/fences below that line and anything above the owned roof untouched.
        internal static bool RoofTrimMatches(StructuralShape shape, int z, int lowestRoof, int roofTop) =>
            shape?.Class == PieceClass.LowWall && shape.Top < EnclosureConstants.RoomClearance
            && z >= lowestRoof && z + shape.Top <= roofTop;

        internal IEnumerable<(int X,int Y,int Cap)> PeeledColumns()
        {
            foreach(var entry in _caps) yield return (entry.Key.Item1,entry.Key.Item2,Math.Max(entry.Value,_transitionCutoff));
        }

        internal bool TryGetCap(int x,int y,out int cap)
        {
            int i=GridIndex(x,y);
            if(i<0 || (_gridKind[i]&GridCap)==0) { cap=0; return false; }
            cap=Math.Max(_gridCap[i],_transitionCutoff);return true;
        }

        internal static ulong Volume(RoomTable table,RoomRecord room) => VolumeBuilder.Identity(table.Map,table.X,table.Y,room.Volume,2);
        internal static ulong Wing(RoomTable table,RoomRecord room) => VolumeBuilder.Identity(table.Map,table.X,table.Y,room.Wing,3);
        // Covered air open to the sky at its sides: a porch, an arcade, a bridge's underside.
        private static bool Porch(VolumeType type) => type is VolumeType.ArcadeOrPorch or VolumeType.Underpass;
        private static bool Indoor(VolumeType type) => type is VolumeType.EnclosedRoom or VolumeType.AtriumOrMezzanine;
        private static bool Indoor(SpatialStamp stamp) => Indoor(stamp.Type);
        private static bool Indoor(RoomRecord room) => Indoor(room.Type);

        // The architecture placed on a tile: its statics, multis and ground items, with their shapes.
        private static IEnumerable<(GameObject Obj,StructuralShape Shape)> Pieces(Map.Map map,int x,int y)
        {
            for (var obj=map.GetTile(x,y);obj!=null;obj=obj.TNext)
                if (obj is not (Land or Mobile or GameEffect) && !(obj is Item item && (!item.OnGround || item.IsMulti)))
                    yield return (obj,ShapeAdapter.Get(obj.Graphic));
        }
        private IEnumerable<(GameObject Obj,StructuralShape Shape)> Pieces(int x,int y) => Pieces(_world.Map,x,y);

        // Every air span of a column.
        private static IEnumerable<(CellRegion Region,AirSpan Air)> Airs(EnclosureColumn column)
        {
            if (column!=null) foreach (var region in column.Regions) foreach (var air in region.Air) yield return (region,air);
        }

        // Is a room standing on a porch's ceiling? Then the porch is a recess under
        // that building's upper storey. A porch under a roof's eave or an open gallery is not.
        internal static IEnumerable<bool> RoomOnCeilingSteps(Func<int,int,EnclosureColumn> read,
            Func<EnclosureColumn,int,int,int,SpatialStamp> locate, IEnumerable<(int,int)> porch, int cap,
            Action found, Func<int,int,ulong,bool> accept)
        {
            foreach (var tile in porch)
            {
                yield return true;
                var column = read(tile.Item1, tile.Item2);
                foreach (var (region, air) in Airs(column))
                    if (Math.Abs(air.Floor - cap) <= 3 && air.Cap != EnclosureConstants.Sky && air.Cap >= air.Floor + EnclosureConstants.RoomClearance
                        && locate(column, region.X0 - 11, region.Y0 - 11, air.Floor) is { Known: true, OnRoofTop: false } stamp
                        && stamp.VolumeId != 0 && Indoor(stamp) && accept(tile.Item1, tile.Item2, stamp.VolumeId))
                    { found(); yield break; }
            }
        }
    }
}
