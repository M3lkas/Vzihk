using System;
using System.Collections.Generic;
using System.Linq;

namespace Vzihk.Prediction
{
    public enum ActorKind : byte { Barrel = 1, Nitro = 2, Bot = 3 }
    public enum ReplicationMode : byte { Baseline = 0, Optimized = 1 }
    public struct WorldActor
    {
        public ushort Id;
        public ActorKind Kind;
        public bool Active;
        public float X, Z, Yaw, Speed;
        public uint Revision;
    }
    public sealed class SpatialGrid
    {
        public const float CellSize = 16;
        private readonly Dictionary<(int,int), HashSet<ushort>> cells = new Dictionary<(int,int), HashSet<ushort>>();
        private readonly Dictionary<ushort,(int,int)> locations = new Dictionary<ushort,(int,int)>();
        private static (int,int) Cell(float x,float z) => ((int)Math.Floor(x/CellSize),(int)Math.Floor(z/CellSize));
        public void Upsert(WorldActor actor)
        {
            var next=Cell(actor.X,actor.Z);
            if(locations.TryGetValue(actor.Id,out var old))
            {
                if(old==next) return;
                cells[old].Remove(actor.Id);
            }
            if(!cells.TryGetValue(next,out var bucket)) cells[next]=bucket=new HashSet<ushort>();
            bucket.Add(actor.Id); locations[actor.Id]=next;
        }
        public HashSet<ushort> Query(float x,float z,float radius,IReadOnlyDictionary<ushort,WorldActor> actors)
        {
            var result=new HashSet<ushort>();
            var min=Cell(x-radius,z-radius);var max=Cell(x+radius,z+radius);
            for(int cx=min.Item1;cx<=max.Item1;cx++) for(int cz=min.Item2;cz<=max.Item2;cz++)
                if(cells.TryGetValue((cx,cz),out var bucket)) foreach(var id in bucket)
                {
                    var a=actors[id];var dx=a.X-x;var dz=a.Z-z;
                    if(dx*dx+dz*dz<=radius*radius) result.Add(id);
                }
            return result;
        }
    }
    public sealed class ReplicatedWorld
    {
        public const int ActorCount=80;
        private readonly Dictionary<ushort,WorldActor> actors=new Dictionary<ushort,WorldActor>();
        public IReadOnlyDictionary<ushort,WorldActor> Actors=>actors;
        public readonly SpatialGrid Grid=new SpatialGrid();
        public ReplicatedWorld()
        {
            for(int i=0;i<40;i++) Add(new WorldActor {Id=(ushort)(i+1),Kind=ActorKind.Barrel,Active=true,
                X=-8+(i%5)*4,Z=-20+(i/5)*5.5f,Revision=1});
            for(int i=0;i<24;i++)
            {
                TrackPosition(i*188f/24,out var x,out var z,out var yaw);
                Add(new WorldActor {Id=(ushort)(41+i),Kind=ActorKind.Nitro,Active=true,X=x,Z=z,Yaw=yaw,Revision=1});
            }
            for(int i=0;i<16;i++)
            {
                TrackPosition(i*188f/16,out var x,out var z,out var yaw);
                Add(new WorldActor {Id=(ushort)(65+i),Kind=ActorKind.Bot,Active=true,X=x,Z=z,Yaw=yaw,Speed=7+(i%3),Revision=1});
            }
        }
        private void Add(WorldActor actor) { actors[actor.Id]=actor;Grid.Upsert(actor); }
        public void Tick(uint tick)
        {
            for(ushort id=41;id<=80;id++)
            {
                var a=actors[id];
                if(a.Kind==ActorKind.Bot)
                {
                    TrackPosition((id-65)*188f/16+tick*MopedSimulation.TickSeconds*a.Speed,out a.X,out a.Z,out a.Yaw);
                    a.Revision++;
                }
                else
                {
                    // Deterministic pickup/respawn events wake a previously dormant object.
                    var active=((tick/150+(uint)(id-41))%5)!=0;
                    if(active==a.Active) continue;
                    a.Active=active;a.Revision++;
                }
                Add(a);
            }
        }
        public void SetActor(WorldActor actor)
        {
            if(!actors.ContainsKey(actor.Id)) throw new ArgumentOutOfRangeException(nameof(actor));
            var old=actors[actor.Id];actor.Revision=old.Revision+1;Add(actor);
        }
        public static void TrackPosition(float distance,out float x,out float z,out float yaw)
        {
            distance=(distance%188+188)%188;
            if(distance<35) {x=-17.5f+distance;z=-29.5f;yaw=(float)Math.PI/2;}
            else if(distance<94) {x=17.5f;z=-29.5f+distance-35;yaw=0;}
            else if(distance<129) {x=17.5f-(distance-94);z=29.5f;yaw=-(float)Math.PI/2;}
            else {x=-17.5f;z=29.5f-(distance-129);yaw=(float)Math.PI;}
        }
    }
}
