using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace Vzihk.Prediction
{
    // Delays/drops both directions on the CLIENT only: 100 ms one-way gives about 200 ms RTT.
    public sealed class SimulatedUdp : IDisposable
    {
        private sealed class Queued
        {
            public double Due; public byte[] Data; public IPEndPoint Endpoint; public bool Outgoing, World;
        }
        private readonly UdpClient socket;
        private readonly SecureDatagrams security;
        public SecurityCounters Security => security.Counters;
        private readonly Random random = new Random();
        private readonly List<Queued> queued = new List<Queued>();
        public int DelayMs { get; private set; }
        public int JitterMs { get; private set; }
        public int LossPercent { get; private set; }
        public int Dropped { get; private set; }
        public Action<byte[], IPEndPoint> Received;
        // Optional local diagnostic hook. Never enabled by the normal game UI.
        public Action<bool, byte[], IPEndPoint> DatagramObserved;
        public Action<string> Error;
        private bool disposed;
        public NetworkTraffic Traffic {get;} = new NetworkTraffic();
        public int LocalPort => ((IPEndPoint)socket.Client.LocalEndPoint).Port;

        public SimulatedUdp(int listenPort = 0, bool isServer = false, bool encryption = true, IPAddress bindAddress = null)
        {
            socket = new UdpClient(new IPEndPoint(bindAddress ?? IPAddress.Any, listenPort));
            socket.Client.Blocking = false;
            security = new SecureDatagrams(isServer, encryption);
            security.SendWire = (data,endpoint,world) => Enqueue(data,endpoint,currentTime,true,world);
            security.Deliver = (data,endpoint) => Received?.Invoke(data,endpoint);
        }
        public void Profile(int delayMs, int jitterMs, int lossPercent)
        {
            DelayMs = Math.Max(0, Math.Min(1000, delayMs));
            JitterMs = Math.Max(0, Math.Min(500, jitterMs));
            LossPercent = Math.Max(0, Math.Min(50, lossPercent));
        }
        private double currentTime;
        public void Send(byte[] bytes, IPEndPoint endpoint, double now) { currentTime=now; security.Send(bytes,endpoint,now); }
        private void Enqueue(byte[] data, IPEndPoint endpoint, double now, bool outgoing, bool world = false)
        {
            if (random.NextDouble() * 100 < LossPercent || queued.Count >= 4096) { Dropped++; return; }
            var ms = Math.Max(0, DelayMs + (random.NextDouble() * 2 - 1) * JitterMs);
            queued.Add(new Queued { Due = now + ms / 1000, Data = data, Endpoint = endpoint, Outgoing = outgoing, World = world });
        }
        public void Pump(double now)
        {
            if (disposed) return;
            currentTime=now; security.Pump(now);
            try
            {
                for (int n = 0; n < 128 && socket.Available > 0; n++)
                {
                    var endpoint = new IPEndPoint(IPAddress.Any, 0);
                    var data = socket.Receive(ref endpoint);
                    DatagramObserved?.Invoke(false, data, endpoint);
                    Traffic.Received(data);
                    Enqueue(data, endpoint, now, false);
                }
                var ready = new List<Queued>();
                for (int i = queued.Count - 1; i >= 0; i--)
                    if (queued[i].Due <= now) { ready.Add(queued[i]); queued.RemoveAt(i); }
                ready.Sort((a, b) => a.Due.CompareTo(b.Due));
                foreach (var q in ready)
                {
                    if (q.Outgoing)
                    {
                        var sent=socket.Send(q.Data, q.Data.Length, q.Endpoint);
                        DatagramObserved?.Invoke(true, q.Data, q.Endpoint);
                        Traffic.Sent(q.Data,sent,q.World);
                    }
                    else security.Receive(q.Data, q.Endpoint, now);
                }
            }
            catch (SocketException ex)
            {
                if (ex.SocketErrorCode != SocketError.WouldBlock) Error?.Invoke(ex.Message);
            }
        }
        public void Dispose() { if (disposed) return; disposed = true; queued.Clear(); security.Dispose(); socket.Close(); }
    }
}
