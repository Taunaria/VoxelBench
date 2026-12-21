using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace VoxelBench.Editor
{
    public static class PlayerBuild
    {
        // Only run in the disposable project copy made by run-player.py.
        public static void Run()
        {
            string output = Environment.GetEnvironmentVariable("VB_OUTPUT");
            string backend = Environment.GetEnvironmentVariable("VB_BACKEND");
            bool burst = Environment.GetEnvironmentVariable("VB_NATIVE") == "on";
            if (!Application.isBatchMode || Application.unityVersion != "6000.3.21f1" ||
                Environment.GetCommandLineArgs().Contains("--burst-disable-compilation") == burst ||
                Application.dataPath != Path.Combine(output, "project/Assets"))
                throw new InvalidOperationException("Use tools/run-player.py");

            var target = NamedBuildTarget.Standalone;
            var implementation = backend switch
            {
                "Mono" => ScriptingImplementation.Mono2x,
                "IL2CPP" => ScriptingImplementation.IL2CPP,
                _ => throw new ArgumentException("Unknown backend")
            };
            PlayerSettings.SetScriptingBackend(target, implementation);
            PlayerSettings.SetIl2CppCompilerConfiguration(target, Il2CppCompilerConfiguration.Release);
            var platform = BuildPipeline.GetBuildTargetName(BuildTarget.StandaloneOSX);
            EditorUserBuildSettings.SetPlatformSettings(platform, "Architecture", "ARM64");
            if (PlayerSettings.GetScriptingBackend(target) != implementation ||
                EditorUserBuildSettings.GetPlatformSettings(platform, "Architecture") != "ARM64")
                throw new InvalidOperationException("Player configuration mismatch");

            const string path = "Assets/Smoke.unity";
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            if (!EditorSceneManager.SaveScene(scene, path))
                throw new IOException("Cannot create smoke scene");
            var build = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { path },
                locationPathName = Path.Combine(output, "VoxelBench.app"),
                target = BuildTarget.StandaloneOSX,
                options = BuildOptions.StrictMode
            });
            if (build.summary.result != BuildResult.Succeeded || build.summary.totalErrors != 0)
                throw new InvalidOperationException("Player build failed");
        }
    }
}
