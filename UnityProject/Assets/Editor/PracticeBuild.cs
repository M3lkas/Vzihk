using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Vzihk.Editor
{
    public static class PracticeBuild
    {
        public const string ScenePath = "Assets/Scenes/PredictionDemo.unity";
        [InitializeOnLoadMethod]
        private static void OnImport()
        {
            EditorApplication.delayCall += () => { if (!File.Exists(ScenePath)) CreateScene(); };
        }
        [MenuItem("Вжик/Открыть трассу")]
        public static void CreateScene()
        {
            Directory.CreateDirectory("Assets/Scenes");
            Directory.CreateDirectory("Assets/Resources");
            if (AssetDatabase.LoadAssetAtPath<Material>("Assets/Resources/MopedSurface.mat") == null)
            {
                var surface = new Material(Shader.Find("Standard"));
                AssetDatabase.CreateAsset(surface, "Assets/Resources/MopedSurface.mat");
            }
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var obj = new GameObject("Vzihk Prediction Demo");
            obj.AddComponent<Prediction.PredictionDemo>();
            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            AssetDatabase.SaveAssets();
        }
        [MenuItem("Вжик/Открыть практику 5")]
        public static void CreateReplicationScene()
        {
            const string path="Assets/Scenes/ReplicationDemo.unity";
            if(File.Exists(path)) {EditorSceneManager.OpenScene(path);return;}
            var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            var demo=new GameObject("Vzihk Replication Practice 5").AddComponent<Prediction.PredictionDemo>();
            demo.StartInReplicationLab=true;
            EditorSceneManager.SaveScene(scene,path);
            AssetDatabase.SaveAssets();
        }
        [MenuItem("Вжик/Собрать игру для macOS")]
        public static void BuildMacOS() { Build(BuildTarget.StandaloneOSX, "Builds/macOS/Vzihk.app"); }

        [MenuItem("Вжик/Собрать игру для Windows")]
        public static void BuildWindows() { Build(BuildTarget.StandaloneWindows64, "Releases/Windows/Vzihk.exe"); }

        private static void Build(BuildTarget target, string defaultPath)
        {
            if (!File.Exists(ScenePath)) CreateScene();
            CreateReplicationScene();
            PlayerSettings.companyName = "Vzihk";
            PlayerSettings.productName = "Вжик · Сетевая гонка";
            PlayerSettings.runInBackground = true;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 800;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            var path = Environment.GetEnvironmentVariable("VZ_BUILD_PATH");
            if (string.IsNullOrEmpty(path)) path = defaultPath;
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                scenes = new[] { ScenePath, "Assets/Scenes/ReplicationDemo.unity" }, locationPathName = path,
                target = target, options = BuildOptions.None
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new Exception("Сборка Unity не завершена: " + report.summary.result);
            Debug.Log("VZ BUILD OK: " + path);
        }
    }
}
