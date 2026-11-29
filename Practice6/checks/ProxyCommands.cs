using System.Diagnostics;
using System.Globalization;
using Vzihk.Prediction;

static class ProxyCommands
{
    static string Value(string[] args,string flag,string fallback) => args.SkipWhile(x=>x!=flag).Skip(1).FirstOrDefault()??fallback;
    public static bool TryRun(string[] args)
    {
        if(!args.Contains("--serve")&&!args.Contains("--connect"))return false;
        int port=int.Parse(Value(args,"--port","11004"),CultureInfo.InvariantCulture);
        int seconds=int.Parse(Value(args,"--seconds",args.Contains("--serve")?"1800":"18"),CultureInfo.InvariantCulture);
        if(port<1||port>65535||seconds<1||seconds>3600)throw new ArgumentException("Invalid port/duration");
        var clock=Stopwatch.StartNew();double next=0;
        if(args.Contains("--serve"))
        {
            using var host=new RaceHost(port,true);host.Log=Console.WriteLine;
            Console.WriteLine("PROXY ORIGIN READY 127.0.0.1:"+host.Port+" AES-256-GCM; remote direct access disabled by loopback bind");
            while(clock.Elapsed.TotalSeconds<seconds)
            {
                var now=clock.Elapsed.TotalSeconds;host.Pump(now);
                if(now>=next){host.Tick(default);next+=1.0/30;}
                Thread.Sleep(1);
            }
            Console.WriteLine("ORIGIN END authenticated_packets="+host.Security.DecryptedReceived);
        }
        else
        {
            var address=Value(args,"--connect","");
            using var racer=new PredictedRacer(address,port);racer.Log=Console.WriteLine;
            bool connected=false,moved=false,nitro=false;long authenticated=0;int actors=0;
            while(clock.Elapsed.TotalSeconds<seconds)
            {
                var now=clock.Elapsed.TotalSeconds;racer.Pump(now);
                if(now>=next){racer.Tick(new RiderInput{Throttle=1,Nitro=now>3&&now<3.15});next+=1.0/30;}
                connected|=racer.Connected;moved|=racer.Authoritative.Speed>0;nitro|=racer.Authoritative.AcceptedNitro>0;
                authenticated=racer.Security.DecryptedReceived;actors=Math.Max(actors,racer.World.Actors.Count);
                Thread.Sleep(1);
            }
            var result=$"PROXY CLIENT connected={connected} moved={moved} nitro={nitro} actors={actors} authenticated_packets={authenticated}";
            Console.WriteLine(result);
            if(!connected||!moved||!nitro||actors==0||authenticated==0)throw new Exception("Proxy integration failed");
        }
        return true;
    }
}
