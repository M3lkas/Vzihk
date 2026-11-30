using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace Vzihk.Prediction
{
    public sealed class SecurityCounters
    {
        public long Handshakes, EncryptedSent, DecryptedReceived, AuthRejected, ReplayRejected, MalformedRejected;
        public override string ToString() => "AES-256-GCM · защищённых: " + DecryptedReceived +
            " · подделок: " + AuthRejected + " · повторов: " + ReplayRejected;
    }
    // Security sits below the gameplay protocol. No plaintext fallback or in-race downgrade.
    public sealed class SecureDatagrams : IDisposable
    {
        private sealed class Peer : IDisposable
        {
            public EphemeralKey Key;
            public byte[] Id, ClientPublic, ServerHello;
            public SecureSession Session;
            public double Last, Created, NextHello;
            public readonly Queue<byte[]> Pending = new Queue<byte[]>();
            public void Dispose() { Key?.Dispose(); Key=null; Session?.Dispose(); Pending.Clear(); }
        }
        private readonly bool server, enabled;
        private readonly Dictionary<IPEndPoint,Peer> peers = new Dictionary<IPEndPoint,Peer>();
        private double rateStarted;
        private int helloCount;
        public readonly SecurityCounters Counters = new SecurityCounters();
        public Action<byte[],IPEndPoint,bool> SendWire;
        public Action<byte[],IPEndPoint> Deliver;
        public SecureDatagrams(bool server, bool enabled = true) { this.server=server; this.enabled=enabled; }
        private static bool World(byte[] data) => data.Length >= 4 && data[3] == (byte)RacePacket.World;
        public void Send(byte[] data, IPEndPoint endpoint, double now)
        {
            if (!enabled)
            {
                if (!IPAddress.IsLoopback(endpoint.Address)) throw new InvalidOperationException("Plaintext demo is loopback-only");
                SendWire(data,endpoint,World(data)); return;
            }
            if (data.Length > 1150) throw new ArgumentException("Secure UDP payload exceeds MTU budget");
            if (!peers.TryGetValue(endpoint,out var peer))
            {
                if (server || peers.Count != 0) return;
                peer=new Peer {Key=new EphemeralKey(),Id=PacketCrypto.RandomBytes(16),Last=now,Created=now};
                peer.ClientPublic=peer.Key.PublicKey; peers.Add(endpoint,peer);
            }
            if (peer.Session != null)
            {
                SendWire(peer.Session.Seal(data),endpoint,World(data)); Counters.EncryptedSent++; return;
            }
            if (peer.Pending.Count >= 32) peer.Pending.Dequeue();
            peer.Pending.Enqueue((byte[])data.Clone());
            Hello(peer,endpoint,now);
        }
        private void Hello(Peer p,IPEndPoint endpoint,double now)
        {
            if (now < p.NextHello) return;
            SendWire(SecureWire.Header(10,48).Concat(p.Id).Concat(p.ClientPublic).ToArray(),endpoint,false);
            p.NextHello=now+.5;
        }
        public void Pump(double now)
        {
            foreach (var entry in peers.ToArray())
            {
                var p=entry.Value;
                // A fresh handshake is required after a maximum 1-hour session lifetime.
                if (now-p.Last > 20 || now-p.Created > 3600)
                {p.Dispose();peers.Remove(entry.Key);continue;}
                if (!server && p.Session == null) Hello(p,entry.Key,now);
            }
        }
        public void Receive(byte[] data,IPEndPoint endpoint,double now)
        {
            if (!enabled)
            {
                if (IPAddress.IsLoopback(endpoint.Address)) Deliver?.Invoke(data,endpoint);
                return;
            }
            try
            {
                if (server && SecureWire.Valid(data,10) && data.Length==54)
                {
                    var id=data.Skip(6).Take(16).ToArray(); var pub=data.Skip(22).ToArray();
                    if (peers.TryGetValue(endpoint,out var existing))
                    {
                        if (existing.Id.SequenceEqual(id) && existing.ClientPublic.SequenceEqual(pub) && now>=existing.NextHello)
                        {SendWire(existing.ServerHello,endpoint,false);existing.NextHello=now+.25;}
                        return;
                    }
                    if (now-rateStarted >= 1) {rateStarted=now;helloCount=0;}
                    if (peers.Count>=64 || ++helloCount>16) return;
                    using(var key=new EphemeralKey())
                    {
                        var keys=PacketCrypto.DeriveSessionKeys(key,pub,id,pub,key.PublicKey);
                        try
                        {
                            var p=new Peer {Id=id,ClientPublic=pub,Session=new SecureSession(id,keys,true),Last=now,Created=now,NextHello=now+.25,
                                ServerHello=SecureWire.Header(12,48).Concat(id).Concat(key.PublicKey).ToArray()};
                            peers.Add(endpoint,p);SendWire(p.ServerHello,endpoint,false); Counters.Handshakes++;
                        }
                        finally {Array.Clear(keys,0,keys.Length);}
                    }
                    return;
                }
                if (!peers.TryGetValue(endpoint,out var peer)) {Counters.MalformedRejected++;return;}
                if (!server && SecureWire.Valid(data,12) && data.Length==54)
                {
                    if (peer.Session!=null || !data.Skip(6).Take(16).SequenceEqual(peer.Id)) return;
                    var pub=data.Skip(22).ToArray();
                    var keys=PacketCrypto.DeriveSessionKeys(peer.Key,pub,peer.Id,peer.ClientPublic,pub);
                    try {peer.Session=new SecureSession(peer.Id,keys,false);}
                    finally {Array.Clear(keys,0,keys.Length);peer.Key.Dispose();peer.Key=null;}
                    peer.Last=now;Counters.Handshakes++;
                    while(peer.Pending.Count>0) Send(peer.Pending.Dequeue(),endpoint,now);
                    return;
                }
                if (peer.Session==null) {Counters.MalformedRejected++;return;}
                if (!peer.Session.Open(data,out var plain,out var reason))
                {
                    if(reason=="auth") Counters.AuthRejected++;
                    else if(reason=="replay") Counters.ReplayRejected++;
                    else Counters.MalformedRejected++;
                    return;
                }
                peer.Last=now; Counters.DecryptedReceived++; Deliver?.Invoke(plain,endpoint);
            }
            catch (ArgumentException) { Counters.MalformedRejected++; }
            catch (InvalidOperationException) { Counters.MalformedRejected++; }
        }
        public void Dispose() {foreach(var p in peers.Values)p.Dispose();peers.Clear();}
    }
}
