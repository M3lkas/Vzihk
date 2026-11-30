using System;
using System.Linq;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Vzihk.Prediction
{
    // Portable managed primitives: same library on Unity Mono/macOS/Windows and in the tests.
    public sealed class EphemeralKey : IDisposable
    {
        private readonly byte[] secret = new byte[32];
        public byte[] PublicKey { get; }
        public EphemeralKey()
        {
            var key = new X25519PrivateKeyParameters(new SecureRandom());
            key.Encode(secret, 0); PublicKey = key.GeneratePublicKey().GetEncoded();
        }
        public byte[] Agree(byte[] peer)
        {
            if (peer == null || peer.Length != 32) throw new ArgumentException("Invalid X25519 key");
            var shared = new byte[32];
            new X25519PrivateKeyParameters(secret, 0).GenerateSecret(new X25519PublicKeyParameters(peer, 0), shared, 0);
            return shared;
        }
        public void Dispose() { Array.Clear(secret, 0, secret.Length); }
    }

    public static class PacketCrypto
    {
        public const int NonceSize = 12, TagSize = 16;
        public static byte[] RandomBytes(int size) { var b = new byte[size]; new SecureRandom().NextBytes(b); return b; }
        public static byte[] DeriveSessionKeys(EphemeralKey mine, byte[] peer, byte[] id, byte[] clientPublic, byte[] serverPublic)
        {
            var shared = mine.Agree(peer);
            try
            {
                var info = Encoding.ASCII.GetBytes("vzihk-secure-udp-v1").Concat(clientPublic).Concat(serverPublic).ToArray();
                var hkdf = new HkdfBytesGenerator(new Sha256Digest());
                hkdf.Init(new HkdfParameters(shared, id, info));
                var keys = new byte[64]; hkdf.GenerateBytes(keys, 0, keys.Length); return keys;
            }
            finally { Array.Clear(shared, 0, shared.Length); }
        }
        public static byte[] Nonce(ulong counter)
        {
            if (counter == 0) throw new ArgumentOutOfRangeException(nameof(counter));
            var n = new byte[12];
            for (int i = 0; i < 8; i++) n[11-i] = (byte)(counter >> (8*i));
            return n;
        }
        // Result: nonce[12] || ciphertext[N] || GCM tag[16]. Header MUST be finalized before this call.
        public static byte[] EncryptAES(byte[] key, ulong counter, byte[] plain, byte[] aad)
        {
            if (key == null || key.Length != 32 || plain == null || aad == null) throw new ArgumentException("Invalid AES arguments");
            var nonce = Nonce(counter);
            var cipher = new GcmBlockCipher(new AesEngine());
            cipher.Init(true, new AeadParameters(new KeyParameter(key), 128, nonce, aad));
            var result = new byte[NonceSize + cipher.GetOutputSize(plain.Length)];
            Array.Copy(nonce, result, NonceSize);
            int count = cipher.ProcessBytes(plain, 0, plain.Length, result, NonceSize);
            cipher.DoFinal(result, NonceSize + count); return result;
        }
        public static bool DecryptAES(byte[] key, byte[] packet, byte[] aad, out byte[] plain)
        {
            plain = null;
            if (key == null || key.Length != 32 || packet == null || packet.Length < NonceSize + TagSize || aad == null) return false;
            var cipher = new GcmBlockCipher(new AesEngine());
            cipher.Init(false, new AeadParameters(new KeyParameter(key), 128, packet.Take(NonceSize).ToArray(), aad));
            var output = new byte[cipher.GetOutputSize(packet.Length-NonceSize)];
            try
            {
                int count = cipher.ProcessBytes(packet, NonceSize, packet.Length-NonceSize, output, 0);
                count += cipher.DoFinal(output, count);
                plain = output.Take(count).ToArray(); return true;
            }
            catch (InvalidCipherTextException) { return false; }
            finally { Array.Clear(output, 0, output.Length); }
        }
    }

    // A 64-packet receive window permits network reordering but rejects duplicate/old packets.
    public sealed class ReplayWindow
    {
        private ulong highest, bits;
        public bool CanAccept(ulong n) => n != 0 && (n > highest || (highest-n < 64 && (bits & (1UL << (int)(highest-n))) == 0));
        public void Commit(ulong n)
        {
            if (!CanAccept(n)) throw new InvalidOperationException("Replay");
            if (n > highest)
            {
                var gap = n-highest; bits = gap >= 64 ? 1 : (bits << (int)gap) | 1; highest = n;
            }
            else bits |= 1UL << (int)(highest-n);
        }
    }

    public sealed class SecureSession : IDisposable
    {
        public readonly byte[] Id;
        private readonly byte[] sendKey, receiveKey;
        private ulong counter;
        private readonly ReplayWindow replay = new ReplayWindow();
        public SecureSession(byte[] id, byte[] keys, bool server)
        {
            Id = (byte[])id.Clone();
            sendKey = keys.Skip(server ? 32 : 0).Take(32).ToArray();
            receiveKey = keys.Skip(server ? 0 : 32).Take(32).ToArray();
        }
        public byte[] Seal(byte[] plain)
        {
            if (counter == ulong.MaxValue) throw new InvalidOperationException("Reconnect before nonce exhaustion");
            var header = SecureWire.Header(11, 16 + 28 + plain.Length).Concat(Id).ToArray();
            return header.Concat(PacketCrypto.EncryptAES(sendKey, ++counter, plain, header)).ToArray();
        }
        public bool Open(byte[] packet, out byte[] plain, out string reason)
        {
            plain = null; reason = "malformed";
            if (!SecureWire.Valid(packet, 11) || packet.Length < 50 || !packet.Skip(6).Take(16).SequenceEqual(Id)) return false;
            for (int i = 22; i < 26; i++) if (packet[i] != 0) return false;
            ulong n = 0; for (int i = 26; i < 34; i++) n = (n << 8) | packet[i];
            if (!replay.CanAccept(n)) { reason = "replay"; return false; }
            if (!PacketCrypto.DecryptAES(receiveKey, packet.Skip(22).ToArray(), packet.Take(22).ToArray(), out plain))
            { reason = "auth"; return false; }
            // Commit only after authentication: a forged high counter must not poison the window.
            replay.Commit(n); reason = null; return true;
        }
        public void Dispose() { Array.Clear(sendKey,0,32); Array.Clear(receiveKey,0,32); }
    }

    public static class SecureWire
    {
        public static byte[] Header(byte type, int payload)
        {
            if (payload < 0 || payload > 1194) throw new ArgumentOutOfRangeException(nameof(payload));
            return new byte[] { 0x56, 0x55, 1, type, (byte)(payload >> 8), (byte)payload };
        }
        public static bool Valid(byte[] b, byte type) => b != null && b.Length >= 6 && b.Length <= 1200 &&
            b[0] == 0x56 && b[1] == 0x55 && b[2] == 1 && b[3] == type && ((b[4] << 8) | b[5]) == b.Length-6;
    }
}
