using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Vzihk.Prediction
{
    public sealed partial class PredictionDemo
    {
        private ReplicationBenchmark replicationBenchmark;
        private bool replicationPanel,replicationSaved;
        private string replicationOutput,replicationSavedPath;
        private readonly ReplicatedWorld previewWorld=new ReplicatedWorld();
        private uint previewTick;
        private readonly Dictionary<ushort,Transform> worldVisuals=new Dictionary<ushort,Transform>();
        private double replicationRateTime;
        private long replicationRateBytes;
        private NetworkTraffic replicationRateSource;
        private double replicationLiveRate;
        private Material barrelMaterial,nitroMaterial;

        private void ToggleReplicationMode()
        {
            if(client==null) return;
            client.SetReplicationMode(client.RequestedMode==ReplicationMode.Baseline?ReplicationMode.Optimized:ReplicationMode.Baseline);
        }
        private void OpenReplicationLab(bool start)
        {
            Disconnect();replicationBenchmark?.Dispose();replicationBenchmark=new ReplicationBenchmark();
            replicationBenchmark.Log=message=>Debug.Log("VZ REPLICATION "+message);
            replicationPanel=true;replicationSaved=false;replicationSavedPath=null;ClearWorldVisuals();
            chaseCamera.transform.position=new Vector3(36,47,-52);chaseCamera.transform.LookAt(Vector3.zero);
            if(start) replicationBenchmark.Start(Time.realtimeSinceStartupAsDouble);
        }
        private void CloseReplicationLab()
        {
            replicationBenchmark?.Dispose();replicationBenchmark=null;replicationPanel=false;ClearWorldVisuals();
        }
        private void UpdateReplication(double now)
        {
            if(replicationBenchmark!=null)
            {
                replicationBenchmark.Update(now);
                if(replicationBenchmark.Completed && !replicationSaved)
                {
                    try
                    {
                        replicationSavedPath=string.IsNullOrWhiteSpace(replicationOutput)?
                            Path.Combine(Application.persistentDataPath,"ReplicationProfiles",DateTime.Now.ToString("yyyyMMdd-HHmmss")):replicationOutput;
                        replicationBenchmark.Save(replicationSavedPath);replicationSaved=true;
                        Debug.Log("VZ REPLICATION SAVED "+replicationSavedPath);
                    }
                    catch(Exception ex) {replicationSavedPath="Ошибка сохранения: "+ex.Message;replicationSaved=true;}
                }
            }
            if(replicationPanel)
            {
                if(Input.GetKeyDown(KeyCode.Escape)||Input.GetKeyDown(KeyCode.Tab)) CloseReplicationLab();
                return;
            }
            var traffic=host!=null?host.Traffic:client?.Traffic;
            if(traffic==null) return;
            var bytes=host!=null?traffic.SentBytes:traffic.ReceivedBytes;
            if(traffic!=replicationRateSource)
            {
                replicationRateSource=traffic;replicationRateBytes=bytes;replicationRateTime=now;replicationLiveRate=0;
            }
            else if(now-replicationRateTime>=1)
            {
                replicationLiveRate=(bytes-replicationRateBytes)/(now-replicationRateTime)/1024;
                replicationRateBytes=bytes;replicationRateTime=now;
            }
        }
        private IReadOnlyDictionary<ushort,WorldActor> CurrentWorld()
        {
            if(replicationPanel && replicationBenchmark?.Preview!=null && replicationBenchmark.Preview.World.Epoch>0)
                return replicationBenchmark.Preview.World.Actors;
            if(host!=null) return host.World.Actors;
            if(client!=null) return client.World.Actors;
            var tick=(uint)(Time.realtimeSinceStartupAsDouble*30);
            if(tick!=previewTick) {previewTick=tick;previewWorld.Tick(tick);}
            return previewWorld.Actors;
        }
        private void UpdateWorldVisuals()
        {
            var actors=CurrentWorld();
            foreach(var id in worldVisuals.Keys.ToArray())
                if(!actors.ContainsKey(id)) {Destroy(worldVisuals[id].gameObject);worldVisuals.Remove(id);}
            foreach(var actor in actors.Values)
            {
                if(!worldVisuals.TryGetValue(actor.Id,out var root))
                {
                    root=CreateWorldVisual(actor);worldVisuals[actor.Id]=root;
                    root.position=new Vector3(actor.X,0,actor.Z);
                    root.rotation=Quaternion.Euler(0,actor.Yaw*Mathf.Rad2Deg,0);
                }
                root.gameObject.SetActive(actor.Active);
                var position=new Vector3(actor.X,0,actor.Z);
                var rotation=Quaternion.Euler(0,actor.Yaw*Mathf.Rad2Deg,0);
                if(actor.Kind==ActorKind.Bot)
                {
                    var blend=1-Mathf.Exp(-14*Time.unscaledDeltaTime);
                    root.SetPositionAndRotation(Vector3.Lerp(root.position,position,blend),Quaternion.Slerp(root.rotation,rotation,blend));
                }
                else root.SetPositionAndRotation(position,rotation);
            }
        }
        private Transform CreateWorldVisual(WorldActor actor)
        {
            if(actor.Kind==ActorKind.Bot)
            {
                var bot=MakeMoped((byte)(actor.Id%4+1));bot.Root.name="Сетевой бот "+actor.Id;
                bot.Root.localScale=Vector3.one*.8f;return bot.Root;
            }
            var root=new GameObject(actor.Kind+" #"+actor.Id).transform;
            if(barrelMaterial==null) barrelMaterial=Material(new Color(.75f,.27f,.13f));
            if(nitroMaterial==null) nitroMaterial=Material(new Color(.25f,.9f,.67f));
            if(actor.Kind==ActorKind.Barrel)
                Primitive(PrimitiveType.Cylinder,"Бочка",root,new Vector3(0,.6f,0),new Vector3(.85f,.6f,.85f),barrelMaterial);
            else
            {
                Primitive(PrimitiveType.Cube,"Канистра нитро",root,new Vector3(0,.55f,0),new Vector3(.6f,1,.42f),nitroMaterial);
                Primitive(PrimitiveType.Cube,"Крышка",root,new Vector3(.14f,1.1f,0),new Vector3(.22f,.16f,.25f),barrelMaterial);
            }
            return root;
        }
        private void ClearWorldVisuals()
        {
            foreach(var root in worldVisuals.Values) if(root!=null) Destroy(root.gameObject);
            worldVisuals.Clear();
        }
        private void DrawReplicationLab(float width,float height)
        {
            var bench=replicationBenchmark;
            GUILayout.BeginArea(new Rect(22,22,450,height-44),box);
            GUILayout.Label("Практика 5",new GUIStyle(title){fontSize=31});
            GUILayout.Label("Оптимизация репликации",label);
            GUILayout.Space(10);
            GUILayout.Label("80 сетевых объектов: 40 бочек, 24 канистры нитро, 16 ботов на мопедах.",small);
            GUILayout.Label("Реальный UDP · два локальных клиента · один сценарий для обоих этапов.",small);
            GUILayout.Space(14);
            GUI.enabled=!bench.Running;
            if(GUILayout.Button(bench.Completed?"Повторить замер до / после":"Запустить замер до / после",button))
            {
                replicationSaved=false;replicationSavedPath=null;bench.Start(Time.realtimeSinceStartupAsDouble);ClearWorldVisuals();
            }
            GUI.enabled=true;
            GUILayout.Space(10);GUILayout.Label(bench.Status,label);
            var progress=GUILayoutUtility.GetRect(390,7);
            GUI.color=new Color(.2f,.27f,.29f);GUI.DrawTexture(progress,Texture2D.whiteTexture);
            progress.width*=(float)bench.Progress;GUI.color=accent;GUI.DrawTexture(progress,Texture2D.whiteTexture);GUI.color=Color.white;
            GUILayout.Space(14);
            GUILayout.Label("До: "+bench.BaselineKbps.ToString("F2")+" КиБ/с",label);
            GUILayout.Label("После: "+bench.OptimizedKbps.ToString("F2")+" КиБ/с",label);
            if(bench.Completed) GUILayout.Label("Снижение: "+bench.ReductionPercent.ToString("F1")+"%",new GUIStyle(label){fontSize=27,fontStyle=FontStyle.Bold});
            else GUILayout.Label("Текущий поток: "+bench.LastKbps.ToString("F2")+" КиБ/с",small);
            var world=bench.Preview?.World;
            if(world!=null && world.Epoch>0)
            {
                GUILayout.Space(12);
                GUILayout.Label("Режим: "+(world.Mode==ReplicationMode.Baseline?"все объекты всем клиентам":"оптимизированный"),small);
                GUILayout.Label("Всего: "+world.Stats.Total+"   В зоне: "+world.Stats.Relevant+"\nСпящих: "+world.Stats.Dormant+"   Изменённых: "+world.Stats.Dirty,small);
            }
            GUILayout.Space(16);
            GUILayout.Label("Что меняется",label);
            GUILayout.Label("• Пространственная сетка: радиус 30 м\n• Сон неизменившихся объектов\n• Отправка изменившихся состояний\n• Квантование координат до сантиметра",small);
            GUILayout.Space(10);
            GUILayout.Label("30 Гц для игроков и 10 Гц для объектов в обоих режимах. Измеряется исходящий UDP-трафик сервера, включая игру и служебные пакеты.",small);
            if(!string.IsNullOrEmpty(replicationSavedPath))
            {
                GUILayout.Space(10);GUILayout.Label("CSV: "+replicationSavedPath,small);
            }
            if(!string.IsNullOrEmpty(bench.Error)) GUILayout.Label(bench.Error,small);
            GUILayout.FlexibleSpace();
            if(GUILayout.Button("Вернуться в игру / меню",button)) CloseReplicationLab();
            GUILayout.EndArea();
            var chartX=500f;var chartWidth=Mathf.Max(240,width-chartX-30);
            GUI.Box(new Rect(chartX,24,chartWidth,170),GUIContent.none,box);
            GUI.Label(new Rect(chartX+20,36,chartWidth-40,26),"Исходящий трафик сервера · КиБ/с",label);
            var max=Math.Max(1,Math.Max(bench.BaselineKbps,bench.OptimizedKbps));
            DrawTrafficBar(new Rect(chartX+20,85,chartWidth-40,20),(float)(bench.BaselineKbps/max),new Color(.97f,.58f,.27f));
            GUI.Label(new Rect(chartX+20,62,chartWidth-40,23),"До: "+bench.BaselineKbps.ToString("F2"),small);
            DrawTrafficBar(new Rect(chartX+20,143,chartWidth-40,20),(float)(bench.OptimizedKbps/max),accent);
            GUI.Label(new Rect(chartX+20,120,chartWidth-40,23),"После: "+bench.OptimizedKbps.ToString("F2"),small);
        }
        private void DrawTrafficBar(Rect rect,float fraction,Color color)
        {
            GUI.color=new Color(.2f,.27f,.29f);GUI.DrawTexture(rect,Texture2D.whiteTexture);
            GUI.color=color;rect.width*=fraction;GUI.DrawTexture(rect,Texture2D.whiteTexture);GUI.color=Color.white;
        }
    }
}
