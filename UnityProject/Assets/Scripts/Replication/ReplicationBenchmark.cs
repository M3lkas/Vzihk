using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Vzihk.Prediction
{
    public sealed class TrafficSample
    {
        public string Mode;
        public int Second;
        public double Seconds;
        public long Bytes,WorldBytes,Packets;
        public long[] KindBytes;
        public double Kbps=>Bytes/Seconds/1024;
    }
    // Actual UDP sockets and the same RaceHost/PredictedRacer used by the game. No synthetic byte estimates.
    public sealed class ReplicationBenchmark : IDisposable
    {
        public const int Clients=2;
        public const int SampleSeconds=10;
        private RaceHost server;
        private PredictedRacer[] clients;
        private int phase;
        private double phaseStarted,warmStarted=-1,lastUpdate,lastSample;
        private float accumulator;
        private long beforeBytes,beforeWorld,beforePackets;
        private long[] beforeKinds;
        private int second;
        private bool measuring;
        public string Status {get;private set;}="Готов к замеру";
        public bool Running {get;private set;}
        public bool Completed {get;private set;}
        public string Error {get;private set;}
        public List<TrafficSample> Samples {get;}=new List<TrafficSample>();
        public PredictedRacer Preview=>clients!=null?clients[0]:null;
        public double LastKbps {get;private set;}
        public double BaselineKbps=>Average("baseline");
        public double OptimizedKbps=>Average("optimized");
        public double ReductionPercent=>BaselineKbps>0?100*(1-OptimizedKbps/BaselineKbps):0;
        public double Progress=>Completed?1:(phase+(warmStarted<0?0:second/(double)SampleSeconds))/2;
        public Action<string> Log;
        public void Start(double now)
        {
            DisposePhase();Samples.Clear();Completed=false;Error=null;Running=true;phase=0;StartPhase(now);
        }
        private void StartPhase(double now)
        {
            DisposePhase();server=new RaceHost(0);
            clients=new[] {new PredictedRacer("127.0.0.1",server.Port),new PredictedRacer("127.0.0.1",server.Port)};
            foreach(var c in clients) c.SetReplicationMode(phase==0?ReplicationMode.Baseline:ReplicationMode.Optimized);
            phaseStarted=lastUpdate=now;warmStarted=-1;accumulator=0;second=0;measuring=false;
            Status=phase==0?"До оптимизации: подключение двух клиентов":"После оптимизации: подключение двух клиентов";
        }
        public void Update(double now)
        {
            if(!Running) return;
            try
            {
                var elapsed=Math.Max(0,Math.Min(.2,now-lastUpdate));lastUpdate=now;
                server.Pump(now);foreach(var c in clients)c.Pump(now);
                accumulator+=(float)elapsed;
                while(accumulator>=MopedSimulation.TickSeconds)
                {
                    accumulator-=MopedSimulation.TickSeconds;
                    server.Tick(default);
                    // Identical workload in both phases: two stationary clients observing the same 80-actor world.
                    foreach(var c in clients)c.Tick(default);
                }
                server.Pump(now);foreach(var c in clients)c.Pump(now);
                if(clients.Any(c=>!c.Connected || c.World.Epoch==0 || c.World.Mode!=(phase==0?ReplicationMode.Baseline:ReplicationMode.Optimized)))
                {
                    if(now-phaseStarted>8) throw new InvalidOperationException("Локальные UDP-клиенты не подключились");
                    return;
                }
                if(warmStarted<0) warmStarted=now;
                if(now-warmStarted<2) {Status="Прогрев сцены: 80 объектов, 2 клиента";return;}
                if(!measuring)
                {
                    measuring=true;SnapshotCounters(now);Log?.Invoke("MEASURE START "+(phase==0?"baseline":"optimized"));return;
                }
                Status=(phase==0?"До оптимизации":"После оптимизации")+": "+second+" / "+SampleSeconds+" с";
                if(now-lastSample<1) return;
                var kinds=server.ActorBytesByKind;
                var sample=new TrafficSample {Mode=phase==0?"baseline":"optimized",Second=++second,Seconds=now-lastSample,
                    Bytes=server.Traffic.SentBytes-beforeBytes,WorldBytes=server.Traffic.WorldSentBytes-beforeWorld,
                    Packets=server.Traffic.SentPackets-beforePackets,KindBytes=kinds.Select((value,i)=>value-beforeKinds[i]).ToArray()};
                Samples.Add(sample);LastKbps=sample.Kbps;SnapshotCounters(now);
                Log?.Invoke("SAMPLE "+sample.Mode+" "+sample.Second+" "+sample.Kbps.ToString("F3",CultureInfo.InvariantCulture)+" KiB/s");
                if(second<SampleSeconds) return;
                if(phase==0) {phase=1;StartPhase(now);return;}
                Running=false;Completed=true;Status="Замер завершён";
                Log?.Invoke("RESULT baseline="+BaselineKbps.ToString("F3",CultureInfo.InvariantCulture)+" optimized="+OptimizedKbps.ToString("F3",CultureInfo.InvariantCulture)+" reduction="+ReductionPercent.ToString("F1",CultureInfo.InvariantCulture));
            }
            catch(Exception ex) {Error=ex.Message;Status="Ошибка замера: "+Error;Running=false;DisposePhase();}
        }
        private void SnapshotCounters(double now)
        {
            lastSample=now;beforeBytes=server.Traffic.SentBytes;beforeWorld=server.Traffic.WorldSentBytes;
            beforePackets=server.Traffic.SentPackets;beforeKinds=server.ActorBytesByKind;
        }
        private double Average(string mode)
        {
            var rows=Samples.Where(s=>s.Mode==mode).ToArray();
            return rows.Length==0?0:rows.Sum(s=>s.Bytes)/rows.Sum(s=>s.Seconds)/1024;
        }
        public void Save(string folder)
        {
            if(!Completed) throw new InvalidOperationException("Сначала завершите оба этапа замера");
            Directory.CreateDirectory(folder);
            using(var file=new StreamWriter(Path.Combine(folder,"replication_samples.csv")))
            {
                file.WriteLine("mode,second,duration_s,clients,actors,server_udp_bytes,world_udp_bytes,packets,server_kib_s,barrel_state_bytes,nitro_state_bytes,bot_state_bytes");
                foreach(var s in Samples) file.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0},{1},{2:F6},2,80,{3},{4},{5},{6:F6},{7},{8},{9}",s.Mode,s.Second,s.Seconds,s.Bytes,s.WorldBytes,s.Packets,s.Kbps,s.KindBytes[1],s.KindBytes[2],s.KindBytes[3]));
            }
            using(var file=new StreamWriter(Path.Combine(folder,"replication_summary.csv")))
            {
                file.WriteLine("mode,clients,actors,duration_s,total_server_udp_bytes,world_udp_bytes,server_kib_s,world_kib_s,packets_per_s");
                foreach(var mode in new[]{"baseline","optimized"})
                {
                    var rows=Samples.Where(s=>s.Mode==mode).ToArray();var seconds=rows.Sum(s=>s.Seconds);
                    file.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},2,80,{1:F6},{2},{3},{4:F6},{5:F6},{6:F3}",
                        mode,seconds,rows.Sum(s=>s.Bytes),rows.Sum(s=>s.WorldBytes),rows.Sum(s=>s.Bytes)/seconds/1024,
                        rows.Sum(s=>s.WorldBytes)/seconds/1024,rows.Sum(s=>s.Packets)/seconds));
                }
            }
            File.WriteAllText(Path.Combine(folder,"measurement_conditions.txt"),
                "Actual IPv4 loopback UDP; two clients; 80 actors (40 barrels, 24 nitro pickups, 16 moving moped bots).\n"+
                "Each phase creates a fresh server and clients with the same deterministic scene and zero player input.\n"+
                "No network impairment; 30 Hz player simulation; 10 Hz actor replication in BOTH modes.\n"+
                "Two-second warm-up after both clients connect; ten one-second samples per phase.\n"+
                "Counters include successful UDP payload sends; IP/UDP link headers are excluded. 1 KiB=1024 bytes.\n"+
                "Baseline: all actors to every client, full floats. Optimized: 30m grid relevance, acknowledged dormancy/dirty state, centimetre quantization.\n"+
                "Per-kind byte columns count serialized actor records; packet headers are counted in total traffic, not assigned to actor kinds.\n"+
                "This is a custom Unity replication implementation, not Unreal Replication Graph or Unreal Network Profiler.\n");
        }
        private void DisposePhase()
        {
            if(clients!=null)foreach(var c in clients)c.Dispose();clients=null;
            server?.Dispose();server=null;
        }
        public void Dispose() {Running=false;DisposePhase();}
    }
}
