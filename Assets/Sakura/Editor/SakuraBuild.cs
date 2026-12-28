using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Sakura.Unity.Editor
{
    // Keep the high-resolution atlas outside Assets so it cannot enter mobile builds.
    internal sealed class SakuraDesktopAtlas : UnityEditor.Build.BuildPlayerProcessor
    {
        public override void PrepareForBuild(UnityEditor.Build.BuildPlayerContext context)
        {
            var target = context.BuildPlayerOptions.target;
            if (BuildPipeline.GetBuildTargetGroup(target) != BuildTargetGroup.Standalone) return;
            string atlas = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "DesktopAssets", "Sakura4K.png"));
            if (!File.Exists(atlas)) throw new FileNotFoundException("Missing desktop mascot atlas.", atlas);
            context.AddAdditionalPathToStreamingAssets(atlas, "Sakura/Sakura4K.png");
            foreach (string file in new[] { "kimono-v1.png", "kimono-v1.json" })
            {
                string source = Path.Combine(Path.GetDirectoryName(atlas), file);
                if (!File.Exists(source)) throw new FileNotFoundException("Missing mascot detail sheet.", source);
                context.AddAdditionalPathToStreamingAssets(source, "Sakura/" + file);
            }
        }
    }

    public static class SakuraBuild
    {
        private static string OutputRoot => Environment.GetEnvironmentVariable("SAKURA_BUILD_OUTPUT")
            ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "unity exe"));
        private static readonly string[] BackendTools =
        {
            "backend_bridge.py", "unity_tracking_api.py", "unity_tracking_worker.py", "unity_wake.py",
            "unity_meetings.py", "unity_obs_api.py", "unity_knowledge.py", "vrm_pmx_convert.py",
            "migrate_library.py", "backup_model_library.py"
        };

        public static void BuildBothWindows()
        {
            BuildWindows("companion");
            BuildWindows("vtuber");
        }

        public static void BuildCompanion()
        {
            BuildWindows("companion");
        }

        public static void BuildVTuber()
        {
            BuildWindows("vtuber");
        }

        public static void BuildBothMac()
        {
            BuildUnixDesktop("companion", BuildTarget.StandaloneOSX);
            BuildUnixDesktop("vtuber", BuildTarget.StandaloneOSX);
        }

        public static void BuildBothLinux()
        {
            BuildUnixDesktop("companion", BuildTarget.StandaloneLinux64);
            BuildUnixDesktop("vtuber", BuildTarget.StandaloneLinux64);
        }

        private static void BuildUnixDesktop(string edition, BuildTarget platform)
        {
            bool mac = platform == BuildTarget.StandaloneOSX;
            string plugin = mac ? "macOS/libmmd_runtime_ffi.dylib" : "Linux/x86_64/libmmd_runtime_ffi.so";
            RequirePmxPlugin(plugin, platform);
            const string editionFile = "Assets/Resources/Sakura/Edition.txt";
            var previousEdition = File.Exists(editionFile) ? File.ReadAllBytes(editionFile) : null;
            var target = UnityEditor.Build.NamedBuildTarget.Standalone;
            var previousName = PlayerSettings.productName;
            var previousId = PlayerSettings.GetApplicationIdentifier(target);
            var previousIcons = PlayerSettings.GetIcons(target, IconKind.Application);
            var previousFullscreen = PlayerSettings.fullScreenMode;
            try
            {
                bool vtuber = edition == "vtuber";
                PlayerSettings.productName = vtuber ? "Sakura VTuber" : "Sakura Companion";
                PlayerSettings.SetApplicationIdentifier(target, "app.sakura." + edition);
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                var icon = Resources.Load<Texture2D>(vtuber ? "Sakura/VTuberLogo" : "Sakura/CompanionLogo");
                PlayerSettings.SetIcons(target, Enumerable.Repeat(icon, Math.Max(1, previousIcons.Length)).ToArray(), IconKind.Application);
                File.WriteAllText(editionFile, edition);
                AssetDatabase.ImportAsset(editionFile, ImportAssetOptions.ForceSynchronousImport);
                string name = PlayerSettings.productName;
                string directory = mac ? Path.Combine(OutputRoot, "macOS") : Path.Combine(OutputRoot, "Linux", name);
                string player = Path.Combine(directory, name + (mac ? ".app" : ".x86_64"));
                BuildPlayer(platform, player);
                CopyBackendTools(mac ? Path.Combine(player, "Contents", "Resources", "Tools") : Path.Combine(directory, "Tools"));
            }
            finally
            {
                PlayerSettings.productName = previousName;
                PlayerSettings.SetApplicationIdentifier(target, previousId);
                PlayerSettings.SetIcons(target, previousIcons, IconKind.Application);
                PlayerSettings.fullScreenMode = previousFullscreen;
                if (previousEdition == null) AssetDatabase.DeleteAsset(editionFile);
                else
                {
                    File.WriteAllBytes(editionFile, previousEdition);
                    AssetDatabase.ImportAsset(editionFile, ImportAssetOptions.ForceSynchronousImport);
                }
            }
        }

        public static void ExportIos()
        {
            RequirePmxPlugin("iOS/libmmd_runtime_ffi.a", BuildTarget.iOS);
            var target = UnityEditor.Build.NamedBuildTarget.iOS;
            var previousName = PlayerSettings.productName;
            var previousId = PlayerSettings.GetApplicationIdentifier(target);
            var previousIcons = PlayerSettings.GetIcons(target, IconKind.Application);
            try
            {
                PlayerSettings.productName = "Sakura Mobile";
                PlayerSettings.SetApplicationIdentifier(target, "app.sakura.mobile");
                var icon = Resources.Load<Texture2D>("Sakura/MobileLogo");
                PlayerSettings.SetIcons(target, Enumerable.Repeat(icon, Math.Max(1, previousIcons.Length)).ToArray(), IconKind.Application);
                string output = Path.Combine(OutputRoot, "iOS", "Sakura Mobile");
                BuildPlayer(BuildTarget.iOS, output);
                string plist = Path.Combine(output, "Info.plist");
                var document = System.Xml.Linq.XDocument.Load(plist);
                var settings = document.Root.Element("dict");
                void AddUsage(string key, string value)
                {
                    if (settings.Elements("key").Any(item => item.Value == key)) return;
                    settings.Add(new System.Xml.Linq.XElement("key", key), new System.Xml.Linq.XElement("string", value));
                }
                AddUsage("NSLocalNetworkUsageDescription", "Sakura uses the local network to pair with Sakura Companion or Sakura VTuber on your Windows PC or Mac.");
                AddUsage("NSSpeechRecognitionUsageDescription", "Sakura uses Apple speech recognition to transcribe your voice when you tap Mic or Dictate.");
                AddUsage("NSMicrophoneUsageDescription", "Sakura uses your microphone when you enable voice input.");
                if (document.DocumentType != null) document.DocumentType.InternalSubset = null;
                using var writer = System.Xml.XmlWriter.Create(plist, new System.Xml.XmlWriterSettings
                {
                    Encoding = new System.Text.UTF8Encoding(false),
                    Indent = true
                });
                document.Save(writer);
            }
            finally
            {
                PlayerSettings.productName = previousName;
                PlayerSettings.SetApplicationIdentifier(target, previousId);
                PlayerSettings.SetIcons(target, previousIcons, IconKind.Application);
            }
        }

        private static void RequirePmxPlugin(string filename, BuildTarget platform)
        {
            string path = "Packages/com.yohawing.mmd-loader/Runtime/Plugins/" + filename;
            if (AssetImporter.GetAtPath(path) is not PluginImporter plugin || !plugin.GetCompatibleWithPlatform(platform))
                throw new InvalidOperationException("Install the native PMX loader for " + platform + " at " + path + ".");
        }

        private static void BuildPlayer(BuildTarget target, string output)
        {
            if (EditorApplication.isPlaying) throw new InvalidOperationException("Stop Play mode before building.");
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { "Assets/Scenes/SakuraStudio.unity" },
                target = target,
                locationPathName = output
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException(target + " build failed with " + report.summary.totalErrors + " errors.");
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
                PlayerSettings.productName = "Sakura Mobile";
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
            bool previousResizable = PlayerSettings.resizableWindow;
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
                PlayerSettings.resizableWindow = true;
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
                string tools = Path.Combine(destination, "Tools");
                CopyBackendTools(tools);
                // CPU face/hand tracking runs in an isolated MediaPipe environment.
                // Ship it beside the bridge so a clean install does not depend on F:/AI.
                string trackingVenv = Environment.GetEnvironmentVariable("SAKURA_TRACKING_VENV")
                    ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "SakuraTracking-venv"));
                string packages = Path.Combine(trackingVenv, "Lib", "site-packages");
                if (Directory.Exists(packages))
                    CopyDirectory(packages, Path.Combine(tools, "SakuraTracking-venv", "Lib", "site-packages"));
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
                PlayerSettings.resizableWindow = previousResizable;
                PlayerSettings.SetIcons(standalone, previousIcons, IconKind.Application);
                if (alphaOutput != null) { alphaOutput.boolValue = previousPipelineAlpha; pipelineState.ApplyModifiedPropertiesWithoutUndo(); AssetDatabase.SaveAssetIfDirty(pipeline); }
                if(previousEdition == null) AssetDatabase.DeleteAsset(editionFile);
                else {File.WriteAllBytes(editionFile,previousEdition);AssetDatabase.ImportAsset(editionFile);}
            }
        }

        private static void CopyBackendTools(string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string filename in BackendTools)
                File.Copy(Path.Combine("Tools", filename), Path.Combine(destination, filename), true);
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
