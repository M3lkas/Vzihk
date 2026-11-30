using System;
using System.Collections.Generic;
using System.Linq;

namespace Vzihk.Prediction
{
    public struct ActorUpdate
    {
        public ushort Id; public uint Version; public bool Remove; public WorldActor Actor;
    }
    public struct ReplicationStats
    {
        public ushort Total,Relevant,Dormant,Dirty;
    }
    public sealed class WorldReplicator
    {
        private sealed class Track
        {
            public uint ActorRevision,Acknowledged;
            public bool Visible;
            public double LastSent=double.NegativeInfinity;
            public ActorUpdate Update;
        }
        private readonly Dictionary<ushort,Track> tracks=new Dictionary<ushort,Track>();
        private readonly Dictionary<uint,ActorUpdate[]> frames=new Dictionary<uint,ActorUpdate[]>();
        private readonly Queue<uint> order=new Queue<uint>();
        private uint version,frame;
        public uint Epoch {get;private set;}=1;
        public ReplicationMode Mode {get;private set;}=ReplicationMode.Optimized;
        public ReplicationStats Stats {get;private set;}
        public long[] SerializedByKind {get;}=new long[4];
        public void SetMode(ReplicationMode mode)
        {
            if(mode==Mode) return;
            Mode=mode;Epoch++;tracks.Clear();frames.Clear();order.Clear();
        }
        public List<ActorUpdate> Collect(ReplicatedWorld world,float x,float z,double now)
        {
            var visible=Mode==ReplicationMode.Baseline?new HashSet<ushort>(world.Actors.Keys):world.Grid.Query(x,z,30,world.Actors);
            ushort dormant=0,dirty=0;
            var due=new List<ActorUpdate>();
            foreach(var actor in world.Actors.Values.OrderBy(a=>a.Id))
            {
                var isVisible=visible.Contains(actor.Id);
                if(!tracks.TryGetValue(actor.Id,out var t))
                {
                    if(!isVisible) continue;
                    tracks[actor.Id]=t=new Track();
                }
                var changed=t.Visible!=isVisible || (isVisible && t.ActorRevision!=actor.Revision);
                if(changed || (isVisible && Mode==ReplicationMode.Baseline))
                {
                    t.Visible=isVisible;t.ActorRevision=actor.Revision;
                    t.Update=new ActorUpdate {Id=actor.Id,Version=++version,Remove=!isVisible,Actor=actor};
                    t.LastSent=double.NegativeInfinity;
                }
                if(!isVisible && t.Update.Version==0) continue;
                if(t.Acknowledged>=t.Update.Version)
                {
                    if(isVisible && actor.Kind!=ActorKind.Bot) dormant++;
                    continue;
                }
                dirty++;
                if(now-t.LastSent<.3) continue;
                due.Add(t.Update);t.LastSent=now;
            }
            Stats=new ReplicationStats {Total=(ushort)world.Actors.Count,Relevant=(ushort)visible.Count,Dormant=dormant,Dirty=dirty};
            return due;
        }
        public uint RegisterFrame(ActorUpdate[] updates)
        {
            var id=++frame;frames[id]=updates;order.Enqueue(id);
            while(order.Count>512) frames.Remove(order.Dequeue());
            foreach(var u in updates) if(!u.Remove)
                SerializedByKind[(int)u.Actor.Kind]+=Mode==ReplicationMode.Baseline?25:17;
            return id;
        }
        public void Acknowledge(uint id,uint epoch)
        {
            if(epoch!=Epoch || !frames.TryGetValue(id,out var updates)) return;
            frames.Remove(id);
            foreach(var u in updates) if(tracks.TryGetValue(u.Id,out var t))
                t.Acknowledged=Math.Max(t.Acknowledged,u.Version);
        }
    }
    public sealed class WorldReplica
    {
        private readonly Dictionary<ushort,WorldActor> actors=new Dictionary<ushort,WorldActor>();
        private readonly Dictionary<ushort,uint> versions=new Dictionary<ushort,uint>();
        public IReadOnlyDictionary<ushort,WorldActor> Actors=>actors;
        public uint Epoch {get;private set;}
        public ReplicationMode Mode {get;private set;}=ReplicationMode.Optimized;
        public ReplicationStats Stats {get;private set;}
        public long AppliedUpdates {get;private set;}
        public void Apply(uint epoch,ReplicationMode mode,ReplicationStats stats,IEnumerable<ActorUpdate> updates)
        {
            if(epoch<Epoch) return;
            if(epoch>Epoch) {Epoch=epoch;actors.Clear();versions.Clear();}
            Mode=mode;Stats=stats;
            foreach(var u in updates)
            {
                if(versions.TryGetValue(u.Id,out var previous) && previous>=u.Version) continue;
                versions[u.Id]=u.Version;
                if(u.Remove) actors.Remove(u.Id); else actors[u.Id]=u.Actor;
                AppliedUpdates++;
            }
        }
    }
    public static class WorldWire
    {
        public const int BatchSize=40;
        public static byte[] Encode(ulong token,uint frame,uint epoch,uint tick,ReplicationMode mode,ReplicationStats stats,ActorUpdate[] updates)
        {
            return RaceProtocol.Encode(RacePacket.World,w=>{
                w.U64(token);w.U32(frame);w.U32(epoch);w.U32(tick);w.U8((byte)mode);
                w.U16(stats.Total);w.U16(stats.Relevant);w.U16(stats.Dormant);w.U16(stats.Dirty);w.U8((byte)updates.Length);
                foreach(var u in updates)
                {
                    w.U8(u.Remove?(byte)2:(byte)1);w.U16(u.Id);w.U32(u.Version);
                    if(u.Remove) continue;
                    var a=u.Actor;w.U8((byte)a.Kind);w.U8(a.Active?(byte)1:(byte)0);
                    if(mode==ReplicationMode.Baseline) {w.Float(a.X);w.Float(a.Z);w.Float(a.Yaw);w.Float(a.Speed);}
                    else
                    {
                        w.U16(unchecked((ushort)QuantizePosition(a.X)));w.U16(unchecked((ushort)QuantizePosition(a.Z)));
                        var yaw=(a.Yaw%(2*Math.PI)+2*Math.PI)%(2*Math.PI);
                        w.U16((ushort)Math.Round(yaw/(2*Math.PI)*ushort.MaxValue));
                        w.U16((ushort)Math.Round(Math.Max(0,Math.Min(655.35,a.Speed))*100));
                    }
                }
            });
        }
        public static short QuantizePosition(float value)
        {
            if(float.IsNaN(value)||float.IsInfinity(value)||value< -327.68f||value>327.67f) throw new ArgumentOutOfRangeException(nameof(value));
            return (short)Math.Round(value*100);
        }
        public static ActorUpdate[] Read(RaceProtocol.Reader r,ReplicationMode mode,int count)
        {
            if(count<0||count>BatchSize) throw new FormatException("Invalid actor count");
            var result=new ActorUpdate[count];var ids=new HashSet<ushort>();
            for(int i=0;i<count;i++)
            {
                var op=r.U8();var id=r.U16();var v=r.U32();
                if((op!=1&&op!=2)||id<1||id>ReplicatedWorld.ActorCount||v==0||!ids.Add(id)) throw new FormatException("Invalid actor update");
                var u=new ActorUpdate {Id=id,Version=v,Remove=op==2};
                if(!u.Remove)
                {
                    var a=new WorldActor {Id=id,Revision=v,Kind=(ActorKind)r.U8()};var active=r.U8();
                    if(a.Kind<ActorKind.Barrel||a.Kind>ActorKind.Bot||active>1) throw new FormatException("Invalid actor type");
                    a.Active=active==1;
                    if(mode==ReplicationMode.Baseline) {a.X=r.Float();a.Z=r.Float();a.Yaw=r.Float();a.Speed=r.Float();}
                    else {a.X=unchecked((short)r.U16())/100f;a.Z=unchecked((short)r.U16())/100f;a.Yaw=r.U16()/(float)ushort.MaxValue*(float)(2*Math.PI);a.Speed=r.U16()/100f;}
                    if(Math.Abs(a.X)>328||Math.Abs(a.Z)>328||a.Speed<0||a.Speed>656) throw new FormatException("Invalid actor values");
                    u.Actor=a;
                }
                result[i]=u;
            }
            return result;
        }
    }
}
