using System;
using System.Linq;
using System.Text;

namespace Vzihk.Prediction
{
    public sealed class SecurityDemo
    {
        public byte[] Before, After;
        public bool KeysMatch, Decrypted, TamperRejected, ReplayRejected, HeaderRejected;
        public string Error;
        public bool Passed => Error==null && KeysMatch && Decrypted && TamperRejected && ReplayRejected && HeaderRejected;
        public static SecurityDemo Run()
        {
            var result=new SecurityDemo();
            try
            {
                using(var clientKey=new EphemeralKey()) using(var serverKey=new EphemeralKey())
                {
                    var id=PacketCrypto.RandomBytes(16);
                    var c=PacketCrypto.DeriveSessionKeys(clientKey,serverKey.PublicKey,id,clientKey.PublicKey,serverKey.PublicKey);
                    var s=PacketCrypto.DeriveSessionKeys(serverKey,clientKey.PublicKey,id,clientKey.PublicKey,serverKey.PublicKey);
                    try
                    {
                        result.KeysMatch=c.SequenceEqual(s);
                        using(var tx=new SecureSession(id,c,false)) using(var rx=new SecureSession(id,s,true))
                        {
                            result.Before=Encoding.ASCII.GetBytes("VZIHK NITRO throttle=1 lap=5");
                            result.After=tx.Seal(result.Before);
                            var tampered=(byte[])result.After.Clone();tampered[tampered.Length-1]^=1;
                            result.TamperRejected=!rx.Open(tampered,out _,out _);
                            var header=(byte[])result.After.Clone();header[4]^=1;
                            result.HeaderRejected=!rx.Open(header,out _,out _);
                            result.Decrypted=rx.Open(result.After,out var restored,out _)&&restored.SequenceEqual(result.Before);
                            result.ReplayRejected=!rx.Open(result.After,out _,out var reason)&&reason=="replay";
                        }
                    }
                    finally {Array.Clear(c,0,c.Length);Array.Clear(s,0,s.Length);}
                }
            }
            catch(Exception e) {result.Error=e.Message;}
            return result;
        }
    }
}
