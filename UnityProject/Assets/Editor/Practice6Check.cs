using System;
using System.Diagnostics;
using System.Threading;
using UnityEditor;
using Vzihk.Prediction;

namespace Vzihk.Editor
{
    public static class Practice6Check
    {
        [MenuItem("Вжик/Практика 6/Проверить шифрование и UDP")]
        public static void Check()
        {
            if(!SecurityDemo.Run().Passed)throw new Exception("Unity crypto self-check failed");
            using(var host=new RaceHost(0))using(var client=new PredictedRacer("127.0.0.1",host.Port))
            {
                var clock=Stopwatch.StartNew();double next=0;
                while(clock.Elapsed.TotalSeconds<2.5)
                {
                    var now=clock.Elapsed.TotalSeconds;host.Pump(now);client.Pump(now);
                    if(now>=next){host.Tick(default);client.Tick(new RiderInput{Throttle=1});next+=1.0/30;}
                    Thread.Sleep(1);
                }
                if(!client.Connected||client.Authoritative.Speed<=0||client.World.Actors.Count==0||host.Security.DecryptedReceived==0)
                    throw new Exception("Unity encrypted UDP integration failed");
                UnityEngine.Debug.Log("VZ PR6 UNITY PASS: crypto demo, handshake, encrypted UDP movement and world replication");
            }
        }
        public static void CheckAndBuildMac() {Check();PracticeBuild.BuildMacOS();}
        public static void CheckAndBuildWindows() {Check();PracticeBuild.BuildWindows();}
    }
}
