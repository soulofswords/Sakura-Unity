#if SAKURA_PREVIEW_VERIFY && UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public sealed class SakuraPlayerVerification : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (Environment.GetCommandLineArgs().Any(arg => arg is "--sakura-verify-layout" or "--sakura-verify-recording" or "--sakura-verify" or "--sakura-verify-avatar-speech" or "--sakura-verify-compact" or "--sakura-verify-launch-focus"))
                new GameObject("Owned preview verification").AddComponent<SakuraPlayerVerification>();
            else if (Environment.GetCommandLineArgs().Contains("--sakura-frame-sample"))
                new GameObject("Frame timing sampler").AddComponent<SakuraPlayerVerification>();
        }
        IEnumerator Start()
        {
            string folder = Environment.GetEnvironmentVariable("SAKURA_VERIFY_OUTPUT") ?? @"G:\AI assistant sakura\Unity-Verification";
            Directory.CreateDirectory(folder);
            if (Environment.GetCommandLineArgs().Contains("--sakura-verify-launch-focus"))
            {
                yield return new WaitForSecondsRealtime(2);
                var launchWindow = FindFirstObjectByType<SakuraWindow>();
                var state = launchWindow?.NativeWindowState();
                bool found = state?.Value<bool?>("windowFound") == true;
                bool visible = state?.Value<bool?>("windowVisible") == true;
                bool foreground = state?.Value<bool?>("foreground") == true;
                var launchReport = new JObject
                {
                    ["windowFound"] = found,
                    ["windowVisible"] = visible,
                    ["foreground"] = foreground,
                    ["passed"] = found && visible && foreground
                };
                File.WriteAllText(Path.Combine(folder, "window-launch-focus.json"), launchReport.ToString());
                Application.Quit(found && visible && foreground ? 0 : 1);
                yield break;
            }
            if (Environment.GetCommandLineArgs().Contains("--sakura-frame-sample"))
            {
                yield return new WaitForSecondsRealtime(25);
                var frames = new System.Collections.Generic.List<float>(1500);
                float until = Time.realtimeSinceStartup + 15;
                while (Time.realtimeSinceStartup < until)
                {
                    yield return null;
                    if (Application.isFocused) frames.Add(Time.unscaledDeltaTime * 1000);
                }
                frames.Sort();
                var sampledAvatar = FindFirstObjectByType<SakuraAvatarViewport>();
                var summary = new JObject {
                    ["frames"] = frames.Count, ["focusedSeconds"] = frames.Sum() / 1000,
                    ["width"] = Screen.width, ["height"] = Screen.height,
                    ["modelFormat"] = sampledAvatar?.LoadedFormat, ["avatarLoaded"] = sampledAvatar?.HasAvatar == true,
                    ["targetFps"] = Application.targetFrameRate
                };
                if (frames.Count > 0)
                {
                    summary["fps"] = 1000 / frames.Average();
                    summary["medianMs"] = frames[frames.Count / 2];
                    summary["p95Ms"] = frames[Mathf.CeilToInt(frames.Count * .95f) - 1];
                    summary["over33Ms"] = frames.Count(frame => frame > 33.33f);
                }
                File.WriteAllText(Path.Combine(folder, "parity-frame-sample-" + (SakuraInstances.IsVtuber ? "vtuber" : "companion") + ".json"), summary.ToString());
                yield break;
            }
            var report = new JObject { ["edition"] = SakuraInstances.IsVtuber ? "vtuber" : "companion", ["instance"] = SakuraInstances.Index };
            float deadline = Time.realtimeSinceStartup + 40;
            SakuraStudio studio = null;
            while ((studio = FindFirstObjectByType<SakuraStudio>()) == null && Time.realtimeSinceStartup < deadline) yield return null;
            yield return null;
            if (studio == null) { report["error"] = "Studio did not start."; Finish(report, folder); yield break; }
            if (Environment.GetCommandLineArgs().Contains("--sakura-verify-layout"))
            {
                var view = studio.GetComponent<SakuraAvatarViewport>();
                var server = studio.GetComponent<SakuraBackend>();
                var uiRoot = studio.GetComponent<UIDocument>().rootVisualElement;
                var originalModel = PlayerPrefs.GetString("sakura-selected-model", "");
                int originalWidth = Screen.width, originalHeight = Screen.height;
                var log = Path.Combine(folder, "layout.txt");
                File.WriteAllText(log, $"initial {originalWidth}x{originalHeight}\n");
                Application.runInBackground = true;
                deadline = Time.realtimeSinceStartup + 90;
                while ((!server.Connected || view.Loading || !view.HasAvatar) && Time.realtimeSinceStartup < deadline) yield return null;
                File.AppendAllText(log, $"start {view.LoadedFormat} {view.ImportedVoiceGender}\n");
                var loadVrm = view.LoadModel(server.SourceFolder,"vrm/ArisuMaid.vrm");
                while (!loadVrm.IsCompleted) yield return null;
                File.AppendAllText(log, $"avatar {view.LoadedFormat} {view.ImportedVoiceGender} {view.LastImportError}\n");
                var sections = SakuraInstances.IsVtuber
                    ? new[] { "Character", "Camera", "Expressions & hotkeys", "Background", "Streaming & output", "Plugins", "Sakura Mobile", "Settings", "Collab" }
                    : new[] { "Character", "Camera", "Voice & speech", "Model Settings", "Background", "Streaming & output", "Sakura Mobile", "Memory & privacy", "Settings", "Screen & games", "Companion lounge" };
                foreach (var size in new[] { new Vector2Int(1248,870), new Vector2Int(940,620), new Vector2Int(780,560), new Vector2Int(460,740) })
                {
                    Screen.SetResolution(size.x,size.y,FullScreenMode.Windowed);
                    yield return new WaitForSecondsRealtime(.85f);
                    int number = 0;
                    foreach (var section in sections)
                    {
                        number++;
                        try { studio.ShowPanel(section); } catch(Exception ex) { File.AppendAllText(log, section+" "+ex+"\n"); continue; }
                        yield return new WaitForSecondsRealtime(.4f);
                        var pane = uiRoot.Q("companion-panel");
                        var bar = uiRoot.Q("companion-statusbar");
                        var bodyScroll = pane.Q<ScrollView>(className:"panel-scroll");
                        var bounds = bodyScroll.contentViewport.worldBound;
                        var overflow = bodyScroll.Query<Button>().ToList().Where(x=>x.worldBound.width>0 && x.GetFirstAncestorOfType<ScrollView>()==bodyScroll && (x.worldBound.xMax>bounds.xMax+2 || x.worldBound.xMin<bounds.xMin-2)).Select(x=>x.text).Take(5);
                        File.AppendAllText(log,$"{Screen.width}x{Screen.height} {section} visible={bounds.width:F0}x{bounds.height:F0} overlap={pane.worldBound.Overlaps(bar.worldBound)} overflow={string.Join(",",overflow)}\n");
                        if (section != "Sakura Mobile") yield return Shot(folder,$"{size.x}-{number:00}.png");
                    }
                }
                if (originalModel.Length>0) PlayerPrefs.SetString("sakura-selected-model",originalModel);
                else PlayerPrefs.DeleteKey("sakura-selected-model");
                PlayerPrefs.Save();
                Screen.SetResolution(originalWidth, originalHeight, FullScreenMode.Windowed);
                yield return new WaitForSecondsRealtime(1);
                File.AppendAllText(log,"done\n");
                Application.Quit();
                yield break;
            }
            if (Environment.GetCommandLineArgs().Contains("--sakura-verify-recording"))
            {
                var benchBackend = studio.GetComponent<SakuraBackend>();
                var benchViewport = studio.GetComponent<SakuraAvatarViewport>();
                var benchTracking = studio.GetComponent<SakuraTracking>();
                var benchOutput = studio.GetComponent<SakuraOutput>();
                var benchDevice = Environment.GetEnvironmentVariable("SAKURA_VERIFY_CAMERA");
                var benchFixtures = Environment.GetEnvironmentVariable("SAKURA_VERIFY_MODELS");
                deadline = Time.realtimeSinceStartup + 120;
                while ((!benchBackend.Connected || benchViewport.Loading) && Time.realtimeSinceStartup < deadline) yield return null;
                if (!benchBackend.Connected || string.IsNullOrEmpty(benchFixtures) || !WebCamTexture.devices.Any(d => d.name == benchDevice))
                { Debug.LogError("Recording verification needs a connected backend, camera and fixtures."); Application.Quit(1); yield break; }
                // Verification must not leave a temporary fixture selected on next launch.
                string[] benchKeys = { "sakura-selected-model", "sakura.output.quality", "sakura.output.capture-fps" };
                var savedKeys = benchKeys.Select(k => PlayerPrefs.HasKey(k)).ToArray();
                string savedAvatar = PlayerPrefs.GetString(benchKeys[0]);
                int savedQuality = PlayerPrefs.GetInt(benchKeys[1]), savedRate = PlayerPrefs.GetInt(benchKeys[2]);
                Application.quitting += () =>
                {
                    PlayerPrefs.SetString(benchKeys[0], savedAvatar);
                    PlayerPrefs.SetInt(benchKeys[1], savedQuality);
                    PlayerPrefs.SetInt(benchKeys[2], savedRate);
                    for (int i = 0; i < benchKeys.Length; ++i)
                        if (!savedKeys[i]) PlayerPrefs.DeleteKey(benchKeys[i]);
                    PlayerPrefs.Save();
                };
                bool recordingFailed = false;
                benchOutput.SetQuality(SakuraOutput.Quality.High);
                benchOutput.SetFrameRate(60);
                benchOutput.FullHd = true;
                benchTracking.StartSelectedTracking(benchDevice);
                deadline = Time.realtimeSinceStartup + 90;
                while (benchTracking.DetectedFaces < 15 && Time.realtimeSinceStartup < deadline) yield return null;
                if (benchTracking.DetectedFaces < 15)
                { Debug.LogError("No face stream: " + benchTracking.Status); benchTracking.StopTracking(); Application.Quit(1); yield break; }
                foreach (var benchModel in benchFixtures.Split('|'))
                {
                    if (benchViewport.LoadedModelPath != benchModel)
                    {
                        var benchLoad = benchViewport.LoadModel(benchBackend.SourceFolder, benchModel);
                        while (!benchLoad.IsCompleted) yield return null;
                        if (benchLoad.IsFaulted || benchViewport.LoadedModelPath != benchModel)
                        { recordingFailed = true; Debug.LogError("Recording fixture failed: " + benchViewport.LastImportError); continue; }
                    }
                    yield return new WaitForSecondsRealtime(5);
                    Debug.Log("Recording fixture " + benchViewport.LoadedFormat + " " + benchModel);
                    long facesAtStart = benchTracking.DetectedFaces; benchOutput.StartRecordingTest(60);
                    var timings = new System.Collections.Generic.List<float>(8192);
                    int collections = GC.CollectionCount(0);
                    double checkpoint = Time.realtimeSinceStartupAsDouble + 5; long capturedAtStart = benchOutput.CapturedFrames;
                    while (benchOutput.Recording)
                    {
                        yield return null;
                        timings.Add(Time.unscaledDeltaTime * 1000);
                        if (Time.realtimeSinceStartupAsDouble >= checkpoint)
                        {
                            Debug.Log($"Checkpoint {timings.Count} rendered, {benchOutput.CapturedFrames - capturedAtStart} captured");
                            checkpoint += 5;
                        }
                    }
                    int gcCount = GC.CollectionCount(0) - collections;
                    if (timings.Count > 0)
                    {
                        timings.Sort();
                        Debug.Log($"Render stats {benchViewport.LoadedFormat} {1000 / timings.Average():F1} fps, median {timings[timings.Count / 2]:F2} ms, p95 {timings[(int)(timings.Count * .95)]:F2} ms, >33 ms {timings.Count(t => t > 33.33f)}, GC {gcCount}");
                    }
                    while (benchOutput.SavingRecording) yield return null;
                    if (benchOutput.RecordingTestResult?.StartsWith("Test saved") != true || benchTracking.DetectedFaces == facesAtStart) { recordingFailed = true; Debug.LogError("Recording or tracking failed: " + benchOutput.RecordingTestResult); }
                }
                benchTracking.StopTracking();
                Application.Quit(recordingFailed ? 1 : 0);
                yield break;
            }
            if (Environment.GetCommandLineArgs().Contains("--sakura-verify-compact"))
            {
                var nativeWindow = studio.GetComponent<SakuraWindow>();
                var document = studio.GetComponent<UIDocument>();
                var ui = document.rootVisualElement;
                var rows = new JArray();
                foreach (var width in new[] { 980, 800, 700, 620, 560, 480, 430 })
                {
                    Screen.SetResolution(width, 820, FullScreenMode.Windowed);
                    yield return new WaitForSecondsRealtime(1.4f);
                    rows.Add(WindowRow(nativeWindow, ui, document, width, "before"));
                    ToggleCharacter(studio); yield return new WaitForSecondsRealtime(1.2f);
                    rows.Add(WindowRow(nativeWindow, ui, document, width, "transparent"));
                    yield return Shot(folder, "compact-" + width + ".png");
                    ToggleCharacter(studio); yield return new WaitForSecondsRealtime(1f);
                }
                report["compactRows"] = rows;
                File.WriteAllText(Path.Combine(folder, "compact-window.json"), report.ToString());
                Application.Quit();
                yield break;
            }
            if (Environment.GetCommandLineArgs().Contains("--sakura-verify-avatar-speech"))
            {
                var speechBackend = studio.GetComponent<SakuraBackend>();
                var speechViewport = studio.GetComponent<SakuraAvatarViewport>();
                deadline = Time.realtimeSinceStartup + 90;
                while ((!speechBackend.Connected || !speechViewport.HasAvatar || speechViewport.Loading)
                    && Time.realtimeSinceStartup < deadline) yield return null;
                if (!speechBackend.Connected || !speechViewport.HasAvatar) report["error"] = "Backend or startup avatar is unavailable.";
                else
                {
                    var original = speechViewport.LoadedModelPath;
                    report["initialAvatar"] = new JObject();
                    yield return VerifyAvatarSpeech(studio, (JObject)report["initialAvatar"]);
                    var fixtures = new[]
                    {
                        (format: "VRM", path: "vrm/ArisuMaid.vrm", key: "vrmAvatar"),
                        (format: "Live2D", path: "live2d/Amika/AmikaV4.model3.json", key: "live2dAvatar")
                    };
                    foreach (var fixture in fixtures)
                    {
                        if (speechViewport.LoadedFormat == fixture.format ||
                            !File.Exists(Path.Combine(speechBackend.SourceFolder, "models", fixture.path))) continue;
                        var load = speechViewport.LoadModel(speechBackend.SourceFolder, fixture.path);
                        while (!load.IsCompleted) yield return null;
                        if (speechViewport.LoadedFormat == fixture.format)
                        {
                            var sample = new JObject();
                            report[fixture.key] = sample;
                            yield return VerifyAvatarSpeech(studio, sample);
                        }
                        else report[fixture.key + "Error"] = speechViewport.LastImportError;
                    }
                    if (speechViewport.LoadedModelPath != original)
                    {
                        var restore = speechViewport.LoadModel(speechBackend.SourceFolder, original);
                        while (!restore.IsCompleted) yield return null;
                    }
                }
                File.WriteAllText(Path.Combine(folder, "avatar-speech-player.json"), report.ToString());
                yield break;
            }
            Screen.SetResolution(1440, 900, FullScreenMode.Windowed);
            yield return new WaitForSecondsRealtime(0.4f);
            report["splashPresent"] = studio.GetComponent<UIDocument>().rootVisualElement.Q("startup-splash") != null;
            yield return Shot(folder, "match-splash.png");
            var backend = studio.GetComponent<SakuraBackend>(); var viewport = studio.GetComponent<SakuraAvatarViewport>(); var window = studio.GetComponent<SakuraWindow>();
            while ((!backend.Connected || viewport.Loading || !SakuraInstances.IsSecondary && !viewport.HasAvatar) && Time.realtimeSinceStartup < deadline) yield return null;
            report["connected"] = backend.Connected; report["mode"] = studio.CurrentMode;
            report["catalogCount"] = studio.CharacterCount;
            if (!SakuraInstances.IsSecondary && !viewport.HasAvatar && backend.Connected)
            {
                // Give the normal startup model load a moment before substituting the test fixture.
                yield return new WaitForSecondsRealtime(5);
            }
            if (!SakuraInstances.IsSecondary && !viewport.HasAvatar && backend.Connected)
            {
                var live2d = viewport.LoadModel(backend.SourceFolder, "live2d/Amika/AmikaV4.model3.json");
                while (!live2d.IsCompleted) yield return null;
                report["live2dImportError"] = viewport.LastImportError;
                yield return new WaitForSecondsRealtime(1);
            }
            if (!SakuraInstances.IsSecondary && !viewport.HasAvatar && backend.Connected)
            {
                var load = viewport.LoadModel(backend.SourceFolder, "pmx/Ringo/Ringo.pmx");
                while (!load.IsCompleted) yield return null;
                report["fixtureImportError"] = viewport.LastImportError;
            }
            if (!SakuraInstances.IsSecondary && backend.Connected)
            {
                // VRM shaders are only reached through Shader.Find at runtime, so a build that
                // strips them renders nothing; count real pixels instead of trusting the import.
                var vrm = viewport.LoadModel(backend.SourceFolder, "vrm/ArisuMaid.vrm");
                while (!vrm.IsCompleted) yield return null;
                report["vrmImportError"] = viewport.LastImportError;
                yield return new WaitForSecondsRealtime(1);
                if (viewport.HasAvatar && viewport.LoadedFormat == "VRM")
                {
                    report["vrmVisiblePixels"] = viewport.ReadAvatarPixels(256).Count(pixel => pixel.a > 32);
                    report["vrmShaders"] = new JArray(viewport.AvatarRoot.GetComponentsInChildren<Renderer>()
                        .SelectMany(renderer => renderer.sharedMaterials).Where(material => material != null)
                        .Select(material => material.shader == null ? "null" : material.shader.name).Distinct());
                    yield return Shot(folder, "match-vrm.png");
                }
            }
            report["avatarLoaded"] = viewport.HasAvatar; report["microphoneOff"] = !studio.GetComponent<SakuraVoice>().Listening;
            if (viewport.HasAvatar)
            {
                var greeting = SakuraHandRaising.Play(viewport.AvatarRoot, studio.GetComponent<SakuraAvatarActions>());
                report["greetingPlayed"] = greeting;
                yield return new WaitForSecondsRealtime(1.2f);
                yield return Shot(folder, "match-greeting.png");
                yield return new WaitForSecondsRealtime(3.2f);
                var danceActions = studio.GetComponent<SakuraAvatarActions>();
                if (danceActions != null && danceActions.Gesture("disco"))
                {
                    yield return new WaitForSecondsRealtime(1.3f);
                    yield return Shot(folder, "match-dance.png");
                    danceActions.Stop();
                    yield return new WaitForSecondsRealtime(.4f);
                }
            }
            if (SakuraInstances.IsVtuber)
            {
                studio.SwitchMode("Companion"); report["standaloneModeIsolated"] = studio.CurrentMode == "VTuber";
                report["freshSecondary"] = !SakuraInstances.IsSecondary || !viewport.HasAvatar && studio.GetComponent<SakuraStage>().Settings.items.Count == 0;
            }
            else
            {
                Screen.SetResolution(460, 740, FullScreenMode.Windowed); yield return new WaitForSecondsRealtime(1);
                studio.SwitchMode("Companion"); window.SetTransparent(true); yield return new WaitForEndOfFrame(); yield return null;
                report["transparent"] = window.NativeWindowState();
                var root = studio.GetComponent<UIDocument>().rootVisualElement;
                report["transparentUiAlpha"] = root.resolvedStyle.backgroundColor.a;
                report["compactMicrophone"] = root.Q("compact-microphone")?.resolvedStyle.display == DisplayStyle.Flex;
                var before = window.NativeWindowState(); studio.SwitchMode("Agent"); yield return new WaitForSecondsRealtime(.5f);
                report["agentOpaque"] = !window.Transparent && root.resolvedStyle.backgroundColor.a > .99f;
                studio.SwitchMode("Companion"); yield return new WaitForSecondsRealtime(.5f);
                report["transparentRestored"] = window.Transparent;
                var restored = window.NativeWindowState();
                report["compactGeometryRestored"] = before["bounds"]?["width"]?.Value<int>() == restored["bounds"]?["width"]?.Value<int>() && before["bounds"]?["height"]?.Value<int>() == restored["bounds"]?["height"]?.Value<int>();
                window.SetTransparent(false); yield return new WaitForEndOfFrame();
                ScreenCapture.CaptureScreenshot(Path.Combine(folder, "built-companion-compact.png")); yield return new WaitForSecondsRealtime(.2f);
            }
            if (!SakuraInstances.IsVtuber)
            {
                Screen.SetResolution(1440, 900, FullScreenMode.Windowed);
                window.SetTransparent(false); studio.SwitchMode("Companion");
                yield return new WaitForSecondsRealtime(1f);
                var uiRoot = studio.GetComponent<UIDocument>().rootVisualElement;
                var startupVoiceModal = typeof(SakuraStudio).GetField("voiceModal", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(studio) as VisualElement;
                if (startupVoiceModal != null) startupVoiceModal.style.display = DisplayStyle.None;
                yield return new WaitForSecondsRealtime(.2f);
                yield return Shot(folder, "match-chat.png");
                studio.ShowPanel("Character"); yield return new WaitForSecondsRealtime(.8f); yield return Shot(folder, "match-models.png");
                studio.ShowPanel("Settings"); yield return new WaitForSecondsRealtime(1f); yield return Shot(folder, "match-settings.png");
                var modelsTab = uiRoot.Q(className: "settings-tabs").Query<Button>().ToList().Find(b => (string)b.userData == "Models");
                if (modelsTab != null)
                {
                    var field = typeof(Button).GetField("m_Clickable", BindingFlags.NonPublic | BindingFlags.Instance);
                    var clickable = field?.GetValue(modelsTab);
                    var invoke = clickable?.GetType().GetMethod("Invoke", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(EventBase) }, null);
                    invoke?.Invoke(clickable, new object[] { new ClickEvent() });
                    yield return new WaitForSecondsRealtime(.8f); yield return Shot(folder, "match-settings-models.png");
                    report["settingsModelsTab"] = invoke != null;
                }
                studio.ShowPanel("Voice & speech"); yield return new WaitForSecondsRealtime(.8f); yield return Shot(folder, "match-voice.png");
                studio.ShowPanel("Camera"); yield return new WaitForSecondsRealtime(.8f); yield return Shot(folder, "match-camera.png");
                studio.ShowPanel("Background"); yield return new WaitForSecondsRealtime(.8f); yield return Shot(folder, "match-background.png");
                studio.ShowPanel("Model Settings"); yield return new WaitForSecondsRealtime(.8f); yield return Shot(folder, "match-model-settings.png");
                studio.ShowPanel("Memory & privacy"); yield return new WaitForSecondsRealtime(.8f); yield return Shot(folder, "match-memory.png");
                var voiceModal = typeof(SakuraStudio).GetField("voiceModal", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(studio) as VisualElement;
                if (voiceModal != null)
                {
                    if (typeof(SakuraStudio).GetField("voiceMessage", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(studio) is Label msg)
                        msg.text = "Downloading local Kokoro speech files… 42%";
                    voiceModal.style.display = DisplayStyle.Flex;
                    yield return new WaitForSecondsRealtime(.3f);
                    yield return Shot(folder, "match-voicemodal.png");
                    voiceModal.style.display = DisplayStyle.None;
                    report["voiceModalForced"] = true;
                }
                report["panelsCaptured"] = true;
            }
            if (!SakuraInstances.IsVtuber && Environment.GetCommandLineArgs().Contains("--sakura-verify-voice"))
                yield return VerifyVoice(backend, studio.GetComponent<SakuraVoice>(), report);
            Finish(report, folder);
        }
        static IEnumerator VerifyAvatarSpeech(SakuraStudio studio, JObject report)
        {
            var viewport = studio.GetComponent<SakuraAvatarViewport>();
            report["format"] = viewport.LoadedFormat;
            report["automaticGender"] = viewport.ImportedVoiceGender;
            yield return VerifyVoice(studio.GetComponent<SakuraBackend>(), studio.GetComponent<SakuraVoice>(), report, expressive: true);
        }

        static IEnumerator VerifyVoice(SakuraBackend backend, SakuraVoice voice, JObject report, bool expressive = false)
        {
            string response = null, failure = null; bool done = false;
            backend.Api("/api/unity/start-services", "{}", (json, error) => { failure = error; done = true; });
            float deadline = Time.realtimeSinceStartup + 120;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            if (!done || failure != null) { report["voiceError"] = failure ?? "Voice services timed out."; yield break; }
            done = false;
            var request = new JObject { ["text"] = expressive ? "That's great! Ready to go? Let's do it." : "Sakura voice playback check." };
            if (expressive) request["emotion"] = "casual_happy";
            backend.Api("/api/tts/speak", request.ToString(), (json, error) => { response = json; failure = error; done = true; });
            deadline = Time.realtimeSinceStartup + 120;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            if (!done || failure != null) { report["voiceError"] = failure ?? "TTS timed out."; yield break; }
            string audio = null;
            string mood = null;
            try
            {
                var speech = JObject.Parse(response);
                audio = speech.Value<string>("audio");
                if (speech["performance"] is JObject performance)
                {
                    mood = performance.Value<string>("emotion");
                    report["speechPerformance"] = performance;
                }
            }
            catch (Exception) { failure = "TTS response was not JSON."; }
            if (!SakuraBackend.ValidAudioPath(audio)) { report["voiceError"] = failure ?? "TTS returned no local audio."; yield break; }
            report["ttsGeneratedAudio"] = true;
            if (expressive) voice.PlayReply(audio, mood); else voice.PlayCohost(audio);
            deadline = Time.realtimeSinceStartup + 15;
            while (!voice.Speaking && Time.realtimeSinceStartup < deadline) yield return null;
            report["voicePlaybackStarted"] = voice.Speaking;
            report["voiceListenerActive"] = FindObjectsByType<AudioListener>(FindObjectsSortMode.None).Any(item => item.isActiveAndEnabled);
            if (!voice.Speaking) { report["voiceError"] = voice.Status; yield break; }
            report["voiceClipSeconds"] = voice.SpeechSource.clip.length;
            var lips = voice.GetComponent<SakuraLipSync>();
            var viewport = voice.GetComponent<SakuraAvatarViewport>();
            var rig = viewport?.AvatarRoot?.GetComponent<SakuraLipSyncRig>();
            var expressions = viewport?.Expressions;
            float peak = 0; bool applied = false, moodApplied = false;
            while (voice.Speaking && Time.realtimeSinceStartup < deadline)
            {
                yield return new WaitForEndOfFrame();
                peak = Mathf.Max(peak, lips != null ? lips.Level : 0);
                applied |= rig != null && rig.AppliedForVerification;
                moodApplied |= expressions != null && expressions.ReplyExpressionApplied;
            }
            report["lipEnvelopePeak"] = peak;
            report["speechMouthApplied"] = applied;
            if (expressive) report["speechExpressionApplied"] = moodApplied;
        }
        static void ToggleCharacter(SakuraStudio studio) =>
            typeof(SakuraStudio).GetMethod("ToggleCharacterOnly", BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(studio, null);
        static JObject WindowRow(SakuraWindow window, VisualElement ui, UIDocument document, int width, string phase)
        {
            var settings = document.panelSettings;
            return new JObject
            {
                ["width"] = width, ["phase"] = phase, ["screen"] = Screen.width,
                ["panelWidth"] = (int)ui.layout.width, ["panelHeight"] = (int)ui.layout.height,
                ["scale"] = settings == null ? 0 : Math.Round(settings.scale, 3),
                ["scaleMode"] = settings == null ? "none" : settings.scaleMode.ToString(),
                ["compact"] = ui.ClassListContains("compact"),
                ["characterOnly"] = ui.ClassListContains("character-only"),
                ["state"] = window.NativeWindowState()
            };
        }
        static IEnumerator Shot(string folder, string name)
        {
            yield return new WaitForEndOfFrame();
            ScreenCapture.CaptureScreenshot(Path.Combine(folder, name));
            yield return new WaitForSecondsRealtime(0.3f);
        }
        static void Finish(JObject report, string folder)
        {
            var failures = new JArray();
            void Require(bool passed, string name) { if (!passed) failures.Add(name); }
            Require(report.Value<bool>("connected"), "desktop backend connection");
            Require(report.Value<int>("vrmVisiblePixels") > 0, "visible VRM pixels");
            Require(report.Value<bool>("microphoneOff"), "microphone starts disabled");
            if (SakuraInstances.IsVtuber)
                Require(report.Value<bool>("standaloneModeIsolated"), "standalone VTuber stays in VTuber mode");
            else
            {
                Require(report.Value<bool>("transparentRestored"), "Companion transparency restores");
                Require(report.Value<bool>("compactGeometryRestored"), "Companion compact dimensions restore");
            }
            report["failedChecks"] = failures;
            report["passed"] = failures.Count == 0;
            string file = Path.Combine(folder, "built-" + report.Value<string>("edition") + "-" + SakuraInstances.Index + ".json");
            File.WriteAllText(file, report.ToString()); Debug.Log("Owned player verification written to " + file);
            var arguments = Environment.GetCommandLineArgs();
            if (!arguments.Contains("--sakura-verify-hold"))
                Application.Quit(arguments.Contains("--sakura-verify-strict") && failures.Count > 0 ? 1 : 0);
        }
    }
}
#endif
