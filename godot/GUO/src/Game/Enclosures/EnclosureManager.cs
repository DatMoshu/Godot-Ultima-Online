// SPDX-License-Identifier: BSD-2-Clause
// Shared by both clients. Edit UltimateProtocol/shared/occlusion/EnclosureManager.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Uohd.Enclosures;

#if GODOT
using GUO.Configuration;
using GUO.Network;
using GUO.Utility.Logging;
namespace GUO.Game.Enclosures
#else
using ClassicUO.Configuration;
using ClassicUO.Network;
using ClassicUO.Utility.Logging;
namespace ClassicUO.Game.Enclosures
#endif
{
    // Transport/cache. The static archive, once verified against the local geometry, answers Locate even
    // without a server (offline, or a server without enclosure support); a server's room tables for
    // multis refine it once it has reset the session. Lighting reads it for lights' ceilings.
    internal sealed class EnclosureManager
    {
        private readonly World _world;
        private readonly string _root;
        private readonly RoomReceiver _receiver = new RoomReceiver(), _templates = new RoomReceiver();
        private readonly Dictionary<uint, RoomTable> _definitions = new Dictionary<uint, RoomTable>();
        public readonly Dictionary<uint, MobileTemplate> Boats = new Dictionary<uint, MobileTemplate>();
        public readonly RoomStore Store;
        private int _map = -1;
        private bool _requested, _ready, _verified;
        private ulong _content;
        private Task<Tuple<bool,string>> _verification;
        public EnclosureManager(World world)
        {
            _world = world;
#if GODOT
            string assets = Client.Game.UO.FileManager.BasePath;
#else
            string assets = Settings.GlobalSettings.UltimaOnlineDirectory;
#endif
            string repaired = string.IsNullOrEmpty(assets) ? null : Path.Combine(assets, "map_repair_enclosures");
            // A map repair ships the archive baked from its own map files.
            // Update still verifies the archive against these assets before use.
#if GODOT
            _root = Directory.Exists(repaired) ? repaired : EnclosureAssets.Root;
#else
            _root = Directory.Exists(repaired) ? repaired : Path.Combine(AppContext.BaseDirectory, "Game", "Enclosures", "data");
#endif
            Store = new RoomStore(_root);
        }
        public void Update()
        {
            if (_world.Player == null || _world.Map == null) { return; }
            int map = _world.MapIndex;
            if (_map != map) { Clear(); _map = map; }
            if (!_requested)
            {
                if (_verification == null)
                {
                    string archive=Path.Combine(_root,map.ToString());
                    string path=Path.Combine(archive,MapArchive.FileName);
                    try
                    {
                        if (!File.Exists(path))
                        {
                            _requested=true;
#if GODOT
                            // Optional, and UohdAssets.Status already says where it was looked for.
#endif
                            return;
                        }
                        var packed=new MapArchive(archive);
                        if (packed.Map!=map) { throw new InvalidDataException("Wrong enclosure map archive."); }
                        _content=packed.Content;
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException)
#if GODOT
                    { _requested=true; Reject(e.Message); return; }
#else
                    { _requested=true; Log.Warn("Enclosure archive unavailable: "+e.Message); return; }
#endif
#if GODOT
                    string assets=Client.Game.UO.FileManager.BasePath;
                    _verification=Task.Run(()=>EnclosureAssets.Verify(archive,assets));
#else
                    string assets=Client.Game.UO.FileManager.BasePath, shapes=Path.Combine(AppContext.BaseDirectory,"Game","Shapes");
                    _verification=Task.Run(()=> { string reason; bool valid=GeometryContract.Verify(archive,assets,shapes,out reason); return Tuple.Create(valid,reason); });
#endif
                    return;
                }
                if (!_verification.IsCompleted) { return; }
                _requested=true;
#if GODOT
                if (_verification.IsFaulted) { Reject(_verification.Exception.GetBaseException().Message); return; }
                if (!_verification.Result.Item1) { Reject("it was baked from other files than this install's ("+_verification.Result.Item2+")."); return; }
#else
                if (_verification.IsFaulted) { Log.Warn("Enclosure geometry verification failed."); return; }
                if (!_verification.Result.Item1) { Log.Warn("Enclosure geometry mismatch: "+_verification.Result.Item2); return; }
#endif
                _verified = true;

                if (NetClient.Socket.IsConnected
#if GODOT
                    && NetClient.Socket.PacketsTable.UsesUohdProtocol
#endif
                    )
                {
                    NetClient.Socket.Send(EnclosureWire.Control(EnclosureWire.Subscribe,_content));
                }
            }
            if (_ready)
            {
                int range = _world.ClientViewRange + EnclosureConstants.LightMargin;
                Store.Retain(map, _world.Player.X-range, _world.Player.Y-range, _world.Player.X+range, _world.Player.Y+range);
            }
        }
#if GODOT
        private static void Reject(string why) => GUO.Renderer.Uohd.UohdAssets.Reject(GUO.Renderer.Uohd.UohdAssets.RoomsName, "using the classic roof cut, because "+why);
#endif
        // Changes whenever Locate may answer differently for unchanged geometry. Retain only drops
        // tables beyond view range plus the light margin, which no local query can reach.
        private int _storeVersion;
        internal bool TopologyAvailable => _ready || _verified;
        internal int TopologyVersion => _storeVersion * 4 + (_ready ? 1 : 0) + (_verified ? 2 : 0);
        public SpatialStamp Locate(int tileX,int tileY,int subX,int subY,int z)
        { if (!_ready && !_verified) { return new SpatialStamp(); } return Store.Locate(_world.MapIndex,LocalEnclosureGeometry.Read(_world,tileX,tileY),subX,subY,z); }
        internal SpatialStamp Locate(EnclosureColumn column, int subX, int subY, int z)
        { if ((!_ready && !_verified) || column == null) return new SpatialStamp(); return Store.Locate(_world.MapIndex, column, subX, subY, z); }
        public void Receive(byte[] body)
        {
            try
            {
                if (body.Length < 2 || body[0] != EnclosureWire.Version) { throw new InvalidDataException("Unsupported enclosure packet."); }
                if (body[1] == EnclosureWire.Reset)
                {
                    if (!_requested || EnclosureWire.ReadControl(body, EnclosureWire.Reset) != _content) { throw new InvalidDataException("Enclosure bake mismatch."); }
                    Store.Clear(); _storeVersion++; Boats.Clear(); _definitions.Clear(); _receiver.Clear(); _templates.Clear(); _ready = true; return;
                }
                if (body[1] == EnclosureWire.Unavailable) { _ready = false; Log.Warn("Enclosure data unavailable: client/server bake differs."); return; }
                if (!_ready) { return; }
                if (body[1] == EnclosureWire.Data)
                {
                    var c = _receiver.Receive(body); if (c != null && c.Map == _world.MapIndex && Store.Apply(c)) { _storeVersion++; }
                }
                else if (body[1] == EnclosureWire.Template)
                {
                    var c = _templates.Receive(body, EnclosureWire.Template);
                    if (c != null)
                    {
                        uint owner = unchecked((uint)c.Map); RoomTable previous;
                        if (!_definitions.TryGetValue(owner,out previous) || previous.Revision <= c.Revision) { _definitions[owner] = c; }
                    }
                }
                else if (body[1] == EnclosureWire.Placement)
                {
                    if (body.Length != 34) { throw new InvalidDataException("Invalid boat enclosure placement."); }
                    using (var stream = new MemoryStream(body, false))
                    {
                        var r = new EnclosureCodec.Reader(stream); r.Byte(); r.Byte();
                        uint owner = r.UInt(), revision = r.UInt(); int map = r.Int(), x = r.Int(), y = r.Int(), z = r.Int(); uint definition = r.UInt(); int count = r.Int();
                        if (map < 0) { Boats.Remove(owner); _definitions.Remove(owner); return; }
                        MobileTemplate previous; RoomTable table;
                        if (map != _world.MapIndex || Boats.TryGetValue(owner, out previous) && previous.Revision > revision) { return; }
                        if (!_definitions.TryGetValue(owner, out table) || count != 1 || table.Revision != definition) { throw new InvalidDataException("Incomplete boat enclosure template."); }
                        Boats[owner] = new MobileTemplate { Owner = owner, Revision = revision, Definition = definition, Map = map, X = x, Y = y, Z = z, Topology = table };
                    }
                }
                else { throw new InvalidDataException("Unknown enclosure operation."); }
            }
            catch (Exception e) when (e is InvalidDataException || e is EndOfStreamException)
            { Log.Warn("Rejected enclosure data: " + e.Message); }
        }
        public void Clear()
        { _map = -1; _requested = false; _ready = false; _verified = false; _content = 0; _verification=null; Store.Clear(); _storeVersion++; Boats.Clear(); _definitions.Clear(); _receiver.Clear(); _templates.Clear(); }
    }
}
