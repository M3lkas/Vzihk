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
            public double Due; public byte[] Data; public IPEndPoint Endpoint; public bool Outgoing;
        }
        private readonly UdpClient socket;
        private readonly Random random = new Random();
        private readonly List<Queued> queued = new List<Queued>();
        public int DelayMs { get; private set; }
        public int JitterMs { get; private set; }
        public int LossPercent { get; private set; }
        public int Dropped { get; private set; }
        public Action<byte[], IPEndPoint> Received;
        public Action<string> Error;
        private bool disposed;

        public SimulatedUdp(int listenPort = 0)
        {
            socket = new UdpClient(new IPEndPoint(IPAddress.Any, listenPort));
            socket.Client.Blocking = false;
        }
        public void Profile(int delayMs, int jitterMs, int lossPercent)
        {
            DelayMs = Math.Max(0, Math.Min(1000, delayMs));
            JitterMs = Math.Max(0, Math.Min(500, jitterMs));
            LossPercent = Math.Max(0, Math.Min(50, lossPercent));
        }
        public void Send(byte[] bytes, IPEndPoint endpoint, double now) { Enqueue(bytes, endpoint, now, true); }
        private void Enqueue(byte[] data, IPEndPoint endpoint, double now, bool outgoing)
        {
            if (random.NextDouble() * 100 < LossPercent || queued.Count >= 4096) { Dropped++; return; }
            var ms = Math.Max(0, DelayMs + (random.NextDouble() * 2 - 1) * JitterMs);
            queued.Add(new Queued { Due = now + ms / 1000, Data = data, Endpoint = endpoint, Outgoing = outgoing });
        }
        public void Pump(double now)
        {
            if (disposed) return;
            try
            {
                for (int n = 0; n < 128 && socket.Available > 0; n++)
                {
                    var endpoint = new IPEndPoint(IPAddress.Any, 0);
                    var data = socket.Receive(ref endpoint);
                    Enqueue(data, endpoint, now, false);
                }
                var ready = new List<Queued>();
                for (int i = queued.Count - 1; i >= 0; i--)
                    if (queued[i].Due <= now) { ready.Add(queued[i]); queued.RemoveAt(i); }
                ready.Sort((a, b) => a.Due.CompareTo(b.Due));
                foreach (var q in ready)
                {
                    if (q.Outgoing) socket.Send(q.Data, q.Data.Length, q.Endpoint);
                    else Received?.Invoke(q.Data, q.Endpoint);
                }
            }
            catch (SocketException ex)
            {
                if (ex.SocketErrorCode != SocketError.WouldBlock) Error?.Invoke(ex.Message);
            }
        }
        public void Dispose() { if (disposed) return; disposed = true; queued.Clear(); socket.Close(); }
    }
}
