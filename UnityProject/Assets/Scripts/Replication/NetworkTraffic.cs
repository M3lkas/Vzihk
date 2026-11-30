namespace Vzihk.Prediction
{
    public sealed class NetworkTraffic
    {
        public long SentBytes {get;private set;}
        public long ReceivedBytes {get;private set;}
        public long SentPackets {get;private set;}
        public long ReceivedPackets {get;private set;}
        public long WorldSentBytes {get;private set;}
        public long WorldReceivedBytes {get;private set;}
        public void Sent(byte[] bytes,int length,bool world = false)
        {
            SentBytes+=length;SentPackets++;
            if(world || (bytes.Length>=4&&bytes[3]==(byte)RacePacket.World)) WorldSentBytes+=length;
        }
        public void Received(byte[] bytes)
        {
            ReceivedBytes+=bytes.Length;ReceivedPackets++;
            if(bytes.Length>=4&&bytes[3]==(byte)RacePacket.World) WorldReceivedBytes+=bytes.Length;
        }
    }
}
