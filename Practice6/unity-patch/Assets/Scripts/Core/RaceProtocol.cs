using System;
using System.Collections.Generic;
using System.IO;

namespace Vzihk.Prediction
{
    public enum RacePacket : byte { Join = 1, Welcome, Input, Snapshot, Ping, Pong, Leave, World, WorldAck, ReplicationConfig }
    public struct RiderSnapshot
    {
        public byte Id;
        public uint AcknowledgedInput;
        public MopedState State;
    }

    // Separate v6 race protocol; the .NET 10 console projects from PR1-3 remain independent.
    public static class RaceProtocol
    {
        public const byte Version = 6;
        public const int MaxInputs = 48, MaxPlayers = 4;
        public static byte[] Encode(RacePacket type, Action<Writer> payload)
        {
            var w = new Writer(); payload(w);
            var p = w.Bytes.ToArray();
            var h = new Writer(); h.U16(0x565a); h.U8(Version); h.U8((byte)type); h.U16((ushort)p.Length);
            h.Bytes.AddRange(p); return h.Bytes.ToArray();
        }
        public static Reader Decode(byte[] bytes, out RacePacket type)
        {
            if (bytes.Length < 6 || bytes.Length > 1200) throw new FormatException("Invalid datagram size");
            var r = new Reader(bytes);
            if (r.U16() != 0x565a || r.U8() != Version) throw new FormatException("Wrong protocol");
            type = (RacePacket)r.U8();
            if (type < RacePacket.Join || type > RacePacket.ReplicationConfig || r.U16() != bytes.Length - 6)
                throw new FormatException("Invalid type or payload length");
            return r;
        }
        public static void WriteInput(Writer w, RiderInput i)
        {
            w.U32(i.Sequence); w.U8(unchecked((byte)i.Throttle)); w.U8(unchecked((byte)i.Steering)); w.U8(i.Nitro ? (byte)1 : (byte)0);
        }
        public static RiderInput ReadInput(Reader r)
        {
            var input = new RiderInput { Sequence = r.U32(), Throttle = unchecked((sbyte)r.U8()), Steering = unchecked((sbyte)r.U8()) };
            var flag = r.U8();
            if (input.Sequence == 0 || input.Throttle < -1 || input.Throttle > 1 || input.Steering < -1 || input.Steering > 1 || flag > 1)
                throw new FormatException("Invalid driving input");
            input.Nitro = flag == 1; return input;
        }
        public static void WriteRider(Writer w, RiderSnapshot rider)
        {
            w.U8(rider.Id); w.U32(rider.AcknowledgedInput);
            var s = rider.State;
            w.Float(s.X); w.Float(s.Z); w.Float(s.Yaw); w.Float(s.Speed); w.Float(s.Energy);
            w.U16(s.BoostTicks); w.U16(s.CooldownTicks); w.U8(s.Checkpoint); w.U64(s.Laps);
            w.U32(s.AcceptedNitro); w.U32(s.RejectedNitro);
        }
        public static RiderSnapshot ReadRider(Reader r)
        {
            var rider = new RiderSnapshot { Id = r.U8(), AcknowledgedInput = r.U32() };
            rider.State = new MopedState { X = r.Float(), Z = r.Float(), Yaw = r.Float(), Speed = r.Float(), Energy = r.Float(),
                BoostTicks = r.U16(), CooldownTicks = r.U16(), Checkpoint = r.U8(), Laps = r.U64(), AcceptedNitro = r.U32(), RejectedNitro = r.U32() };
            if (rider.Id < 1 || rider.Id > MaxPlayers || rider.State.Checkpoint > 3)
                throw new FormatException("Invalid rider state");
            return rider;
        }
        public sealed class Writer
        {
            public readonly List<byte> Bytes = new List<byte>();
            public void U8(byte v) { Bytes.Add(v); }
            public void U16(ushort v) { U8((byte)(v >> 8)); U8((byte)v); }
            public void U32(uint v) { U16((ushort)(v >> 16)); U16((ushort)v); }
            public void U64(ulong v) { U32((uint)(v >> 32)); U32((uint)v); }
            public void Float(float v) { U32(unchecked((uint)BitConverter.ToInt32(BitConverter.GetBytes(v), 0))); }
        }
        public sealed class Reader
        {
            private readonly byte[] bytes; private int offset;
            public Reader(byte[] bytes) { this.bytes = bytes; }
            public byte U8() { if (offset >= bytes.Length) throw new FormatException("Truncated packet"); return bytes[offset++]; }
            public ushort U16() { return (ushort)(U8() << 8 | U8()); }
            public uint U32() { return (uint)U16() << 16 | U16(); }
            public ulong U64() { return (ulong)U32() << 32 | U32(); }
            public float Float()
            {
                var f = BitConverter.ToSingle(BitConverter.GetBytes(U32()), 0);
                if (float.IsNaN(f) || float.IsInfinity(f)) throw new FormatException("Non-finite value"); return f;
            }
            public void End() { if (offset != bytes.Length) throw new FormatException("Trailing packet data"); }
        }
    }
}
