using System;
using System.Net.Http;
using System.Collections.Generic;
using System.Linq;
using Live2D.Cubism.Core;
using Live2D.Cubism.Framework;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using System.Threading.Tasks;
using System.Threading;
using UniVRM10;

namespace Sakura.Unity
{
    // The transport remains on the same authenticated loopback connection as chat.
    public sealed partial class SakuraBackend
    {
        // Reuse the loopback connection. Credentials belong to one request, never client defaults.
        private static readonly Lazy<HttpClient> TrackingClient = new Lazy<HttpClient>(() =>
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(10),
                MaxResponseContentBufferSize = 1024 * 1024
            });

        internal Task<JObject> ProcessCameraFrame(Color32[] pixels, int width, int height, bool cpu, bool hands, bool pose, CancellationToken cancellation)
        {
            if (!Connected || identity == null || identity.port < 1 || identity.port > 65535 || string.IsNullOrEmpty(identity.token)
                || width < 1 || height < 1 || width > 1920 || height > 1080 || pixels?.Length != width * height)
                throw new InvalidOperationException("Invalid or disconnected camera frame.");
            string origin = "http://127.0.0.1:" + identity.port;
            string token = identity.token;
            string route = (cpu ? "/api/unity/tracking/frame" : "/api/tracking/nvidia-ar/frame") + "?width=" + width + "&height=" + height + (cpu ? "&hands=" + hands.ToString().ToLowerInvariant() + "&pose=" + pose.ToString().ToLowerInvariant() : "");
            return Task.Run(async () =>
            {
                cancellation.ThrowIfCancellationRequested();
                var jpeg = ImageConversion.EncodeArrayToJPG(pixels,
                    UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, (uint)width, (uint)height, 0, 78);
                if (jpeg == null || jpeg.Length == 0 || jpeg.Length > 4 * 1024 * 1024)
                    throw new InvalidOperationException("Invalid camera image.");
                using var request = new HttpRequestMessage(HttpMethod.Post, origin + route);
                request.Headers.Add("X-Sakura-Desktop", token);
                request.Headers.Add("Origin", origin);
                request.Headers.ExpectContinue = false;
                request.Content = new ByteArrayContent(jpeg);
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
                using var response = await TrackingClient.Value.SendAsync(request, cancellation).ConfigureAwait(false);
                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException(ResponseError(json, "Camera processing failed (" + (int)response.StatusCode + ")."));
                if (!cpu || !(JObject.Parse(json)["frame"] is JObject frame)) return null;
                if (!SakuraTrackingRig.ValidFrame(frame)) throw new ArgumentException("Tracking frame contains invalid or excessive signals.");
                return frame;
            });
        }
    }

    [DefaultExecutionOrder(-30)]
    public sealed class SakuraTracking : MonoBehaviour
    {
        public enum InputSource { Off, Cursor, Phone, NvidiaExpressionApp, NvidiaAR, VBridger, Webcam }
        public InputSource Source { get; private set; }
        public bool Hands = true, Pose = true, Mouth = true;
        public float Smoothing = .07f;
        public string Status { get; private set; } = "Tracking off";
        public long DetectedFaces { get; private set; }
        public long ReceivedFrames { get; private set; }
        public static bool HasMotionSample(JObject frame, float age, bool pose, bool hands)
        {
            if (frame == null || age >= .6f) return false;
            return frame["face"] is JObject face && face.Count > 0
                || pose && (frame["pose"] as JObject)?["landmarks"] is JArray points && points.Count > 0
                || hands && frame.Value<bool?>("handTrackingEnabled") != false && frame["hands"] is JArray tracked && tracked.Count > 0;
        }
        public bool FaceDetected => Source != InputSource.Off && Source != InputSource.Cursor && sample?["face"] is JObject && Time.unscaledTime - lastFrame < .6f;
        public string PhoneInfo { get; private set; } = "Phone link has not been read.";
        public bool CameraActive => camera != null && camera.isPlaying;
        public JArray PhoneDevices { get; private set; } = new JArray();
        public event Action Changed;
        public event Action<string> PhoneModelRequested;
        public event Action<byte[]> PhoneCameraFrame;
        public bool PhoneDesktopActive { get; private set; }
        public bool PhoneCameraActive => CapturePhoneJpeg() != null;
        private byte[] lastPhoneCamera;
        private float lastPhoneCameraAt;
        public byte[] CapturePhoneJpeg() => Time.unscaledTime - lastPhoneCameraAt < 5f ? lastPhoneCamera : null;
        private InputSource selectedSource = InputSource.Webcam;
        private string selectedCamera;
        public string SelectedCamera => selectedCamera;
        SakuraBackend backend;
        SakuraAvatarViewport viewport;
        SakuraTrackingRig rig;
        int generation;
        bool pending, startingTracker, objectCameraMode;
        CancellationTokenSource cameraSession;
        bool uploadPending;
        bool phoneTrackingEnabled;
        bool phoneLinkEnabled, phoneCommandPending;
        float nextPoll, lastFrame = -100, nextCamera;
        float nextPhoneCommandPoll;
        new WebCamTexture camera;
        Texture2D cameraPixels;
        Color32[] trackingPixels;
        JObject sample;
        public string[] InputNames => new[] { "FaceAngleX", "FaceAngleY", "FaceAngleZ", "MouseX", "MouseY" }
            .Concat((sample?["face"] as JObject)?["blendshapes"] is JObject scores ? scores.Properties().Select(property => property.Name)
                : (sample?["face"] as JObject)?["blendshapes"] is JArray values ? values.OfType<JObject>().Select(value => value.Value<string>("categoryName")).Where(value => !string.IsNullOrEmpty(value)) : Enumerable.Empty<string>()).Distinct().Take(520).ToArray();
        public bool GetInputValue(string name, out float value)
        {
            value = 0;
            if (Source == InputSource.Off || rig == null) return false;
            if (name == "MouseX" || name == "MouseY")
            {
                if (Source != InputSource.Cursor) return false;
                value = name == "MouseX" ? rig.CursorValue.x : rig.CursorValue.y; return true;
            }
            if (name == "FaceAngleX" || name == "FaceAngleY" || name == "FaceAngleZ")
            {
                if (Source != InputSource.Cursor && !FaceDetected) return false;
                var angles = rig.InputAngles;
                value = name == "FaceAngleX" ? angles.y : name == "FaceAngleY" ? -angles.x : angles.z; return true;
            }
            if (!FaceDetected) return false;
            var blend = (sample?["face"] as JObject)?["blendshapes"];
            JToken score = blend is JObject map ? map[name] : (blend as JArray)?.OfType<JObject>().FirstOrDefault(row => row.Value<string>("categoryName") == name)?["score"];
            if (score == null || score.Type != JTokenType.Float && score.Type != JTokenType.Integer) return false;
            value = score.Value<float>(); return float.IsFinite(value);
        }
        public void Initialize(SakuraBackend service, SakuraAvatarViewport avatars) { backend = service; viewport = avatars; }
        void Notify(string message) { Status = message; Changed?.Invoke(); }
        string Route(InputSource value) => value == InputSource.Webcam ? "/api/unity/tracking" : value == InputSource.NvidiaAR ? "/api/tracking/nvidia-ar" : value == InputSource.NvidiaExpressionApp ? "/api/tracking/nvidia-expressionapp" : "/api/tracking/vbridger";
        public static bool? PhoneTrackingStateForCommand(string kind)
        {
            if (kind == "tracking-start" || kind == "companion-tracking-start") return true;
            if (kind == "tracking-stop" || kind == "companion-tracking-stop") return false;
            return null;
        }
        public static string PhoneDeckPoseForCommand(string name)
        {
            if (name == "stop") return name;
            return new[] { "greeting_wave", "hands_both", "hand_left", "hand_right", "groove", "step", "wave", "twist", "disco", "march" }
                .Contains(name) ? name : null;
        }
        public static string PhoneModelUrlForPath(string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || relative.StartsWith("/", StringComparison.Ordinal) || relative.Contains("\\")) return null;
            var parts = relative.Split('/');
            if (parts.Any(part => string.IsNullOrWhiteSpace(part) || part == "." || part == "..")) return null;
            return "/models/" + string.Join("/", parts.Select(Uri.EscapeDataString));
        }
        public void SetSource(InputSource value)
        {
            if (value != InputSource.Off) selectedSource = value;
            var old = Source; int revision = ++generation; Source = value; startingTracker = pending = false; sample = null; lastFrame = -100;
            if (old == InputSource.Phone && value != InputSource.Phone) PhoneControl("stop", true);
            phoneTrackingEnabled = value != InputSource.Phone && value != InputSource.Off;
            rig?.ResetTracking(); StopCamera();
            if (backend != null && (old == InputSource.Webcam || old == InputSource.NvidiaAR || old == InputSource.NvidiaExpressionApp)) backend.Api(Route(old) + "/stop", "{}", (_, error) => { });
            Notify(value == InputSource.Off ? "Tracking off" : "Waiting for " + value);
            if (backend != null && (value == InputSource.Webcam || value == InputSource.NvidiaAR || value == InputSource.NvidiaExpressionApp))
            {
                startingTracker = pending = true;
                backend.Api(Route(value) + "/start", "{}", (_, error) =>
                {
                    if (revision != generation) return;
                    startingTracker = pending = false;
                    if (error != null) { SetSource(InputSource.Off); Notify(error); }
                    else if (camera != null && !objectCameraMode) Notify("Tracking started. Waiting for a face.");
                    else Notify(value == InputSource.Webcam ? "CPU tracker ready. Start a native camera below." : value == InputSource.NvidiaAR ? "RTX tracker ready. Start a native camera below." : "NVIDIA tracker started; waiting for camera output.");
                });
            }
        }
        public void Calibrate()
        {
            bool calibrated = FaceDetected && rig != null && rig.TryCalibrate(sample);
            Notify(calibrated ? "Neutral calibrated from the latest valid frame."
                : "No usable face frame. Start tracking and face the camera before calibrating.");
        }
        public void SetHandsTracking(bool enabled)
        {
            if (Hands == enabled) return;
            if (Source == InputSource.Phone)
            {
                if (backend == null)
                {
                    Notify("Phone hand tracking unavailable: PC backend is not connected.");
                    return;
                }
                bool previous = Hands;
                Hands = enabled;
                Notify("Sending hand-tracking setting to Sakura Mobile…");
                backend.Api("/api/mobile/tracking-control", new JObject { ["action"] = "hands", ["enabled"] = enabled }.ToString(), (_, error) =>
                {
                    if (error != null)
                    {
                        Hands = previous;
                        Notify("Phone hand-tracking change failed; previous setting restored. " + error);
                        return;
                    }
                    Notify(enabled ? "Phone hand tracking on." : "Phone hand tracking off; face and body tracking remain active.");
                });
                return;
            }
            Hands = enabled;
            Notify(enabled ? "Hand tracking on." : "Hand tracking off; face and body tracking remain active.");
        }
        public void PhoneLink(string body = null)
        {
            backend.Api("/api/mobile/link", body, (json, error) =>
            {
                if (error != null) PhoneInfo = error;
                else
                {
                    try
                    {
                        var info = JObject.Parse(json);
                        phoneLinkEnabled = info.Value<bool>("enabled");
                        if (!phoneLinkEnabled) UpdateDesktopSession(false);
                        PhoneDevices = info["devices"] as JArray ?? new JArray();
                        PhoneInfo = info.Value<bool>("enabled")
                            ? "Choose this PC in Sakura Mobile: " + (info.Value<string>("name") ?? Environment.MachineName)
                              + "\nPairing code: " + (info.Value<string>("code") ?? "")
                              + "\nCertificate fingerprint: " + (info.Value<string>("fingerprint") ?? "Unavailable")
                              + "\nPaired: " + (info.Value<int?>("paired") ?? 0)
                            : "Phone link disabled";
                    }
                    catch (Exception exception) { PhoneInfo = exception.Message; }
                }
                Changed?.Invoke();
            });
        }

        internal void PhonePermissions(string body, Action<string, string> completed)
        {
            if (backend == null) { completed(null, "PC backend is unavailable."); return; }
            backend.Api("/api/settings", body, completed);
        }
        public void PhoneControl(string action, bool enabled)
        {
            if (backend == null) { Notify("PC backend is unavailable."); return; }
            backend.Api("/api/mobile/tracking-control", new JObject { ["action"] = action, ["enabled"] = enabled }.ToString(), (_, error) => { if (error != null) Notify(error); });
        }
        bool RequestPhoneTracking(string action)
        {
            if (backend == null)
            {
                if (action == "start") { phoneTrackingEnabled = false; sample = null; rig?.Accept(null); }
                Notify("PC backend is unavailable.");
                return false;
            }
            backend.Api("/api/mobile/tracking-control", new JObject { ["action"] = action }.ToString(), (_, error) =>
            {
                if (error == null) return;
                if (action == "start")
                {
                    phoneTrackingEnabled = false;
                    sample = null;
                    rig?.Accept(null);
                }
                Notify(error);
            });
            return true;
        }
        public void StartSelectedTracking(string cameraDevice)
        {
            var source = Source == InputSource.Off ? selectedSource : Source;
            if (source == InputSource.Cursor || source == InputSource.NvidiaExpressionApp || source == InputSource.VBridger)
            {
                if (Source == InputSource.Off) SetSource(source);
                return;
            }
            if (cameraDevice == "Sakura Mobile")
            {
                if (Source != InputSource.Phone) SetSource(InputSource.Phone);
                StartTracking();
                return;
            }
            if (Source == InputSource.Off || Source == InputSource.Phone)
                SetSource(source == InputSource.NvidiaAR ? InputSource.NvidiaAR : InputSource.Webcam);
            StartCamera(cameraDevice);
        }
        public void StartCamera(string device)
        {
            StopCamera();
            if (Source != InputSource.NvidiaAR && Source != InputSource.Webcam) { Notify("Choose Webcam or NVIDIA AR before opening a native camera."); return; }
            if (!WebCamTexture.devices.Any(item => item.name == device)) { Notify("Choose an available camera."); return; }
            try { objectCameraMode = false; selectedCamera = device; camera = new WebCamTexture(device, 640, 480, 30); camera.Play(); Notify("Native camera opened for local " + (Source == InputSource.Webcam ? "CPU" : "RTX") + " inference."); }
            catch (Exception error) { StopCamera(); Notify(error.Message); }
        }
        public void StartObjectCamera(string device)
        {
            StopCamera();
            if (!WebCamTexture.devices.Any(item => item.name == device)) { Notify("Choose an available camera."); return; }
            try
            {
                selectedCamera = device;
                camera = new WebCamTexture(device, 1280, 720, 30);
                objectCameraMode = true;
                camera.Play();
                Notify("Camera open · object recognition shares frames with your selected AI provider.");
            }
            catch (Exception error) { StopCamera(); Notify(error.Message); }
        }
        public void StopObjectCamera()
        {
            if (!objectCameraMode) return;
            StopCamera();
            Notify("Camera access off");
        }
        public byte[] CaptureJpeg(int quality = 82)
        {
            if (camera == null || !camera.isPlaying || camera.width < 32 || camera.height < 32) return null;
            try
            {
                if (cameraPixels == null || cameraPixels.width != camera.width || cameraPixels.height != camera.height)
                {
                    if (cameraPixels != null) Destroy(cameraPixels);
                    cameraPixels = new Texture2D(camera.width, camera.height, TextureFormat.RGB24, false);
                }
                cameraPixels.SetPixels32(camera.GetPixels32());
                cameraPixels.Apply();
                return cameraPixels.EncodeToJPG(Mathf.Clamp(quality, 40, 92));
            }
            catch (Exception error) { Notify(error.Message); return null; }
        }
        void StopCamera()
        {
            // Device changes can happen without a source change. Invalidate that session too.
            var old = cameraSession;
            cameraSession = null;
            old?.Cancel();
            old?.Dispose();
            if (uploadPending) trackingPixels = null;
            uploadPending = false;
            if (camera != null) { camera.Stop(); Destroy(camera); camera = null; }
            if (cameraPixels != null) { Destroy(cameraPixels); cameraPixels = null; }
            objectCameraMode = false;
        }
        public void StartTracking()
        {
            if (Source == InputSource.Off) SetSource(selectedSource);
            if (Source == InputSource.Phone)
            {
                phoneTrackingEnabled = true;
                if (RequestPhoneTracking("start")) Notify("Phone tracking requested · waiting for Sakura Mobile");
                return;
            }
            if (Source != InputSource.Webcam && Source != InputSource.NvidiaAR) return;
            string device = WebCamTexture.devices.Any(item => item.name == selectedCamera) ? selectedCamera : WebCamTexture.devices.FirstOrDefault().name;
            StartCamera(device);
        }
        public void StopTracking()
        {
            if (Source == InputSource.Phone)
            {
                phoneTrackingEnabled = false; sample = null; rig?.Accept(null);
                if (RequestPhoneTracking("stop")) Notify("Phone tracking stopped · connection kept ready");
                return;
            }
            SetSource(InputSource.Off);
        }
        void Update()
        {
            if (viewport == null) return;
            var root = viewport.AvatarRoot;
            if (rig == null || rig.gameObject != root)
            {
                if (rig != null) rig.ResetTracking();
                rig = root == null ? null : root.GetComponent<SakuraTrackingRig>() ?? root.AddComponent<SakuraTrackingRig>();
                if (rig != null) rig.Initialize(this);
            }
            if (rig != null)
            {
                bool active = Source != InputSource.Off && (Source != InputSource.Phone || (phoneTrackingEnabled && FaceDetected));
                var idle = viewport.Idle;
                if (active && idle != null && idle.Companion && Source != InputSource.Cursor && Source != InputSource.Phone)
                    active = HasMotionSample(sample, Time.unscaledTime - lastFrame, Pose, Hands);
                if (rig.Active && !active) rig.ResetTracking(preserveCalibration: Source == InputSource.Phone ? phoneTrackingEnabled : Source != InputSource.Off);
                rig.Active = active;
                if (idle != null) idle.MotionOwned = rig.Active || GetComponent<SakuraAvatarActions>()?.Active == true;
            }
            if (Source != InputSource.Phone) PollPhoneCommands();
            if (Source == InputSource.Off) return;
            if (Source == InputSource.Cursor)
            {
                var position = Mouse.current?.position.ReadValue() ?? new Vector2(Screen.width / 2f, Screen.height / 2f);
                rig?.Cursor(viewport.CursorDirection(position, rig.CursorOrigin));
                return;
            }
            if (Time.unscaledTime - lastFrame > .6f)
            {
                rig?.Accept(null);
                if (Source == InputSource.Phone && phoneTrackingEnabled && Status != "Waiting for tracking frames from Sakura Mobile · tap Start camera tracking on the phone or allow PC camera control")
                    Notify("Waiting for tracking frames from Sakura Mobile · tap Start camera tracking on the phone or allow PC camera control");
            }
            if (Source == InputSource.Webcam) return;
            if (backend == null || pending || Time.unscaledTime < nextPoll) return;
            pending = true; nextPoll = Time.unscaledTime + (Source == InputSource.Phone ? .016f : .1f); int revision = generation;
            string body = Source == InputSource.Phone ? PhoneState().ToString() : null;
            backend.Api(Source == InputSource.Phone ? "/api/mobile/poll" : Route(Source), body, (json, error) =>
            {
                if (revision != generation) return; pending = false;
                if (error != null) { Notify(error); return; }
                try
                {
                    var data = JObject.Parse(json);
                    if (Source == InputSource.Phone)
                    {
                        UpdateDesktopSession(data.Value<bool>("desktop_active"));
                        foreach (var command in (data["commands"] as JArray ?? new JArray()).OfType<JObject>()) PhoneCommand(command);
                        if (phoneTrackingEnabled && data["frame"] is JObject frame) Receive(frame);
                        if (data["camera"] is JObject phoneCamera && phoneCamera["image"] is JValue imageToken) ReceivePhoneCamera(imageToken.Value<string>());
                    }
                    else if (data.Value<bool?>("connected") == true && data.Value<bool?>("face_detected") != false)
                        Receive(new JObject { ["face"] = new JObject { ["blendshapes"] = data["blendshapes"]?.DeepClone() ?? new JObject() } });
                    else { sample = null; rig?.Accept(null); Notify("Waiting for a detected face from " + Source); }
                }
                catch (Exception exception) { Notify("Invalid tracking response: " + exception.Message); }
            });
        }
        JObject PhoneState() => new JObject { ["edition"] = backend.Mode == "VTuber" ? "vtuber" : "companion", ["tracking"] = Source == InputSource.Phone && phoneTrackingEnabled, ["model"] = viewport.LoadedModelPath ?? "", ["expressions"] = new JArray(viewport.Expressions?.Entries.Select(entry => entry.Name) ?? Enumerable.Empty<string>()), ["active_expressions"] = new JArray(viewport.Expressions?.Entries.Where(entry => entry.Active).Select(entry => entry.Name) ?? Enumerable.Empty<string>()) };
        void PollPhoneCommands()
        {
            if (!phoneLinkEnabled || backend == null || phoneCommandPending || Time.unscaledTime < nextPhoneCommandPoll) return;
            phoneCommandPending = true; nextPhoneCommandPoll = Time.unscaledTime + .25f;
            backend.Api("/api/mobile/poll", PhoneState().ToString(), (json, error) =>
            {
                phoneCommandPending = false;
                if (error != null || string.IsNullOrEmpty(json)) return;
                try
                {
                    var data = JObject.Parse(json);
                    UpdateDesktopSession(data.Value<bool>("desktop_active"));
                    foreach (var command in (data["commands"] as JArray ?? new JArray()).OfType<JObject>()) PhoneCommand(command);
                    if (data["camera"] is JObject phoneCamera && phoneCamera["image"] is JValue image)
                        ReceivePhoneCamera(image.Value<string>());
                }
                catch (Exception exception) { Notify("Invalid phone command response: " + exception.Message); }
            });
        }
        void UpdateDesktopSession(bool active)
        {
            if (PhoneDesktopActive == active) return;
            PhoneDesktopActive = active;
            Notify(active ? "A paired phone is controlling this PC" : "Phone desktop control ended");
        }
        void PhoneCommand(JObject command)
        {
            string kind = command.Value<string>("type");
            if (kind == "desktop-session") return;
            if (kind == "phone-reply")
            {
                backend?.ReceivePhoneReply(command.Value<string>("text"));
                return;
            }
            if (kind == "request-model")
            {
                string requestId = command.Value<string>("request_id");
                if (ValidPhoneRequestId(requestId)) { Notify("Sakura Mobile requested a model. Choose one from the PC library."); PhoneModelRequested?.Invoke(requestId); }
                else Notify("Rejected a phone model request with an invalid id.");
                return;
            }
            if (kind == "camera-start")
            {
                phoneTrackingEnabled = false; lastPhoneCamera = null; sample = null; rig?.Accept(null); StopCamera();
                Notify("Phone camera viewing started · object only · face tracking off"); Changed?.Invoke(); return;
            }
            if (kind == "camera-stop")
            {
                lastPhoneCamera = null; Notify("Phone camera viewing stopped"); Changed?.Invoke(); return;
            }
            bool? trackingState = PhoneTrackingStateForCommand(kind);
            if (trackingState.HasValue)
            {
                phoneTrackingEnabled = trackingState.Value;
                if (!phoneTrackingEnabled) { sample = null; rig?.Accept(null); }
                Notify(phoneTrackingEnabled ? "Phone tracking started" : "Phone tracking stopped");
            }
            if (kind == "calibrate") Calibrate();
            else if (kind == "tracking-stop" || kind == "companion-tracking-stop") { sample = null; rig?.Accept(null); }
            else if (kind == "clear-expressions") viewport.Expressions?.Clear();
            else if (kind == "expression" && viewport.Expressions != null)
            {
                var entry = viewport.Expressions.Entries.FirstOrDefault(item => item.Name == command.Value<string>("name"));
                if (entry != null) { if (command.Value<bool?>("enabled") != false) viewport.Expressions.Clear(); viewport.Expressions.SetActive(entry.Id, command.Value<bool?>("enabled") != false); }
            }
            else if (kind == "deck-pose")
            {
                string pose = PhoneDeckPoseForCommand(command.Value<string>("name"));
                var actions = GetComponent<SakuraAvatarActions>();
                if (pose == "stop") actions?.Dispatch(new JObject { ["avatar_motion"] = "stop" });
                else if (pose != null && actions != null && actions.Gesture(pose)) Notify("Phone hotkey · " + pose.Replace('_', ' '));
                else Notify("This phone pose needs a compatible 3D character with tracking stopped.");
            }
            else if (kind != "tracking-start" && kind != "companion-tracking-start" && kind != "tracking-stop" && kind != "companion-tracking-stop") Notify("Unsupported phone command: " + kind);
        }
        public static bool ValidPhoneRequestId(string value) => value != null && value.Length == 32 && value.All(character => character >= '0' && character <= '9' || character >= 'a' && character <= 'f');
        public void StageModelForPhone(string path, string requestId, Action<bool, string> completed = null)
        {
            string url = PhoneModelUrlForPath(path);
            if (!ValidPhoneRequestId(requestId) || url == null || backend == null)
            { completed?.Invoke(false, "This phone model request is invalid or expired."); return; }
            backend.Api("/api/mobile/model", new JObject { ["model"] = url, ["request_id"] = requestId }.ToString(), (json, error) =>
            {
                if (error != null) { Notify(error); completed?.Invoke(false, error); return; }
                try
                {
                    var response = JObject.Parse(json);
                    string name = (string)response["model"]?["name"] ?? System.IO.Path.GetFileName(path);
                    Notify("Model ready for Sakura Mobile · " + name); completed?.Invoke(true, name);
                }
                catch (Exception exception) { Notify("Phone transfer could not be confirmed: " + exception.Message); completed?.Invoke(false, exception.Message); }
            });
        }
        public void SendCurrentModelToPhone()
        {
            if (backend == null || viewport == null || string.IsNullOrWhiteSpace(viewport.LoadedModelPath))
            { Notify("Load a model and connect the PC backend first."); return; }
            string url = PhoneModelUrlForPath(viewport.LoadedModelPath);
            if (url == null) { Notify("The selected model path is invalid for phone transfer."); return; }
            backend.Api("/api/mobile/model", new JObject { ["model"] = url }.ToString(), (json, error) =>
            {
                if (error != null) { Notify(error); return; }
                try
                {
                    var response = JObject.Parse(json);
                    Notify("Model ready for Sakura Mobile · " + (response["model"]?.Value<string>("name") ?? System.IO.Path.GetFileName(viewport.LoadedModelPath)));
                }
                catch (Exception exception) { Notify("Phone transfer could not be confirmed: " + exception.Message); }
            });
        }
        void ReceivePhoneCamera(string base64)
        {
            if (string.IsNullOrEmpty(base64) || base64.Length > 300000) return;
            try
            {
                byte[] jpeg = Convert.FromBase64String(base64);
                if (jpeg.Length < 4 || jpeg[0] != 0xff || jpeg[1] != 0xd8 || jpeg[2] != 0xff) return;
                lastPhoneCamera = jpeg;
                lastPhoneCameraAt = Time.unscaledTime;
                PhoneCameraFrame?.Invoke(jpeg);
            }
            catch (FormatException) { }
        }

        public void Receive(JObject frame)
        {
            if (!SakuraTrackingRig.ValidFrame(frame)) throw new ArgumentException("Tracking frame contains invalid or excessive signals.");
            ReceiveValidated(frame);
        }
        private void ReceiveValidated(JObject frame)
        {
            if ((frame["face"] as JObject)?["matrix"] is JArray matrix && matrix.Count == 16) DetectedFaces++;
            ReceivedFrames++; sample = frame; lastFrame = Time.unscaledTime; rig?.Accept(frame); Notify("Receiving " + Source + " tracking");
        }
        async void LateUpdate()
        {
            if (startingTracker || objectCameraMode || camera == null || !camera.isPlaying || !camera.didUpdateThisFrame || camera.width < 32 || uploadPending || Time.unscaledTime < nextCamera || backend == null) return;
            nextCamera = Time.unscaledTime + .033f;
            int width = camera.width, height = camera.height, revision = generation;
            if (width > 1920 || height > 1080) { StopCamera(); Notify("Camera supplied oversized frames. Choose a lower camera resolution."); return; }
            var session = cameraSession ??= new CancellationTokenSource();
            try
            {
                uploadPending = true;
                if (trackingPixels == null || trackingPixels.Length != width * height)
                    trackingPixels = new Color32[width * height];
                var pixels = camera.GetPixels32(trackingPixels);
                bool cpu = Source == InputSource.Webcam;
                // Hold the reusable pixel buffer until encoding, upload and validation finish.
                var received = await backend.ProcessCameraFrame(pixels, width, height, cpu, Hands, Pose, session.Token);
                if (this != null && revision == generation && cameraSession == session && backend != null && received != null) ReceiveValidated(received);
            }
            catch (Exception error) { if (this != null && revision == generation && cameraSession == session) Notify(error.Message); }
            finally { if (cameraSession == session) uploadPending = false; }
        }
        void OnDisable() { SetSource(InputSource.Off); if (viewport?.Idle != null) viewport.Idle.MotionOwned = false; }
    }

    [DefaultExecutionOrder(-15)]
    public sealed class SakuraTrackingRig : MonoBehaviour, ICubismUpdatable
    {
        public bool Active;
        public bool HasUpdateController { get; set; }
        public int ExecutionOrder => 850;
        public bool NeedsUpdateOnEditing => false;
        SakuraTracking owner;
        JObject frame;
        CubismModel cubism;
        Vrm10Instance vrm;
        Transform head, chest;
        public Vector3? CursorOrigin => head == null ? null : head.position;
        public Vector2 CursorValue => cursor;
        public Vector3 InputAngles => new Vector3(Mathf.DeltaAngle(0, smooth.eulerAngles.x), Mathf.DeltaAngle(0, smooth.eulerAngles.y), Mathf.DeltaAngle(0, smooth.eulerAngles.z));
        Quaternion neutral = Quaternion.identity;
        bool calibrated;
        Vector2 cursor;
        readonly Dictionary<Transform, Quaternion> rest = new Dictionary<Transform, Quaternion>();
        readonly Dictionary<Transform, Quaternion> writes = new Dictionary<Transform, Quaternion>();
        readonly Dictionary<string, CubismParameter> parameters = new Dictionary<string, CubismParameter>();
        readonly List<SkinnedMeshRenderer> morphTargets = new List<SkinnedMeshRenderer>();
        readonly Dictionary<CubismParameter, float> parameterRest = new Dictionary<CubismParameter, float>();
        readonly Dictionary<string, float> scores = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, float> smoothedScores = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> previousScores = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public void Initialize(SakuraTracking tracking)
        {
            if (owner != null) return; owner = tracking; cubism = GetComponent<CubismModel>(); vrm = GetComponent<Vrm10Instance>();
            head = Bone(HumanBodyBones.Head, "頭", "head"); chest = Bone(HumanBodyBones.Chest, "上半身", "chest");
            foreach (var bone in GetComponentsInChildren<Transform>(true)) rest[bone] = bone.localRotation;
            if (cubism != null) { foreach (var parameter in cubism.Parameters) { parameterRest[parameter] = parameter.DefaultValue; if (!string.IsNullOrEmpty(parameter.Id)) parameters[parameter.Id] = parameter; } var controller = GetComponent<CubismUpdateController>(); HasUpdateController = controller != null; controller?.Refresh(); }
        }
        readonly Dictionary<HumanBodyBones, Transform> trackingBones = new Dictionary<HumanBodyBones, Transform>();
        Transform Bone(HumanBodyBones id, params string[] aliases)
        {
            if (trackingBones.TryGetValue(id, out var cached)) return cached;
            var animator = GetComponent<Animator>();
            if (animator != null && animator.isHuman) { var bone = animator.GetBoneTransform(id); if (bone != null) return trackingBones[id] = bone; }
            return trackingBones[id] = GetComponentsInChildren<Transform>(true).FirstOrDefault(item => aliases.Any(alias => string.Equals(alias, item.name, StringComparison.OrdinalIgnoreCase)));
        }
        public static bool ValidFrame(JObject value)
        {
            if (value == null || value.ToString(Newtonsoft.Json.Formatting.None).Length > 512000) return false;
            bool Number(JToken token) => token != null && (token.Type == JTokenType.Float || token.Type == JTokenType.Integer) && !double.IsNaN(token.Value<double>()) && !double.IsInfinity(token.Value<double>()) && Math.Abs(token.Value<double>()) < 1e8;
            bool Points(JToken token, int count) => token is JArray points && points.Count == count && points.All(point => point is JObject && Number(point["x"]) && Number(point["y"]) && Number(point["z"]) && (point["visibility"] == null || Number(point["visibility"])));
            if (value.Descendants().OfType<JValue>().Any(item => item.Type == JTokenType.Float && !Number(item))) return false;
            if (value["face"] != null && value["face"].Type != JTokenType.Null)
            {
                if (!(value["face"] is JObject face)) return false;
                var matrix = face["matrix"]; if (matrix != null && matrix.Type != JTokenType.Null && (!(matrix is JArray elements) || elements.Count != 16 || !elements.All(Number))) return false;
                var blend = face["blendshapes"];
                if (blend is JObject map) { if (map.Count > 512 || map.Properties().Any(property => property.Name.Length > 128 || !Number(property.Value))) return false; }
                else if (blend is JArray list) { if (list.Count > 512 || list.Any(item => !(item is JObject) || item["categoryName"]?.Type != JTokenType.String || item.Value<string>("categoryName").Length > 128 || !Number(item["score"]))) return false; }
                else if (blend != null && blend.Type != JTokenType.Null) return false;
            }
            if (value["hands"] != null && value["hands"].Type != JTokenType.Null)
            {
                if (!(value["hands"] is JArray hands) || hands.Count > 2 || hands.Any(hand => !(hand is JObject) || !Points(hand["landmarks"], 21) || (hand["world"] != null && hand["world"].Type != JTokenType.Null && !Points(hand["world"], 21)))) return false;
            }
            var pose = value["pose"];
            if (pose != null && pose.Type != JTokenType.Null && (!(pose is JObject) || !Points(pose["landmarks"], 33) || (pose["world"] != null && pose["world"].Type != JTokenType.Null && !Points(pose["world"], 33)))) return false;
            return value["handTrackingEnabled"] == null || value["handTrackingEnabled"].Type == JTokenType.Boolean;
        }
        private bool hasRotation, poseReady, handsReady;
        private readonly List<(Transform bone, Quaternion offset)> poseOffsets = new List<(Transform, Quaternion)>(5);
        private readonly List<(Transform bone, Quaternion offset)> handOffsets = new List<(Transform, Quaternion)>(30);
        private Quaternion packetRotation;
        public void Accept(JObject value)
        {
            frame = value;
            cursor = Vector2.zero;
            poseReady = handsReady = false;
            poseOffsets.Clear();
            handOffsets.Clear();
            hasRotation = FaceRotation(value?["face"] as JObject, out packetRotation);
            ReadScores();
        }
        public void Cursor(Vector2 point) { if (frame != null) Accept(null); cursor = point; }
        public static bool FaceRotation(JObject face, out Quaternion result)
        {
            result = Quaternion.identity; var values = face?["matrix"] as JArray; if (values == null || values.Count != 16) return false;
            var matrix = new Matrix4x4(); for (int index = 0; index < 16; index++) { if (!float.TryParse(values[index].ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float number) || float.IsNaN(number) || float.IsInfinity(number)) return false; matrix[index] = number; }
            Vector3 forward = matrix.GetColumn(2), up = matrix.GetColumn(1); if (forward.sqrMagnitude < .1f || up.sqrMagnitude < .1f || Vector3.Cross(forward, up).sqrMagnitude < .01f) return false;
            // MediaPipe is right handed; Unity mirrors the Z axis.
            result = Quaternion.LookRotation(new Vector3(-forward.x, -forward.y, forward.z), new Vector3(up.x, up.y, -up.z)); return true;
        }
        public bool TryCalibrate(JObject value)
        {
            if (!FaceRotation(value?["face"] as JObject, out var rotation)) return false;
            neutral = rotation;
            calibrated = true;
            return true;
        }
        public void ResetTracking(bool preserveCalibration = false)
        {
            Accept(null);
            if (!preserveCalibration) calibrated = false;
            smooth = Quaternion.identity;
            foreach (var item in writes) if (item.Key != null) item.Key.localRotation = rest[item.Key]; writes.Clear();
            foreach (var name in previousScores) Morph(name, 0); previousScores.Clear(); smoothedScores.Clear();
            if (cubism != null) foreach (var parameter in parameterRest) parameter.Key.Value = parameter.Value;
        }
        void Update()
        {
            foreach (var item in writes) if (item.Key != null && Quaternion.Angle(item.Key.localRotation, item.Value) < .001f) item.Key.localRotation = rest[item.Key]; writes.Clear();
            if (Active && vrm != null) ApplyFace();
        }
        void Rotate(Transform bone, Quaternion rotation)
        {
            if (bone == null) return;
            bone.localRotation = rest[bone] * rotation; writes[bone] = bone.localRotation;
        }
        public static float Blink(float value) { float t = Mathf.Clamp01((value - .12f) / .48f); return t * t * (3 - 2 * t); }
        // Decode each validated packet once. Smoothing and mouth overrides still run per render.
        void ReadScores()
        {
            scores.Clear();
            var blend = (frame?["face"] as JObject)?["blendshapes"];
            if (blend is JObject map)
            {
                foreach (var property in map.Properties())
                    scores[property.Name] = Mathf.Clamp01(property.Value.Value<float>());
            }
            else if (blend is JArray list)
            {
                foreach (var item in list.OfType<JObject>())
                    if (item.Value<string>("categoryName") is string name)
                        scores[name] = Mathf.Clamp01(item.Value<float?>("score") ?? 0);
            }
        }
        void ApplyFace()
        {
            float Score(string key) => scores.TryGetValue(key, out float value) ? value : 0;
            float left = Blink(Score("eyeBlinkLeft")), right = Blink(Score("eyeBlinkRight"));
            // Cubism uses parameters, never 3D mesh morphs.
            if (cubism != null)
            {
                Parameter("ParamEyeLOpen", 1 - left); Parameter("ParamEyeROpen", 1 - right); Parameter("ParamMouthOpenY", owner.Mouth ? Score("jawOpen") : 0);
                return;
            }
            scores["blinkLeft"] = left; scores["blinkRight"] = right; scores["blink"] = (left + right) / 2;
            scores["aa"] = owner.Mouth ? Score("jawOpen") : 0; scores["あ"] = scores["aa"]; scores["まばたき"] = scores["blink"];
            scores["ウィンク"] = left; scores["ウィンク右"] = right;
            // Refresh once per pass so newly attached meshes still participate.
            if (vrm == null) GetComponentsInChildren(false, morphTargets);
            foreach (var name in previousScores) if (!scores.ContainsKey(name)) Morph(name, 0);
            previousScores.Clear();
            foreach (var value in scores) { float target = !owner.Mouth && (value.Key.StartsWith("mouth", StringComparison.OrdinalIgnoreCase) || value.Key == "jawOpen") ? 0 : value.Value; Morph(value.Key, SmoothScore(value.Key, target)); previousScores.Add(value.Key); }
        }
        float SmoothScore(string name, float value)
        {
            if (!smoothedScores.TryGetValue(name, out float current)) current = value;
            bool fast = name.StartsWith("eyeBlink", StringComparison.OrdinalIgnoreCase) || name == "blink" || name == "jawOpen";
            float tau = fast ? .035f : .075f;
            float next = Mathf.Lerp(current, value, 1 - Mathf.Exp(-Mathf.Min(Time.unscaledDeltaTime, .1f) / tau));
            if (Mathf.Abs(next - value) < .0015f) next = value;
            smoothedScores[name] = next; return next;
        }
        void Morph(string name, float value)
        {
            var expressions = GetComponent<SakuraAvatarExpressions>();
            if (expressions != null)
            {
                var entries = expressions.Entries;
                for (int i = 0; i < entries.Count; i++)
                    if (entries[i].Active && string.Equals(entries[i].Name, name, StringComparison.OrdinalIgnoreCase)) return;
            }
            if (vrm != null) { foreach (var key in vrm.Runtime.Expression.ExpressionKeys) if (string.Equals(key.Name, name, StringComparison.OrdinalIgnoreCase)) vrm.Runtime.Expression.SetWeight(key, value); }
            else { foreach (var renderer in morphTargets) { if (renderer == null || renderer.sharedMesh == null) continue; int index = renderer.sharedMesh.GetBlendShapeIndex(name); if (index >= 0) renderer.SetBlendShapeWeight(index, value * 100); } }
        }
        void Parameter(string id, float value) { if (parameters.TryGetValue(id, out var parameter) && parameter != null) parameter.Value = Mathf.Clamp(value, parameter.MinimumValue, parameter.MaximumValue); }
        public void OnLateUpdate()
        {
            if (!Active || cubism == null) return; ApplyFace();
            var angles = HeadTarget().eulerAngles; Parameter("ParamAngleX", Mathf.DeltaAngle(0, angles.y)); Parameter("ParamAngleY", -Mathf.DeltaAngle(0, angles.x)); Parameter("ParamAngleZ", Mathf.DeltaAngle(0, angles.z));
        }
        Quaternion smooth = Quaternion.identity;
        public static Quaternion CursorHeadRotation(Vector2 direction, bool live2D)
        {
            // The 3D camera faces -Z, so its screen-right axis is world -X.
            return Quaternion.Euler(-direction.y * 15, direction.x * (live2D ? 25 : -25), 0);
        }
        Quaternion HeadTarget()
        {
            var target = CursorHeadRotation(cursor, cubism != null);
            if (hasRotation) { if (!calibrated) { neutral = packetRotation; calibrated = true; } target = Quaternion.Inverse(neutral) * packetRotation; }
            float speed = Quaternion.Angle(smooth, target);
            float response = speed > 12 ? .45f : speed > 4 ? .7f : 1f;
            smooth = Quaternion.Slerp(smooth, target, 1 - Mathf.Exp(-Mathf.Min(Time.unscaledDeltaTime, .1f) / Mathf.Max(.01f, owner.Smoothing * response))); return smooth;
        }
        void LateUpdate()
        {
            if (!Active) return;
            if (cubism != null) { if (!HasUpdateController) OnLateUpdate(); return; }
            Rotate(head, HeadTarget()); if (vrm == null) ApplyFace();
            // The rig is restored every Update, but joint angles only change with the camera packet.
            if (owner.Pose)
            {
                if (!poseReady) { DecodePose(); poseReady = true; }
                foreach (var joint in poseOffsets) Rotate(joint.bone, joint.offset);
            }
            if (owner.Hands && frame?.Value<bool?>("handTrackingEnabled") != false)
            {
                if (!handsReady) { DecodeHands(); handsReady = true; }
                foreach (var joint in handOffsets) Rotate(joint.bone, joint.offset);
            }
        }
        static bool Point(JArray array, int index, out Vector3 value)
        {
            value = default; if (array == null || index >= array.Count || !(array[index] is JObject point) || (point.Value<float?>("visibility") ?? 1) < .65f) return false;
            if (point["x"] == null || point["y"] == null || point["z"] == null) return false;
            value = new Vector3(-point.Value<float>("x"), -point.Value<float>("y"), point.Value<float>("z")); return true;
        }
        void DecodePose()
        {
            if (!((frame?["pose"] as JObject)?["landmarks"] is JArray points)) return;
            if (Point(points, 11, out var left) && Point(points, 12, out var right)) poseOffsets.Add((chest, Quaternion.Euler(0, 0, Mathf.Clamp(Mathf.Atan2(right.y - left.y, Mathf.Abs(right.x - left.x)) * Mathf.Rad2Deg, -20, 20))));
            foreach (bool isLeft in new[] { true, false })
            {
                int start = isLeft ? 11 : 12; string side = isLeft ? "左" : "右";
                if (!Point(points, start, out var shoulder) || !Point(points, start + 2, out var elbow) || !Point(points, start + 4, out var wrist)) continue;
                var upper = Bone(isLeft ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm, side + "腕"); var lower = Bone(isLeft ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm, side + "ひじ", side + "肘");
                Vector3 restDirection = isLeft ? Vector3.left : Vector3.right;
                if ((elbow - shoulder).sqrMagnitude > .0001f) poseOffsets.Add((upper, Quaternion.FromToRotation(restDirection, (elbow - shoulder).normalized)));
                float bend = 180 - Vector3.Angle(shoulder - elbow, wrist - elbow); poseOffsets.Add((lower, Quaternion.Euler(0, Mathf.Clamp(bend, 0, 145) * (isLeft ? 1 : -1), 0)));
            }
        }
        void DecodeHands()
        {
            var hands = frame?["hands"] as JArray; if (hands == null || hands.Count == 0) return;
            string[] fingers = { "親指", "人指", "中指", "薬指", "小指" }; string[] english = { "Thumb", "Index", "Middle", "Ring", "Little" };
            foreach (var hand in hands.OfType<JObject>().Take(2))
            {
                string side = hand.Value<string>("side") ?? ""; bool left = side.Equals("left", StringComparison.OrdinalIgnoreCase); if (!left && !side.Equals("right", StringComparison.OrdinalIgnoreCase)) continue;
                var points = hand["landmarks"] as JArray; if (points?.Count != 21) continue;
                for (int finger = 0; finger < 5; finger++) for (int segment = 0; segment < 3; segment++)
                {
                    int index = finger * 4 + 1 + segment;
                    if (!Point(points, segment == 0 ? 0 : index - 1, out var a) || !Point(points, index, out var b) || !Point(points, index + 1, out var c)) continue;
                    string human = (left ? "Left" : "Right") + english[finger] + (finger == 0 ? new[] { "Proximal", "Intermediate", "Distal" }[segment] : new[] { "Proximal", "Intermediate", "Distal" }[segment]);
                    if (!Enum.TryParse(human, out HumanBodyBones id)) continue;
                    int digit = finger == 0 ? segment : segment + 1;
                    var bone = Bone(id, (left ? "左" : "右") + fingers[finger] + digit, (left ? "左" : "右") + fingers[finger] + "０１２３"[digit]);
                    float curl = Mathf.Clamp(180 - Vector3.Angle(a - b, c - b), 0, 97);
                    handOffsets.Add((bone, Quaternion.Euler(0, 0, curl * (left ? -1 : 1))));
                }
            }
        }
        void OnDisable() { ResetTracking(); }
    }
}
