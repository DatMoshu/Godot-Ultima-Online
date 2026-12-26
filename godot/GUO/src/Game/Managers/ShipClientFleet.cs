// Shared by ClassicUO and Godot-Ultima-Online. Edit UltimateProtocol/shared/ships.
using System.Collections.Generic;

namespace Uohd.Ships
{
    // Policy belongs to a connection. Tracks, helm input and deck membership
    // belong to one map. Each engine owns its world objects and presentation.
    internal abstract class ShipClientFleet<T> where T : ShipClientTrack, new()
    {
        private readonly Dictionary<uint, T> _boats = new Dictionary<uint, T>();
        private readonly Dictionary<uint, T> _members = new Dictionary<uint, T>();
        private readonly List<uint> _expired = new List<uint>();
        private uint _pilotHelm;
        private uint _walkBoat;
        private int _walkX, _walkY, _walkZ, _walkFacing;
        private Helm _lastOp;
        private int _lastValue;
        private int _thrustKey;
        private bool _bothHeld;
        private uint _lastInput;

        internal bool Available { get; private set; }
        internal bool Enabled { get; private set; }
        internal bool Piloting => _pilotHelm != 0;
        internal bool SailingView => _boats.Count != 0;
        internal int Revision { get; private set; }
        internal Dictionary<uint, T>.ValueCollection TracksInView => _boats.Values;
        internal bool Tracks(uint boat) => _boats.ContainsKey(boat);
        protected T FindMember(uint id) => _members.TryGetValue(id, out T track) ? track : null;

        protected abstract uint PlayerSerial { get; }
        protected abstract uint Now { get; }
        protected abstract void FinishMovement(uint boat);
        protected abstract void UpdateHelm(ShipSnapshot state, bool pilot, bool aboard);
        protected abstract void CloseHelm(uint tiller);
        protected abstract void SendControl(Helm op, uint tiller, int value);
        protected virtual void UpdateName(uint tiller, string name) { }
        protected virtual void ClearPresentation() { }

        internal void Receive(ShipSnapshot state)
        {
            if (state == null) return;
            if (state.Flags == ShipFlags.Name)
            {
                if (Enabled) UpdateName(state.Tiller, state.ShipName);
                return;
            }
            if (state.Boat == 0)
            {
                bool enabled = (state.Flags & ShipFlags.Enabled) != 0;
                if (!enabled) ClearTracks();
                Available = true;
                Enabled = enabled;
                return;
            }
            if (!Enabled) return;
            if ((state.Flags & ShipFlags.Active) == 0)
            {
                Remove(state.Boat);
                return;
            }

            if (!_boats.TryGetValue(state.Boat, out T track))
            {
                FinishMovement(state.Boat);
                _boats.Add(state.Boat, track = new T());
                Revision++;
            }
            else
            {
                if (_pilotHelm == track.State.Tiller &&
                    (state.Tiller != _pilotHelm || state.Pilot != PlayerSerial))
                    ResetInput();
                Detach(track);
            }

            track.Accept(state, Now);
            _members[state.Boat] = track;
            if (state.Tiller != 0) _members[state.Tiller] = track;
            if (state.Pilot != 0) _members[state.Pilot] = track;
            foreach (uint id in state.Members)
                if (id != 0) _members[id] = track;

            uint player = PlayerSerial;
            bool pilot = player != 0 && state.Pilot == player;
            if (pilot) _pilotHelm = state.Tiller;
            bool aboard = pilot || player == 0 || state.Members.Contains(player);
            UpdateHelm(state, pilot, aboard);
            if (_walkBoat == state.Boat && !pilot)
            {
                _walkBoat = 0;
                if (aboard && !Piloting)
                {
                    int x = _walkX, y = _walkY;
                    for (int i = 0; i < ((state.Facing - _walkFacing) & 3); i++)
                    {
                        int oldX = x;
                        x = -y;
                        y = oldX;
                    }
                    WalkToDeck(state.X + x, state.Y + y, _walkZ);
                }
            }
        }

        // A newer manifest can move an entity to another ship before the old
        // ship drops it. Only detach mappings still owned by this track.
        private void Drop(uint id, T track)
        {
            if (FindMember(id) == track) _members.Remove(id);
        }

        private void Detach(T track)
        {
            ShipSnapshot state = track.State;
            Drop(state.Boat, track);
            Drop(state.Tiller, track);
            Drop(state.Pilot, track);
            foreach (uint id in state.Members) Drop(id, track);
        }

        private void ResetInput()
        {
            _pilotHelm = 0;
            _thrustKey = 0;
            _bothHeld = false;
            _lastOp = Helm.Stop;
        }

        private void Remove(uint boat)
        {
            if (!_boats.TryGetValue(boat, out T track)) return;
            if (_walkBoat == boat) _walkBoat = 0;
            _boats.Remove(boat);
            Revision++;
            Detach(track);
            if (_pilotHelm == track.State.Tiller) ResetInput();
            CloseHelm(track.State.Tiller);
            if (!SailingView) ClearPresentation();
        }

        protected void ExpireTracks(uint now)
        {
            foreach (T track in TracksInView)
                if (track.IsExpired(now)) _expired.Add(track.State.Boat);
            foreach (uint id in _expired) Remove(id);
            _expired.Clear();
        }

        internal void ClearTracks()
        {
            if (Available) CloseHelm(0);
            ClearPresentation();
            if (SailingView) Revision++;
            _walkBoat = 0;
            _boats.Clear();
            _members.Clear();
            ResetInput();
        }

        internal void Clear()
        {
            ClearTracks();
            Available = Enabled = false;
        }

        protected abstract void WalkToDeck(int x, int y, int z);

        // Wait for the server to release the movement lock. The clicked tile
        // belongs to the deck, which can translate or turn before the reply.
        internal bool LeaveForDeck(uint boat, int x, int y, int z)
        {
            if (!Piloting || !_boats.TryGetValue(boat, out T track) || track.State.Tiller != _pilotHelm)
                return false;
            _walkBoat = boat;
            _walkX = x - track.State.X;
            _walkY = y - track.State.Y;
            _walkFacing = track.State.Facing;
            _walkZ = z;
            SendControl(Helm.Stand, _pilotHelm, 0);
            return true;
        }

        internal void Stand()
        {
            _walkBoat = 0;
            if (Piloting) SendControl(Helm.Stand, _pilotHelm, 0);
        }

        internal void ControlKeys(bool forward, bool backward, int rudder)
        {
            // Pressing the opposite key before releasing the first is still a brake.
            if (forward && backward)
            {
                if (!_bothHeld) _thrustKey = -_thrustKey;
            }
            else
            {
                _thrustKey = forward ? 1 : backward ? -1 : 0;
            }
            _bothHeld = forward && backward;
            Control(_thrustKey, rudder);
        }

        internal void Control(int forward, int rudder, int aim = -1)
        {
            if (!Piloting || _walkBoat != 0) return;
            if (ShipClientMath.TryBuildControl(forward, rudder, aim, Now,
                    ref _lastOp, ref _lastValue, ref _lastInput, out Helm op, out int value))
                SendControl(op, _pilotHelm, value);
        }
    }
}
