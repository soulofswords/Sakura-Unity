using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Newtonsoft.Json.Linq;

namespace Sakura.Unity
{
    public sealed class SakuraOutput : MonoBehaviour
    {
        public enum Quality { Low, Balanced, High }
        public event Action Changed;
        public SakuraBackend Backend { get; private set; }
        public SakuraAvatarViewport Viewport { get; private set; }
        public string Status { get; private set; } = "Outputs are off.";
        public Quality Preset { get; private set; } = Quality.Balanced;
        public int FrameRate { get; private set; } = 30;
        public bool LowPower { get; private set; }
        public int CompactFrameRate { get; private set; } = 30;
        public bool Recording => recorder != null;
        public bool CaptureActive => Recording || SavingRecording || screenshot || externalOutput ||
            Array.Exists(Channels, channel => channel.Enabled || channel.Busy) || motionRecorder?.Recording == true;
        public bool SavingRecording { get; private set; }
        public string EncoderPath { get; set; }
        public long CapturedFrames { get; private set; }
        public long SkippedFrames { get; private set; }
        public string RecordingTestResult { get; private set; }
        public string MediaFolder => Path.Combine(Application.persistentDataPath, "Captures");
        public sealed class Channel
        {
            public readonly string Id, Header;
            public bool Enabled { get; internal set; }
            public bool Busy { get; internal set; }
            public long Frames { get; internal set; }
            public double LastAcceptedAt { get; internal set; } = -1;
            internal string Token;
            internal int Generation;
            internal bool Uploading;
            internal Channel(string id, string header) { Id = id; Header = header; }
        }
        public readonly Channel[] Channels = { new Channel("spout", "x-spout-session"), new Channel("ndi", "x-ndi-session"), new Channel("virtual-camera", "x-camera-session") };
        public bool NdiActive => Array.Find(Channels, value => value.Id == "ndi")?.Enabled == true;
        public bool NdiUseCustomResolution { get; private set; }
        public Vector2Int NdiResolution { get; private set; } = new Vector2Int(1920, 1080);
        private RenderTexture capture;
        private Material backgroundComposite;
        public bool FullHd { get; set; }
        private double testStarted;
        private long trackingStart, facesStart;
        private SakuraTracking testTracking;
        private static readonly ArrayPool<byte> RecordingBuffers = ArrayPool<byte>.Create(8 * 1024 * 1024, 18);
        private const int MaxRecordingReadbacks = 4;
        // File recording can absorb brief stalls. Live streams keep their lower latency.
        private const double RecordingRecoverySeconds = .25;
        private int readbacks;
        private bool screenshot, dead;
        private bool compact, focused = true, minimized, externalOutput;
        private Camera suspendedCamera;
        private double nextFrame;
        private Recorder recorder, draining;
        private Action finishDrain;
        private double drainDeadline;
        private SakuraMotionRecorder motionRecorder;
        private double recordingTestEnds;
        private long recordingTestSkips;
        private readonly ConcurrentQueue<Action> actions = new ConcurrentQueue<Action>();
        public void Initialize(SakuraBackend backend, SakuraAvatarViewport viewport)
        {
            Backend = backend; Viewport = viewport; EncoderPath = FindEncoder();
            motionRecorder = GetComponent<SakuraMotionRecorder>();
            LowPower = PlayerPrefs.GetInt("sakura.output.low-power", 0) != 0;
            CompactFrameRate = SavedFrameRate("sakura.output.compact-fps");
            FrameRate = SavedFrameRate("sakura.output.capture-fps");
            SetQuality((Quality)Mathf.Clamp(PlayerPrefs.GetInt("sakura.output.quality", 1), 0, 2));
        }
        public static Vector2Int Dimensions(int width, int height, int maxSide)
        {
            if (width <= 0 || height <= 0 || maxSide < 2) throw new ArgumentException("Invalid output dimensions.");
            float scale = Mathf.Min(1, maxSide / (float)Mathf.Max(width, height));
            return new Vector2Int(Mathf.Max(2, ((int)(width * scale)) & ~1), Mathf.Max(2, ((int)(height * scale)) & ~1));
        }
        public void SetQuality(Quality quality)
        {
            if (!Enum.IsDefined(typeof(Quality), quality)) throw new ArgumentException("Invalid quality preset.");
            if (Recording || SavingRecording) { Report("Stop recording before changing quality."); return; }
            Preset = quality; PlayerPrefs.SetInt("sakura.output.quality", (int)quality);
            QualitySettings.vSyncCount = 0;
            ApplyDesktopBudget();
            Viewport?.SetRenderQuality(quality);
            QualitySettings.shadows = quality == Quality.Low ? ShadowQuality.Disable : ShadowQuality.All;
            QualitySettings.shadowResolution = quality == Quality.High ? ShadowResolution.High : ShadowResolution.Low;
            QualitySettings.lodBias = quality == Quality.Low ? .7f : quality == Quality.High ? 1.5f : 1f;
            Changed?.Invoke();
        }
        public void SetFrameRate(int fps)
        {
            if (fps != 15 && fps != 30 && fps != 60) throw new ArgumentException("Choose 15, 30 or 60 FPS.");
            if (Recording || SavingRecording) { Report("Stop recording before changing the capture rate."); return; }
            foreach (var channel in Channels) if (channel.Enabled || channel.Busy) { Report("Stop streaming before changing the capture rate."); return; }
            FrameRate = fps; nextFrame = 0;
            PlayerPrefs.SetInt("sakura.output.capture-fps", fps);
            Changed?.Invoke();
        }
        private static int SavedFrameRate(string key)
        {
            int value = PlayerPrefs.GetInt(key, 30);
            return value == 15 || value == 60 ? value : 30;
        }
        public void SetLowPower(bool enabled)
        {
            LowPower = enabled;
            PlayerPrefs.SetInt("sakura.output.low-power", enabled ? 1 : 0);
            Changed?.Invoke();
        }
        public void SetCompactFrameRate(int fps)
        {
            if (fps != 15 && fps != 30 && fps != 60) throw new ArgumentException("Choose 15, 30 or 60 FPS.");
            CompactFrameRate = fps;
            PlayerPrefs.SetInt("sakura.output.compact-fps", fps);
            Changed?.Invoke();
        }
        public void SetDesktopState(bool compact, bool focused, bool minimized, bool externalOutput)
        {
            this.compact = compact;
            this.focused = focused;
            this.minimized = minimized;
            this.externalOutput = externalOutput;
        }
        public static (int frameRate, bool suspendAvatar) DesktopBudget(
            int normalRate, int compactRate, bool lowPower, bool compact, bool focused, bool minimized, int captureRate)
        {
            if (captureRate > 0) return (Math.Max(normalRate, captureRate), false);
            if (!lowPower) return (normalRate, false);
            if (minimized) return (Math.Min(normalRate, 10), true);
            int rate = compact ? Math.Min(normalRate, compactRate) : normalRate;
            return (focused ? rate : Math.Min(rate, 30), false);
        }
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        // The handle disappears on exit, even if VTuber crashes. Never persist the cap.
        private const string CaptureSignal = @"Local\Sakura.VTuber.Recording60";
        private System.Threading.Mutex captureSignal;
        // Register only the render-driving thread, for the duration of capture.
        [System.Runtime.InteropServices.DllImport("avrt.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr AvSetMmThreadCharacteristics(string taskName, ref uint taskIndex);
        [System.Runtime.InteropServices.DllImport("avrt.dll")]
        private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
        private IntPtr recordingTask;

        private void ReleaseRecordingBudget()
        {
            if (recordingTask != IntPtr.Zero)
            {
                AvRevertMmThreadCharacteristics(recordingTask);
                recordingTask = IntPtr.Zero;
            }
            captureSignal?.Dispose();
            captureSignal = null;
        }
        private bool? standalone;
        private bool sharingGpu;
        private double nextSignalCheck;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        private int processId;

        private bool CompanionPreviewOnly(int captureRate)
        {
            if (standalone ??= SakuraInstances.IsVtuber) return false;
            double now = Time.realtimeSinceStartupAsDouble;
            if (now >= nextSignalCheck)
            {
                nextSignalCheck = now + .5;
                bool active = false;
                try
                {
                    if (System.Threading.Mutex.TryOpenExisting(CaptureSignal, out var signal))
                    {
                        signal.Dispose();
                        active = true;
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
                catch (System.Threading.WaitHandleCannotBeOpenedException) { }
                if (processId == 0)
                {
                    using var self = Process.GetCurrentProcess();
                    processId = self.Id;
                }
                GetWindowThreadProcessId(GetForegroundWindow(), out uint owner);

                active &= minimized || owner != processId;
                if (active != sharingGpu) UnityEngine.Debug.Log($"Companion background recording budget: {active}, output {captureRate}");
                sharingGpu = active;
            }
            return sharingGpu && captureRate == 0;
        }
#endif
        private bool ApplyDesktopBudget()
        {
            if (Application.isMobilePlatform) return false;
            int normalRate = Preset == Quality.Low ? 30 : 60;
            bool capturing = Recording;
            foreach (var channel in Channels) capturing |= channel.Enabled || channel.Busy;
            int captureRate = capturing ? FrameRate : screenshot || externalOutput ? normalRate : 0;
            if (motionRecorder != null && motionRecorder.Recording) captureRate = Math.Max(30, captureRate);
            var budget = DesktopBudget(normalRate, CompactFrameRate, LowPower, compact, focused, minimized, captureRate);
            // Leave headroom for tracking and GPU callbacks without changing the media clock.
            int renderRate = Recording && FrameRate == 60 ? (FullHd ? 90 : 120) : budget.frameRate;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (CompanionPreviewOnly(captureRate)) renderRate = Math.Min(15, renderRate);
#endif
            if (Application.targetFrameRate != renderRate) Application.targetFrameRate = renderRate;
            if (!budget.suspendAvatar) return RestoreAvatarCamera();
            var camera = Viewport?.RenderCamera;
            if (camera != null && camera.enabled)
            {
                camera.enabled = false;
                suspendedCamera = camera;
            }
            return false;
        }
        private bool RestoreAvatarCamera()
        {
            if (suspendedCamera == null) return false;
            suspendedCamera.enabled = true;
            suspendedCamera = null;
            return true;
        }
        private void OnDisable() => RestoreAvatarCamera();
        public void SetNdiResolution(bool custom, int width, int height)
        {
            if (custom && (width < 256 || width > 2560 || height < 256 || height > 2560 || width % 16 != 0 || height % 8 != 0)) throw new ArgumentException("NDI dimensions must be 256-2560, width divisible by 16 and height by 8.");
            NdiUseCustomResolution = custom; if (custom) NdiResolution = new Vector2Int(width, height);
        }
        public void Configure(string id, bool enabled, string sender = "Sakura")
        {
            var channel = Array.Find(Channels, value => value.Id == id);
            if (channel == null) throw new ArgumentException("Unknown output.");
            if (channel.Busy) { Report("Wait for the current output request."); return; }
            if (enabled && (Viewport == null || !Viewport.HasAvatar)) { Report("Load a character before starting output."); return; }
            if (enabled && id == "virtual-camera" && recorder != null && (recorder.Size.x > 1280 || recorder.Size.y > 1280)) { Report("Stop the high-resolution recording before enabling the virtual camera."); return; }
            if (enabled && !SystemInfo.supportsAsyncGPUReadback) { Report("This GPU does not support asynchronous capture."); return; }
            channel.Busy = true; channel.Uploading = false; int generation = ++channel.Generation;
            Backend.Api("/api/" + id + "/configure", new JObject { ["enabled"] = enabled, ["name"] = sender, ["fps"] = FrameRate }.ToString(), (json, error) =>
            {
                if (dead || generation != channel.Generation) return;
                channel.Busy = false; channel.Enabled = false; channel.Token = null;
                channel.Frames = 0; channel.LastAcceptedAt = -1;
                if (error != null) { Report(error); return; }
                try
                {
                    var reply = JObject.Parse(json); channel.Enabled = reply.Value<bool>("enabled"); channel.Token = reply.Value<string>("token");
                    if (channel.Enabled && string.IsNullOrEmpty(channel.Token)) { channel.Enabled = false; Report("Output returned no session; enable it again."); return; }
                    Report(channel.Enabled ? id + " sender started. Waiting for frames." : id + " stopped.");
                }
                catch (Exception) { channel.Enabled = false; Report("The output returned an invalid response."); }
            }); Changed?.Invoke();
        }
        public void Screenshot()
        {
            if (Viewport == null || !Viewport.HasAvatar) { Report("Load a character before taking a screenshot."); return; }
            if (!SystemInfo.supportsAsyncGPUReadback) { Report("This GPU does not support asynchronous capture."); return; }
            screenshot = true; Report("Capturing transparent PNG…");
        }
        private void Report(string value) { Status = value; Changed?.Invoke(); }
        private void Update()
        {
            while (actions.TryDequeue(out var action)) action();
            if (draining != null && (draining.Pending == 0 || Time.realtimeSinceStartupAsDouble >= drainDeadline))
            {
                draining = null;
                var finish = finishDrain;
                finishDrain = null;
                finish();
            }
            if (recorder != null && (recorder.Finished || (recordingTestEnds > 0 && Time.realtimeSinceStartupAsDouble >= recordingTestEnds))) StopRecording();
            // A resumed camera needs one render before its texture can be captured.
            if (ApplyDesktopBudget()) return;
            if (Viewport == null || Viewport.OutputTexture == null || !Viewport.HasAvatar) return;
            bool stream = false; foreach (var channel in Channels) if (channel.Enabled && !channel.Busy) stream = true;
            if (!screenshot && !Recording && !stream) { nextFrame = 0; return; }
            // Drive recording and the encoder from the same monotonic clock. The first
            // render can arrive late after allocating the 1080p target.
            double now = recorder != null ? recorder.ElapsedSeconds : Time.unscaledTimeAsDouble;
            if (Application.targetFrameRate != FrameRate && now < nextFrame) return;
            if (Application.targetFrameRate == FrameRate) nextFrame = 0;
            double interval = 1.0 / FrameRate;
            // Keep the capture cadence across small render timing variations.
            double recovery = recorder != null && !stream ? RecordingRecoverySeconds : .1;
            if (nextFrame == 0 && recorder != null && now < recovery) nextFrame = interval;
            else nextFrame = nextFrame == 0 || now - nextFrame > recovery ? now + interval : nextFrame + interval;
            var recording = recorder;
            bool recordingOnly = recording != null && !screenshot && !stream;
            if (readbacks >= (recordingOnly ? MaxRecordingReadbacks : 1)) { SkippedFrames++; return; }
            var source = Viewport.OutputTexture;
            int side = Preset == Quality.Low ? 640 : Preset == Quality.High ? 1920 : 1280;
            // The source virtual camera accepts dimensions no larger than 1280.
            foreach (var channel in Channels) if (channel.Id == "virtual-camera" && channel.Enabled) side = Mathf.Min(side, 1280);
            var size = recorder != null ? recorder.Size : Dimensions(source.width, source.height, side);
            if (recorder == null && NdiActive && NdiUseCustomResolution) size = NdiResolution;
            if (capture == null || capture.width != size.x || capture.height != size.y)
            {
                if (readbacks > 0) { SkippedFrames++; return; }
                if (capture != null) { capture.Release(); Destroy(capture); }
                capture = new RenderTexture(size.x, size.y, 0, RenderTextureFormat.ARGB32); capture.Create();
            }
            bool shot = screenshot;
            bool flip = SystemInfo.graphicsUVStartsAtTop;
            bool srgb = capture.sRGB;
            screenshot = false;
            readbacks++;
            var backdrop = GetComponent<SakuraBackdrop>();
            if (backgroundComposite == null) backgroundComposite = new Material(Resources.Load<Shader>("Sakura/BackdropComposite"));
            if (backdrop != null && (backdrop.SolidOutput || backdrop.OutputMedia != null))
            {
                backgroundComposite.SetColor("_Background", backdrop.SolidOutput ? backdrop.Colour : Color.clear);
                var media = backdrop.OutputMedia;
                backgroundComposite.SetTexture("_Media", media);
                backgroundComposite.SetFloat("_UseMedia", media != null ? 1 : 0);
                float mediaAspect = media == null ? 1 : media.width / (float)Mathf.Max(1, media.height);
                float aspect = size.x / (float)size.y;
                backgroundComposite.SetVector("_MediaScale", new Vector4(Mathf.Min(1, aspect / mediaAspect), Mathf.Min(1, mediaAspect / aspect), 0, 0));
            }
            else
            {
                backgroundComposite.SetColor("_Background", Color.clear);
                backgroundComposite.SetFloat("_UseMedia", 0);
            }
            float sourceAspect = source.width / (float)Mathf.Max(1, source.height);
            float targetAspect = size.x / (float)Mathf.Max(1, size.y);
            Vector2 avatarCrop = sourceAspect > targetAspect ? new Vector2(1, targetAspect / sourceAspect) : new Vector2(sourceAspect / targetAspect, 1);
            backgroundComposite.SetVector("_MainTexScale", new Vector4(avatarCrop.x, avatarCrop.y, 0, 0));
            backgroundComposite.SetFloat("_RecordingFrame", recordingOnly ? 1 : 0);
            backgroundComposite.SetFloat("_FlipRecordingY", recordingOnly && flip ? 1 : 0);
            Graphics.Blit(source, capture, backgroundComposite);
            if (recording != null) recording.Pending++;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR && !ENABLE_UNITY_COLLECTIONS_CHECKS
            if (recordingOnly)
            {
                RequestRecordingFrame(recording);
                return;
            }
#endif
            AsyncGPUReadback.Request(capture, 0, TextureFormat.RGBA32, request =>
            {
                readbacks--;
                if (recording != null) recording.Pending--;
                if (dead) { if (readbacks == 0 && capture != null) { capture.Release(); Destroy(capture); capture = null; } return; }
                if (request.hasError) { if (shot) Report("GPU screenshot readback failed."); else StopFailedOutputs("GPU output readback failed."); return; }
                var data = request.GetData<byte>();
                if (recordingOnly)
                {
                    if (recording != recorder && recording != draining) return;
                    var frame = RecordingBuffers.Rent(data.Length);
                    NativeArray<byte>.Copy(data, 0, frame, 0, data.Length);
                    recording.Submit(frame, pooled: true);
                    CapturedFrames++;
                    return;
                }
                var bytes = data.ToArray();
                // GPU readback is bottom-up on OpenGL, top-down on D3D/Metal.
                if (flip) FlipRows(bytes, size.x, size.y);
                CapturedFrames++;
                bool sameRecording = recording != null && (recording == recorder || recording == draining) && recording.Size == size;
                if (sameRecording || shot)
                {
                    // Stream senders need the original frame; the encoder can own it otherwise.
                    var straight = Array.Exists(Channels, channel => channel.Enabled && !channel.Busy && !channel.Uploading)
                        ? (byte[])bytes.Clone() : bytes;
                    StraightAlpha(straight, srgb);
                    if (sameRecording) recording.Submit(straight);
                    if (shot) SavePng(straight, size.x, size.y);
                }
                foreach (var channel in Channels)
                {
                    if (!stream || !channel.Enabled || channel.Busy || channel.Uploading) continue;
                    channel.Uploading = true; int generation = channel.Generation;
                    Backend.UploadOutput("/api/" + channel.Id + "/frame?width=" + size.x + "&height=" + size.y, bytes, "application/octet-stream", channel.Header, channel.Token, (json, error) =>
                    {
                        if (dead || generation != channel.Generation) return;
                        channel.Uploading = false;
                        if (error != null) { channel.Enabled = false; channel.Token = null; Report(channel.Id + ": " + error); return; }
                        channel.Frames++;
                        channel.LastAcceptedAt = Time.realtimeSinceStartupAsDouble;
                    });
                }
            });
        }
        public static void FlipRows(byte[] bytes, int width, int height)
        {
            int stride = checked(width * 4);
            if (width < 1 || height < 1 || bytes == null || bytes.Length != checked(stride * height)) throw new ArgumentException("Invalid RGBA frame.");
            for (int y = 0; y < height / 2; y++)
                for (int x = 0; x < stride; x++) { int a = y * stride + x, b = (height - 1 - y) * stride + x; byte swap = bytes[a]; bytes[a] = bytes[b]; bytes[b] = swap; }
        }
        public static void StraightAlpha(byte[] pixels, bool srgb)
        {
            if (pixels == null || pixels.Length % 4 != 0) throw new ArgumentException("Use complete RGBA pixels.");
            for (int index = 0; index < pixels.Length; index += 4)
            {
                byte alpha = pixels[index + 3];
                if (alpha == 255) continue;
                for (int channel = 0; channel < 3; channel++)
                {
                    if (alpha == 0) { pixels[index + channel] = 0; continue; }
                    float value = pixels[index + channel] / 255f;
                    if (srgb) value = Mathf.GammaToLinearSpace(value);
                    value = Mathf.Clamp01(value * 255 / alpha);
                    if (srgb) value = Mathf.LinearToGammaSpace(value);
                    pixels[index + channel] = (byte)Mathf.RoundToInt(value * 255);
                }
            }
        }
        private void SavePng(byte[] bytes, int width, int height)
        {
            Texture2D texture = null;
            try
            {
                texture = new Texture2D(width, height, TextureFormat.RGBA32, false); texture.LoadRawTextureData(bytes); texture.Apply();
                // Native media also works without the Python backend, including on mobile.
                Directory.CreateDirectory(MediaFolder); string path = UniqueMediaPath(MediaFolder, ".png");
                File.WriteAllBytes(path, texture.EncodeToPNG()); Report("Screenshot saved: " + path);
            }
            catch (Exception error) { Report("Screenshot failed: " + error.Message); }
            finally { if (texture != null) Destroy(texture); }
        }
        public static string UniqueMediaPath(string folder, string extension) => Path.Combine(folder, "sakura-" + DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + extension);
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR && !ENABLE_UNITY_COLLECTIONS_CHECKS
        // Pin only until the GPU completes. The encoder then owns the ordinary managed
        // array and returns it to the pool after its final use. No second full-frame copy.
        private unsafe void RequestRecordingFrame(Recorder recording)
        {
            int length = checked(capture.width * capture.height * 4);
            byte[] frame = RecordingBuffers.Rent(length);
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(frame, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                var target = global::Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.ConvertExistingDataToNativeArray<byte>(
                    pin.AddrOfPinnedObject().ToPointer(), length, Allocator.None);
                AsyncGPUReadback.RequestIntoNativeArray(ref target, capture, 0, TextureFormat.RGBA32, result =>
                {
                    pin.Free();
                    readbacks--;
                    recording.Pending--;
                    if (!dead && !result.hasError && (recording == recorder || recording == draining))
                    {
                        recording.Submit(frame, pooled: true);
                        CapturedFrames++;
                        return;
                    }
                    RecordingBuffers.Return(frame);
                    if (dead && readbacks == 0 && capture != null) { capture.Release(); Destroy(capture); capture = null; }
                    if (!dead && result.hasError && recording == recorder) StopFailedOutputs("GPU recording failed.");
                });
            }
            catch (Exception ex)
            {
                if (!pin.IsAllocated) throw;
                pin.Free();
                RecordingBuffers.Return(frame);
                readbacks--;
                recording.Pending--;
                StopFailedOutputs("GPU recording failed: " + ex.Message);
            }
        }
#endif
        public void StartRecording()
        {
            if (Recording || SavingRecording) return;
            if (Viewport == null || !Viewport.HasAvatar || Viewport.OutputTexture == null) { Report("Load a character before recording."); return; }
            if (!SystemInfo.supportsAsyncGPUReadback) { Report("This GPU does not support asynchronous capture."); return; }
            if (Application.isMobilePlatform) { Report("Native video recording requires a desktop FFmpeg encoder. PNG capture is available on mobile."); return; }
            try
            {
                if (string.IsNullOrWhiteSpace(EncoderPath) || !Path.IsPathFullyQualified(EncoderPath) || !File.Exists(EncoderPath)) throw new FileNotFoundException("Choose an installed FFmpeg executable to record WebM.");
                if (FullHd && (Preset != Quality.High || Array.Exists(Channels, c => c.Enabled && c.Id == "virtual-camera")))
                    throw new InvalidOperationException("Choose High quality and disable the virtual camera for 1080p.");
                Directory.CreateDirectory(MediaFolder);
                Viewport.SetFullHdRecording(FullHd);
                var source = Viewport.OutputTexture;
                int side = Preset == Quality.Low ? 640 : Preset == Quality.High ? 1920 : 1280;
                foreach (var channel in Channels) if (channel.Id == "virtual-camera" && channel.Enabled) side = Mathf.Min(side, 1280);
                recorder = new Recorder(EncoderPath, UniqueMediaPath(MediaFolder, ".webm"), Dimensions(source.width, source.height, side), FrameRate);
                nextFrame = 0;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                if (FrameRate == 60 && (standalone ??= SakuraInstances.IsVtuber))
                {
                    if (FullHd && Viewport.LoadedFormat == "Live2D")
                    {
                        uint taskIndex = 0;
                        try { recordingTask = AvSetMmThreadCharacteristics("Capture", ref taskIndex); }
                        catch (DllNotFoundException) { }
                        catch (EntryPointNotFoundException) { }
                        UnityEngine.Debug.Log("Multimedia capture scheduling: " + (recordingTask != IntPtr.Zero));
                    }
                    try { captureSignal = new System.Threading.Mutex(false, CaptureSignal); }
                    catch (UnauthorizedAccessException) { }
                    catch (IOException) { }
                    catch (System.Threading.WaitHandleCannotBeOpenedException) { }
                }
#endif
                Report("Recording transparent WebM. Video only; frames are repeated if capture falls behind.");
            }
            catch (Exception error) { Viewport.SetFullHdRecording(false); Report("Recording could not start: " + error.Message); }
        }
        public void StartRecordingTest() => StartRecordingTest(5);
        public void StartRecordingTest(int seconds)
        {
            if (Recording || SavingRecording) return;
            RecordingTestResult = null;
            StartRecording();
            if (!Recording) { RecordingTestResult = Status; Changed?.Invoke(); return; }
            testStarted = Time.realtimeSinceStartupAsDouble;
            recordingTestEnds = testStarted + Mathf.Clamp(seconds, 1, 600);
            testTracking = GetComponent<SakuraTracking>();
            trackingStart = testTracking?.ReceivedFrames ?? 0;
            facesStart = testTracking?.DetectedFaces ?? 0;
            recordingTestSkips = SkippedFrames;
            RecordingTestResult = "Recording the local test…";
            Report($"Recording a {seconds}-second local WebM test…");
        }
        public void StopRecording()
        {
            var active = recorder; if (active == null) return;
            nextFrame = 0;
            bool test = recordingTestEnds > 0;
            double seconds = Math.Max(.001, Time.realtimeSinceStartupAsDouble - testStarted);
            long faces = (testTracking?.DetectedFaces ?? 0) - facesStart;
            long trackingCount = (testTracking?.ReceivedFrames ?? 0) - trackingStart;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            ReleaseRecordingBudget();
#endif
            active.EndTimeline();
            if (Viewport != null) Viewport.SetFullHdRecording(false);
            long skips = SkippedFrames - recordingTestSkips;
            if (test) RecordingTestResult = "Finishing the local test…";
            recorder = null; SavingRecording = true; Report("Finishing WebM…");
            recordingTestEnds = 0;
            // Allow the final queued GPU transfers to arrive without blocking the render thread.
            draining = active;
            drainDeadline = Time.realtimeSinceStartupAsDouble + 1;
            finishDrain = () =>
            {
                long frames = active.SubmittedFrames;
                active.Stop((path, error) => actions.Enqueue(() =>
                {
                    SavingRecording = false;
                    if (test)
                        RecordingTestResult = error != null ? "Test failed. " + error : frames == 0 ? "No rendered frames captured."
                            : $"Test saved in Captures · {frames / seconds:0.0} FPS captured · {active.UniqueFrames / seconds:0.0} FPS encoded fresh · {skips} GPU skips";
                    if (test) UnityEngine.Debug.Log($"[Sakura] Queue overruns: {active.Overruns}");
                    if (test) UnityEngine.Debug.Log($"[Sakura] {RecordingTestResult} | {active.Size} | {seconds:F3}s | {frames} captured | {active.UniqueFrames} fresh | {faces} faces | {trackingCount} tracking updates | {path}");
                    Report(error == null ? "Recording saved: " + path : "Recording failed: " + error);
                }));
            };
        }
        private void StopFailedOutputs(string error)
        {
            foreach (var channel in Channels) if (channel.Enabled && !channel.Busy) Configure(channel.Id, false);
            StopRecording(); Report(error);
        }
        private void OnDestroy()
        {
            if (backgroundComposite != null) Destroy(backgroundComposite);
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            ReleaseRecordingBudget();
#endif
            dead = true; draining?.Stop((_, __) => { }); draining = null; finishDrain = null; var active = recorder; recorder = null; active?.Stop((_, __) => { });
            foreach (var channel in Channels) if (channel.Enabled && Backend != null && Backend.Connected) Backend.Api("/api/" + channel.Id + "/configure", "{\"enabled\":false}", (_, __) => { });
            // A readback still owns its render texture until its callback finishes.
            if (readbacks == 0 && capture != null) { capture.Release(); Destroy(capture); capture = null; }
        }
        public static string FindEncoder() => FindEncoder(Environment.GetEnvironmentVariable("PATH"),
            Application.platform == RuntimePlatform.WindowsEditor || Application.platform == RuntimePlatform.WindowsPlayer);

        public static string FindEncoder(string searchPath, bool windows)
        {
            foreach (string entry in (searchPath ?? "").Split(Path.PathSeparator))
            {
                string folder = entry.Trim().Trim('"');
                // Never implicitly run a working-directory executable for an empty or relative PATH entry.
                if (!Path.IsPathFullyQualified(folder)) continue;
                try
                {
                    string path = Path.Combine(folder, windows ? "ffmpeg.exe" : "ffmpeg");
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException) { }
            }
            return "";
        }

        private sealed class Recorder
        {
            public readonly Vector2Int Size;
            private readonly Process process;
            private readonly Thread worker;
            private readonly object gate = new object();
            private readonly string path;
            private readonly int fps;
            private readonly int frameBytes;
            // Absorb short encoder stalls without increasing the steady-state pool.
            private readonly int maxQueuedFrames;
            private readonly Queue<(byte[] Bytes, bool Pooled)> frames = new Queue<(byte[], bool)>();
            private volatile bool stopping;
            private volatile bool finished;
            public bool Finished => finished;
            public int Pending; // Main thread only
            private readonly Stopwatch timeline = new Stopwatch();
            public double ElapsedSeconds => timeline.Elapsed.TotalSeconds;
            private long finalFrames = -1;
            public long SubmittedFrames { get; private set; }
            public long UniqueFrames { get; private set; }
            public long Overruns { get; private set; }
            private string failure;
            private Action<string, string> completed;
            public Recorder(string encoder, string output, Vector2Int size, int rate)
            {
                Size = size; path = output; fps = rate;
                maxQueuedFrames = rate == 60 && SystemInfo.systemMemorySize >= 16000 && !Application.isMobilePlatform ? 48 : 12;
                frameBytes = checked(size.x * size.y * 4);
                if (path.Contains("\"")) throw new ArgumentException("The capture folder cannot contain quotes.");
                var info = new ProcessStartInfo(encoder) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true };
                // No shell is involved. Dimensions/rate are integers and the generated output path contains no quotes.
                info.Arguments = "-hide_banner -loglevel error -n -filter_threads 2 -f rawvideo -pixel_format rgba -video_size " + size.x + "x" + size.y + " -framerate " + fps + " -i pipe:0 " + (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11 || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 ? "" : "-vf vflip ") + "-an -c:v libvpx-vp9 -threads:v 4 -lag-in-frames 0 -pix_fmt yuva420p -auto-alt-ref 0 -deadline realtime -cpu-used 8 -row-mt 1 -tile-columns 2 -b:v 0 -crf 30 \"" + path + "\"";
                process = new Process { StartInfo = info };
                process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) failure = e.Data.Length > 500 ? e.Data.Substring(0, 500) : e.Data; };
                process.Start(); process.BeginErrorReadLine();
                timeline.Start();
                worker = new Thread(Write) { IsBackground = true, Name = "Sakura WebM encoder" }; worker.Start();
            }
            private static void Release((byte[] Bytes, bool Pooled) frame)
            {
                if (frame.Pooled) RecordingBuffers.Return(frame.Bytes);
            }
            public void Submit(byte[] bytes, bool pooled = false)
            {
                lock (gate)
                {
                    if (stopping || Finished) { Release((bytes, pooled)); return; }
                    SubmittedFrames++;
                    if (frames.Count == maxQueuedFrames) { Overruns++; Release(frames.Dequeue()); }
                    frames.Enqueue((bytes, pooled));
                    Monitor.PulseAll(gate);
                }
            }
            // Freeze duration at the user's Stop, before waiting for pending GPU callbacks.
            public void EndTimeline()
            {
                lock (gate)
                {
                    if (finalFrames >= 0) return;
                    timeline.Stop();
                    finalFrames = Math.Max(1L, (long)Math.Round(timeline.Elapsed.TotalSeconds * fps));
                    Monitor.PulseAll(gate);
                }
            }
            public void Stop(Action<string, string> callback)
            {
                EndTimeline();
                bool done; lock (gate) { completed = callback; stopping = true; done = Finished; Monitor.PulseAll(gate); }
                if (done) { callback(path, failure); return; }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    if (worker.Join(20000)) return;
                    try { failure = "Encoder stopped responding; the WebM may be incomplete."; if (!process.HasExited) process.Kill(); }
                    catch (InvalidOperationException) { }
                });
            }
            private void Write()
            {
                (byte[] Bytes, bool Pooled) last = default;
                try
                {
                    lock (gate) while (frames.Count == 0 && !stopping) Monitor.Wait(gate);
                    long written = 0;
                    while (true)
                    {
                        bool fresh;
                        lock (gate)
                        {
                            // Rawvideo has no timestamps. Advance only after an actual write.
                            // Wait for recoverable captures before committing a duplicate to the file.
                            while (!stopping)
                            {
                                if (finalFrames >= 0)
                                {
                                    if (written < finalFrames && frames.Count > 0) break;
                                    Monitor.Wait(gate);
                                    continue;
                                }
                                double due = (written + 1) / (double)fps;
                                if (frames.Count == 0) due += RecordingRecoverySeconds + 2.0 / fps;
                                double remaining = due - timeline.Elapsed.TotalSeconds;
                                if (remaining <= 0) break;
                                Monitor.Wait(gate, Math.Max(1, (int)Math.Ceiling(remaining * 1000)));
                            }
                            if (finalFrames >= 0 && written >= finalFrames) break;
                            fresh = frames.Count > 0;
                            if (fresh) { Release(last); last = frames.Dequeue(); }
                            else if (last.Bytes == null) { failure = "No video frames were recorded."; break; }
                        }
                        process.StandardInput.BaseStream.Write(last.Bytes, 0, frameBytes);
                        if (fresh) UniqueFrames++;
                        written++;
                    }
                    process.StandardInput.Close();
                    if (!process.WaitForExit(15000)) { process.Kill(); failure = "Encoder did not finish in time; the WebM may be incomplete."; }
                    else { process.WaitForExit(); if (process.ExitCode != 0 && failure == null) failure = "Encoder exited with code " + process.ExitCode; }
                    if (!File.Exists(path) || new FileInfo(path).Length == 0) failure = failure ?? "No video frames were recorded.";
                }
                catch (Exception error) { failure = error.Message; try { if (!process.HasExited) process.Kill(); } catch (Exception) { } }
                finally
                {
                    Release(last);
                    process.Dispose();
                    Action<string, string> callback;
                    lock (gate)
                    {
                        while (frames.Count > 0) Release(frames.Dequeue());
                        finished = true;
                        callback = completed;
                    }
                    callback?.Invoke(path, failure);
                }
            }
        }
    }
}
