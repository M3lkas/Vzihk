using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace Vzihk.Prediction
{
    public sealed class PredictedRacer : IDisposable
    {
        private readonly SimulatedUdp transport = new SimulatedUdp();
        private readonly IPEndPoint server;
        private readonly ulong nonce = RaceHost.NewToken();
        private ulong token;
        private readonly List<RiderInput> pending = new List<RiderInput>();
        private uint nextSequence, lastSnapshot, lastAck, lastRejected;
        private double now, nextJoin, nextPing, lastReceived;
        private double startedConnecting=-1,nextModeRequest;
        private uint modeRequest;
        public ReplicationMode RequestedMode {get;private set;}=ReplicationMode.Optimized;
        public WorldReplica World {get;}=new WorldReplica();
        public NetworkTraffic Traffic=>transport.Traffic;
        public SecurityCounters Security=>transport.Security;
        public byte PlayerId { get; private set; }
        public bool Connected { get; private set; }
        public bool Prediction { get; private set; } = true;
        public MopedState Predicted { get; private set; }
        public MopedState Authoritative { get; private set; }
        public IReadOnlyList<RiderSnapshot> Riders { get; private set; } = new List<RiderSnapshot>();
        public int PendingCount => pending.Count;
        public float RttMs { get; private set; }
        public int Corrections { get; private set; }
        public float LastCorrection { get; private set; }
        public int Dropped => transport.Dropped;
        public int ReplayedLastSnapshot { get; private set; }
        public string Status { get; private set; } = "Подключение к серверу...";
        public Action<string> Log;
        public event Action<MopedState, MopedState, double> SnapshotReceived;
        public event Action<uint, IReadOnlyList<RiderSnapshot>, double> FrameReceived;
        private bool pendingDesync;
        private readonly Dictionary<uint, double> nitroPressedAt = new Dictionary<uint, double>();
        public double LastNitroReactionMs { get; private set; }

        public PredictedRacer(string host, int port)
        {
            // Explicit IPv4 keeps behaviour consistent on macOS and Windows LANs.
            var addresses = Dns.GetHostAddresses(host);
            var address = addresses.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            if (address == null) throw new ArgumentException("Не найден IPv4-адрес сервера");
            server = new IPEndPoint(address, port);
            transport.Received = Receive;
            transport.Error = message => Status = "UDP: " + message;
        }
        public void SetReplicationMode(ReplicationMode mode)
        {
            if(mode!=ReplicationMode.Baseline && mode!=ReplicationMode.Optimized) throw new ArgumentOutOfRangeException(nameof(mode));
            RequestedMode=mode;modeRequest++;nextModeRequest=0;
        }
        public void SetProfile(int delay, int jitter, int loss) { transport.Profile(delay, jitter, loss); }
        public void SetPrediction(bool enabled)
        {
            Prediction = enabled;
            Predicted = Authoritative;
            if (Prediction) foreach (var input in pending) Predicted = MopedSimulation.Step(Predicted, input);
            Log?.Invoke("CSP " + (enabled ? "ON" : "OFF"));
        }
        public void ForceDesync()
        {
            if (!Connected || !Prediction) return;
            pendingDesync = true;
        }
        public void Pump(double time)
        {
            now = time; transport.Pump(time);
            if(startedConnecting<0) startedConnecting=time;
            if(!Connected && time-startedConnecting>12 && !double.IsPositiveInfinity(nextJoin))
                Stop("Сервер не ответил за 12 секунд. Проверьте адрес, соединение и одинаковую версию игры (защищённый протокол ПР6).");
            if(Connected && time>=nextModeRequest && (World.Epoch==0 || World.Mode!=RequestedMode))
            {
                transport.Send(RaceProtocol.Encode(RacePacket.ReplicationConfig,w=>{w.U64(token);w.U32(modeRequest);w.U8((byte)RequestedMode);}),server,time);
                nextModeRequest=time+.5;
            }
            if (!Connected && time >= nextJoin)
            {
                transport.Send(RaceProtocol.Encode(RacePacket.Join, w => w.U64(nonce)), server, now);
                nextJoin = time + .5;
            }
            if (Connected && time >= nextPing)
            {
                transport.Send(RaceProtocol.Encode(RacePacket.Ping, w => { w.U64(token); w.U64((ulong)(time * 1_000_000)); }), server, now);
                nextPing = time + 1;
            }
            if (Connected && time - lastReceived > 8)
                Stop("Нет ответа сервера более 8 секунд. Переподключитесь.");
        }
        public void Tick(RiderInput input)
        {
            if (!Connected) return;
            if (pending.Count >= 240 || nextSequence == uint.MaxValue)
            {
                Stop("Слишком много неподтверждённых вводов. Переподключитесь."); return;
            }
            input.Sequence = ++nextSequence; pending.Add(input);
            if (input.Nitro)
            {
                nitroPressedAt[input.Sequence] = now;
                if (Prediction) LastNitroReactionMs = 0;
            }
            if (Prediction)
            {
                Predicted = MopedSimulation.Step(Predicted, input);
                if (pendingDesync)
                {
                    // Deliberately wrong local nitro displacement for the correction demonstration.
                    // These coordinates are NEVER serialized. Replay always uses the canonical simulation.
                    var s = Predicted; s.X += (float)Math.Sin(s.Yaw) * 6; s.Z += (float)Math.Cos(s.Yaw) * 6;
                    s.BoostTicks = MopedSimulation.BoostDuration; Predicted = s; pendingDesync = false;
                    Log?.Invoke("DESYNC: клиент предсказал лишние 6 м нитро; ожидаем коррекцию сервера");
                }
            }
            transport.Send(RaceProtocol.Encode(RacePacket.Input, w => {
                w.U64(token); w.U8((byte)Math.Min(pending.Count, RaceProtocol.MaxInputs));
                for (int i = 0; i < Math.Min(pending.Count, RaceProtocol.MaxInputs); i++) RaceProtocol.WriteInput(w, pending[i]);
            }), server, now);
        }
        private void Receive(byte[] bytes, IPEndPoint endpoint)
        {
            if (!endpoint.Equals(server)) return;
            try
            {
                var r = RaceProtocol.Decode(bytes, out var type);
                if (type == RacePacket.Welcome)
                {
                    if (r.U64() != nonce) return;
                    var session = r.U64(); var rider = RaceProtocol.ReadRider(r); r.End();
                    if (Connected) return; // A delayed repeated welcome must not rewind a live race.
                    token = session; PlayerId = rider.Id; Authoritative = Predicted = rider.State;
                    lastAck = nextSequence = rider.AcknowledgedInput;
                    Connected = true; lastReceived = now; Status = "В гонке: игрок " + PlayerId;
                    Log?.Invoke("CONNECTED player=" + PlayerId); return;
                }
                if (!Connected || r.U64() != token) return;
                if(type==RacePacket.World)
                {
                    var frame=r.U32();var epoch=r.U32();var worldTick=r.U32();var mode=(ReplicationMode)r.U8();
                    if(mode!=ReplicationMode.Baseline && mode!=ReplicationMode.Optimized) throw new FormatException("Invalid world mode");
                    var stats=new ReplicationStats {Total=r.U16(),Relevant=r.U16(),Dormant=r.U16(),Dirty=r.U16()};
                    var worldCount=r.U8();var updates=WorldWire.Read(r,mode,worldCount);r.End();
                    if(stats.Total!=ReplicatedWorld.ActorCount || stats.Relevant>stats.Total || stats.Dormant>stats.Total || stats.Dirty>stats.Total)
                        throw new FormatException("Invalid world counters");
                    World.Apply(epoch,mode,stats,updates);
                    transport.Send(RaceProtocol.Encode(RacePacket.WorldAck,w=>{w.U64(token);w.U32(frame);w.U32(epoch);}),server,now);
                    lastReceived=now;return;
                }
                if (type == RacePacket.Pong)
                {
                    var stamp = r.U64(); r.End();
                    var elapsed = now - stamp / 1_000_000.0;
                    if (elapsed >= 0 && elapsed < 10) RttMs = (float)(elapsed * 1000);
                    lastReceived = now; return;
                }
                if (type != RacePacket.Snapshot) return;
                var tick = r.U32(); var count = r.U8();
                if (count < 1 || count > RaceProtocol.MaxPlayers) throw new FormatException("Invalid rider count");
                var riders = new List<RiderSnapshot>(); var ids = new HashSet<byte>(); RiderSnapshot? own = null;
                for (int i = 0; i < count; i++)
                {
                    var rider = RaceProtocol.ReadRider(r);
                    if (!ids.Add(rider.Id)) throw new FormatException("Duplicate player");
                    riders.Add(rider); if (rider.Id == PlayerId) own = rider;
                }
                r.End();
                if (!own.HasValue || tick <= lastSnapshot || own.Value.AcknowledgedInput < lastAck || own.Value.AcknowledgedInput > nextSequence) return;
                lastReceived = now; lastSnapshot = tick; Riders = riders;
                var owner = own.Value; lastAck = owner.AcknowledgedInput;
                var before = Predicted;
                Authoritative = owner.State;
                pending.RemoveAll(i => i.Sequence <= lastAck);
                Predicted = Authoritative; ReplayedLastSnapshot = 0;
                if (Prediction)
                    foreach (var input in pending) { Predicted = MopedSimulation.Step(Predicted, input); ReplayedLastSnapshot++; }
                var error = MopedSimulation.Distance(before, Predicted);
                if (Prediction && error > .08f)
                {
                    Corrections++; LastCorrection = error;
                    Log?.Invoke("CORRECTION " + error.ToString("F2") + " m; replay=" + ReplayedLastSnapshot);
                }
                foreach (var sequence in nitroPressedAt.Keys.Where(s => s <= lastAck).ToArray())
                {
                    if (!Prediction) LastNitroReactionMs = (now - nitroPressedAt[sequence]) * 1000;
                    Log?.Invoke("NITRO reaction_ms=" + LastNitroReactionMs.ToString("F1") + " CSP=" + Prediction);
                    nitroPressedAt.Remove(sequence);
                }
                if (owner.State.RejectedNitro > lastRejected)
                {
                    lastRejected = owner.State.RejectedNitro; Log?.Invoke("СЕРВЕР: нитро отклонено, кулдаун/топливо/нет газа");
                }
                SnapshotReceived?.Invoke(before, Predicted, now);
                FrameReceived?.Invoke(tick, riders, now);
            }
            catch (FormatException) { }
        }
        private void Stop(string reason) { Connected = false; Status = reason; nextJoin = double.PositiveInfinity; Log?.Invoke(reason); }
        public void Dispose()
        {
            // Heartbeat expiry handles a lost disconnect datagram.
            if (Connected) transport.Send(RaceProtocol.Encode(RacePacket.Leave, w => w.U64(token)), server, now);
            transport.Pump(now + .001); transport.Dispose();
        }
    }
}
