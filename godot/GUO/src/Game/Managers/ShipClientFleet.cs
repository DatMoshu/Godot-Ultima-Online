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
        private Helm _lastOp;
        private int _lastValue;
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
        protected virtual void ClearPresentation() { }

        internal void Receive(ShipSnapshot state)
        {
            if (state == null) return;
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
            UpdateHelm(state, pilot, pilot || player == 0 || state.Members.Contains(player));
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
            _lastOp = Helm.Stop;
        }

        private void Remove(uint boat)
        {
            if (!_boats.TryGetValue(boat, out T track)) return;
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
            _boats.Clear();
            _members.Clear();
            ResetInput();
        }

        internal void Clear()
        {
            ClearTracks();
            Available = Enabled = false;
        }

        internal void Stand() => SendControl(Helm.Stand, _pilotHelm, 0);

        internal void Control(int forward, int rudder, int aim = -1)
        {
            if (ShipClientMath.TryBuildControl(forward, rudder, aim, Now,
                    ref _lastOp, ref _lastValue, ref _lastInput, out Helm op, out int value))
                SendControl(op, _pilotHelm, value);
        }
    }
}
