using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Sakura.Unity.Editor
{
    public static class SakuraBuild
    {
        private static string OutputRoot => Environment.GetEnvironmentVariable("SAKURA_BUILD_OUTPUT") ?? @"F:\AI\assistant\unity exe";

        public static void BuildBothWindows()
        {
            BuildWindows("companion");
            BuildWindows("vtuber");
        }

        public static void BuildCompanion()
        {
            BuildWindows("companion");
        }

        public static string BuildAndroid()
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("Stop Play mode before building.");
            string output = Path.Combine(OutputRoot, "Sakura Mobile", "Sakura-Mobile-Unity-preview.apk");
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            string previousName = PlayerSettings.productName;
            string previousId = PlayerSettings.GetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android);
            var previousBackend = PlayerSettings.GetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android);
            var previousArchitectures = PlayerSettings.Android.targetArchitectures;
            var previousMin = PlayerSettings.Android.minSdkVersion;
            var previousTarget = PlayerSettings.Android.targetSdkVersion;
            bool previousBundle = EditorUserBuildSettings.buildAppBundle;
            try
            {
                PlayerSettings.productName = "Sakura Mobile Unity";
                PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android,"app.sakura.unitypreview");
                PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android,ScriptingImplementation.IL2CPP);
                PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
                PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel28;
                PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel35;
                EditorUserBuildSettings.buildAppBundle = false;
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { "Assets/Scenes/SakuraStudio.unity" }, target = BuildTarget.Android,
                    locationPathName = output, options = BuildOptions.None
                });
                if (report.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Android build failed with " + report.summary.totalErrors + " errors.");
                return output;
            }
            finally
            {
                PlayerSettings.productName = previousName;
                PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android,previousId);
                PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android,previousBackend);
                PlayerSettings.Android.targetArchitectures = previousArchitectures;
                PlayerSettings.Android.minSdkVersion = previousMin;
                PlayerSettings.Android.targetSdkVersion = previousTarget;
                EditorUserBuildSettings.buildAppBundle = previousBundle;
            }
        }

        public static string BuildWindows(string edition)
        {
            if(edition != "companion" && edition != "vtuber") throw new ArgumentException("Unknown edition");
            if(EditorApplication.isPlaying) throw new InvalidOperationException("Stop Play mode before building.");
            string destination = Path.Combine(OutputRoot, edition == "vtuber" ? "Sakura VTuber" : "Sakura Companion");
            Directory.CreateDirectory(destination);
            string editionFile = "Assets/Resources/Sakura/Edition.txt";
            byte[] previousEdition = File.Exists(editionFile) ? File.ReadAllBytes(editionFile) : null;
            string previousName = PlayerSettings.productName;
            bool previousAlpha = PlayerSettings.preserveFramebufferAlpha, previousFlip = PlayerSettings.useFlipModelSwapchain;
            bool previousDefaultApi = PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64);
            var previousApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64);
            var previousFullscreen = PlayerSettings.fullScreenMode;
            var standalone = UnityEditor.Build.NamedBuildTarget.Standalone;
            var previousIcons = PlayerSettings.GetIcons(standalone, IconKind.Application);
            var pipeline = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>("Assets/Settings/PC_RPAsset.asset");
            var pipelineState = pipeline == null ? null : new SerializedObject(pipeline);
            var alphaOutput = pipelineState?.FindProperty("m_AllowPostProcessAlphaOutput");
            bool previousPipelineAlpha = alphaOutput?.boolValue ?? false;
            try
            {
                if (alphaOutput != null) { alphaOutput.boolValue = true; pipelineState.ApplyModifiedPropertiesWithoutUndo(); AssetDatabase.SaveAssetIfDirty(pipeline); }
                PlayerSettings.preserveFramebufferAlpha = true;
                PlayerSettings.useFlipModelSwapchain = false;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 });
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                File.WriteAllText(editionFile, edition);
                AssetDatabase.ImportAsset(editionFile, ImportAssetOptions.ForceSynchronousImport);
                PlayerSettings.productName = edition == "vtuber" ? "Sakura VTuber" : "Sakura Companion";
                var icon = Resources.Load<Texture2D>(edition == "vtuber" ? "Sakura/VTuberLogo" : "Sakura/CompanionLogo");
                if (icon == null) throw new FileNotFoundException("The Sakura edition icon is missing from Resources.");
                // Unity expects one entry per icon slot; a one-element array is ignored on Windows.
                var icons = new Texture2D[Math.Max(1, previousIcons.Length)];
                for (int slot = 0; slot < icons.Length; slot++) icons[slot] = icon;
                PlayerSettings.SetIcons(standalone, icons, IconKind.Application);
                string executable = Path.Combine(destination, PlayerSettings.productName + ".exe");
                var pmxPlugin = AssetImporter.GetAtPath("Packages/com.yohawing.mmd-loader/Runtime/Plugins/x86_64/mmd_runtime_ffi.dll") as PluginImporter;
                if (pmxPlugin == null || !pmxPlugin.GetCompatibleWithPlatform(BuildTarget.StandaloneWindows64))
                    throw new InvalidOperationException("Enable the PMX native loader for Windows x64 before building.");
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { "Assets/Scenes/SakuraStudio.unity" },
                    target = BuildTarget.StandaloneWindows64,
                    locationPathName = executable,
                    extraScriptingDefines = Environment.GetEnvironmentVariable("SAKURA_DEVELOPER_BUILD") == "1"
                        ? new[] { "SAKURA_DWM_ALPHA", "SAKURA_PREVIEW_VERIFY" } : new[] { "SAKURA_DWM_ALPHA" },
                    options = BuildOptions.None
                });
                if(report.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Build failed with " + report.summary.totalErrors + " errors.");
                string tools = Path.Combine(destination,"Tools"); Directory.CreateDirectory(tools);
                foreach(string filename in new[] { "backend_bridge.py", "unity_tracking_api.py", "unity_tracking_worker.py", "unity_wake.py", "vrm_pmx_convert.py", "migrate_library.py", "backup_model_library.py" })
                    File.Copy(Path.Combine("Tools", filename), Path.Combine(tools, filename), true);
                // CPU face/hand tracking runs in an isolated MediaPipe environment.
                // Ship it beside the bridge so a clean install does not depend on F:/AI.
                string trackingVenv = Environment.GetEnvironmentVariable("SAKURA_TRACKING_VENV") ?? @"F:\AI\assistant\SakuraTracking-venv";
                if (Directory.Exists(trackingVenv))
                    CopyDirectory(trackingVenv, Path.Combine(tools, "SakuraTracking-venv"));
                File.WriteAllText(Path.Combine(destination,"TEST-BUILD.txt"),
                    "Unpackaged Sakura Unity player. Stage it with Tools/package_windows.py to bundle the backend and runtime.\n");
                return executable;
            }
            finally
            {
                PlayerSettings.productName = previousName;
                PlayerSettings.preserveFramebufferAlpha = previousAlpha; PlayerSettings.useFlipModelSwapchain = previousFlip;
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, previousApis);
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, previousDefaultApi);
                PlayerSettings.fullScreenMode = previousFullscreen;
                PlayerSettings.SetIcons(standalone, previousIcons, IconKind.Application);
                if (alphaOutput != null) { alphaOutput.boolValue = previousPipelineAlpha; pipelineState.ApplyModifiedPropertiesWithoutUndo(); AssetDatabase.SaveAssetIfDirty(pipeline); }
                if(previousEdition == null) AssetDatabase.DeleteAsset(editionFile);
                else {File.WriteAllBytes(editionFile,previousEdition);AssetDatabase.ImportAsset(editionFile);}
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, file);
                string target = Path.Combine(destination, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target, true);
            }
        }
    }
}
