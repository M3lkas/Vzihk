using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace Vzihk.Prediction
{
    public sealed class RaceHost : IDisposable
    {
        private sealed class Peer
        {
            public byte Id; public ulong Nonce, Token; public IPEndPoint Endpoint;
            public MopedState State; public uint LastInput; public double LastHeard;
            public int Credit;
            public readonly SortedDictionary<uint, RiderInput> Inputs = new SortedDictionary<uint, RiderInput>();
        }
        private readonly SimulatedUdp transport;
        private readonly Dictionary<byte, Peer> peers = new Dictionary<byte, Peer>();
        private readonly Dictionary<IPEndPoint, byte> endpoints = new Dictionary<IPEndPoint, byte>();
        public uint TickNumber { get; private set; }
        public MopedState LocalState { get; private set; } = MopedSimulation.Spawn(0);
        public IReadOnlyList<RiderSnapshot> Riders { get; private set; } = new List<RiderSnapshot>();
        public Action<string> Log;
        private double now;
        private uint localSequence;
        public RaceHost(int port)
        {
            transport = new SimulatedUdp(port); transport.Received = Receive;
            transport.Error = message => Log?.Invoke("UDP: " + message);
        }
        public void Pump(double time) { now = time; transport.Pump(time); }
        public void Tick(RiderInput local)
        {
            TickNumber++;
            local.Sequence = ++localSequence;
            LocalState = MopedSimulation.Step(LocalState, local);
            foreach (var peer in peers.Values.ToArray())
            {
                if (now - peer.LastHeard > 10)
                {
                    peers.Remove(peer.Id); endpoints.Remove(peer.Endpoint); Log?.Invoke("Гонщик " + peer.Id + " отключён"); continue;
                }
                // Bounded wall-clock credit prevents a client from accelerating simulation by flooding inputs.
                peer.Credit = Math.Min(6, peer.Credit + 1);
                for (int step = 0; step < 6 && peer.Credit > 0; step++)
                {
                    if (!peer.Inputs.TryGetValue(peer.LastInput + 1, out var input)) break;
                    peer.Inputs.Remove(input.Sequence); peer.Credit--;
                    peer.State = MopedSimulation.Step(peer.State, input); peer.LastInput = input.Sequence;
                    if (input.Nitro) Log?.Invoke("SERVER NITRO rider=" + peer.Id + " seq=" + input.Sequence +
                        (peer.State.AcceptedNitro == input.Sequence ? " ACCEPT" : " REJECT cooldown/fuel/throttle"));
                }
            }
            var all = new List<RiderSnapshot> { new RiderSnapshot { Id = 1, AcknowledgedInput = localSequence, State = LocalState } };
            all.AddRange(peers.Values.Select(p => new RiderSnapshot { Id = p.Id, AcknowledgedInput = p.LastInput, State = p.State }));
            Riders = all;
            foreach (var peer in peers.Values)
                Send(RaceProtocol.Encode(RacePacket.Snapshot, w => {
                    w.U64(peer.Token); w.U32(TickNumber); w.U8((byte)all.Count);
                    foreach (var rider in all) RaceProtocol.WriteRider(w, rider);
                }), peer.Endpoint);
        }
        private void Receive(byte[] data, IPEndPoint endpoint)
        {
            try
            {
                var r = RaceProtocol.Decode(data, out var type);
                if (type == RacePacket.Join)
                {
                    var nonce = r.U64(); r.End();
                    if (endpoints.TryGetValue(endpoint, out var id))
                    {
                        var old = peers[id];
                        if (old.Nonce != nonce) return;
                        old.LastHeard = now; Welcome(old); return;
                    }
                    if (peers.Count >= RaceProtocol.MaxPlayers - 1) return;
                    byte nextId = 2;
                    while (peers.ContainsKey(nextId)) nextId++;
                    var peer = new Peer { Id = nextId, Nonce = nonce, Token = NewToken(), Endpoint = endpoint,
                        State = MopedSimulation.Spawn(nextId - 1), LastHeard = now };
                    peers.Add(peer.Id, peer); endpoints.Add(endpoint, peer.Id);
                    Welcome(peer); Log?.Invoke("JOIN гонщик=" + peer.Id + " " + endpoint); return;
                }
                if (!endpoints.TryGetValue(endpoint, out var peerId)) return;
                var p = peers[peerId];
                if (r.U64() != p.Token) return;
                if (type == RacePacket.Input)
                {
                    var count = r.U8();
                    if (count == 0 || count > RaceProtocol.MaxInputs) throw new FormatException("Invalid batch");
                    var inputs = new List<RiderInput>();
                    for (int i = 0; i < count; i++) inputs.Add(RaceProtocol.ReadInput(r));
                    r.End();
                    foreach (var input in inputs)
                        if (input.Sequence > p.LastInput && (ulong)input.Sequence <= (ulong)p.LastInput + 256 && !p.Inputs.ContainsKey(input.Sequence))
                            p.Inputs.Add(input.Sequence, input);
                }
                else if (type == RacePacket.Ping)
                {
                    var stamp = r.U64(); r.End();
                    Send(RaceProtocol.Encode(RacePacket.Pong, w => { w.U64(p.Token); w.U64(stamp); }), endpoint);
                }
                else if (type == RacePacket.Leave)
                {
                    r.End(); peers.Remove(peerId); endpoints.Remove(endpoint);
                }
                else return;
                p.LastHeard = now;
            }
            catch (FormatException) { /* Reject malformed/untrusted datagrams without affecting the match. */ }
        }
        private void Welcome(Peer peer)
        {
            Send(RaceProtocol.Encode(RacePacket.Welcome, w => {
                w.U64(peer.Nonce); w.U64(peer.Token);
                RaceProtocol.WriteRider(w, new RiderSnapshot { Id = peer.Id, AcknowledgedInput = peer.LastInput, State = peer.State });
            }), peer.Endpoint);
        }
        private void Send(byte[] data, IPEndPoint endpoint) { transport.Send(data, endpoint, now); }
        public static ulong NewToken() { return BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0); }
        public void Dispose() { transport.Dispose(); }
    }
}
