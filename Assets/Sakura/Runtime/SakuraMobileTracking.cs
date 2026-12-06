using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Live2D.Cubism.Core;
using UniVRM10;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public sealed partial class SakuraMobile
    {
        private const int TrackingSize = 160;
        private readonly int[] trackingPixels = new int[TrackingSize * TrackingSize];
        private WebCamTexture trackingCamera;
        private Color32[] cameraPixels;
        private Button trackingButton;
        private int trackingGeneration;
        private float nextTrackingFrame, lastFacePose;
        private Vector3 targetPose, smoothPose;
        private Vector3? neutralPose;
        private GameObject trackingModel;
        private Transform trackingHead;
        private Quaternion baseHead, writtenHead;
        private bool wroteHead;
        private CubismParameter[] trackingParameters;
#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern int SakuraIosFaceSupported();
        [DllImport("__Internal")] private static extern int SakuraIosFaceStart();
        [DllImport("__Internal")] private static extern void SakuraIosFaceStop();
        [DllImport("__Internal")] private static extern int SakuraIosFaceRead([Out] float[] sample);
        private readonly float[] iosFaceSample = new float[8];
        private bool iosFacePending, iosFaceActive;
        private Vector4 iosTargetExpression, iosSmoothExpression;
        private CubismParameter[] iosFaceParameters;
        private Vrm10Instance iosVrm;
        private bool iosCombinedBlink;
        private SakuraIdleMotion iosIdle;
        private bool iosIdleBlinking;
#endif


        private WebCamTexture companionCamera;
        private Texture2D companionSnapshot;
        private bool sharingCompanionCamera;
        private int companionCameraGeneration;
        private string companionFrame;
        private readonly JArray cameraConversation = new JArray();
        private float companionFrameAt;
        private string LatestCompanionFrame => sharingCompanionCamera && Time.unscaledTime - companionFrameAt < 5f ? companionFrame : null;

        private IEnumerator ShareCompanionCamera(int generation)
        {
            if (sharingCompanionCamera || !PreferDesktop || edition != "companion" || !BackendConfigured) yield break;
            sharingCompanionCamera = true;
            chat.Q<Button>("paired-camera-toggle").text = "Stop sharing camera";
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera))
            {
                StopCompanionCamera();
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Camera);
                SetStatus("After granting access, tap Share phone camera again.");
                yield break;
            }
#endif
#if UNITY_IOS && !UNITY_EDITOR
            if (!Application.HasUserAuthorization(UserAuthorization.WebCam))
            {
                StopCompanionCamera();
                yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
                if (PreferDesktop) SetStatus("After granting access, tap Share phone camera again.");
                yield break;
            }
#endif
            var devices = WebCamTexture.devices;
            if (devices.Length == 0) { StopCompanionCamera(); SetStatus("No phone camera is available."); yield break; }
            var rear = devices.FirstOrDefault(device => !device.isFrontFacing);
            try
            {
                companionCamera = new WebCamTexture(string.IsNullOrEmpty(rear.name) ? devices[0].name : rear.name, 320, 240, 10);
                companionCamera.Play();
            }
            catch (Exception error) when (error is UnityException || error is InvalidOperationException)
            {
                StopCompanionCamera();
                SetStatus("Could not open the phone camera.");
                yield break;
            }
            var preview = chat.Q<Image>("paired-camera-preview");
            preview.image = companionCamera;
            preview.style.display = DisplayStyle.Flex;
            string host = BackendHost, fingerprint = Fingerprint, token = BackendToken;
            float started = Time.unscaledTime;
            var output = new Color32[320 * 240];
            Color32[] pixels = null;
            while (generation == companionCameraGeneration && sharingCompanionCamera && Application.isFocused)
            {
                if (companionCamera.width < 32 || companionCamera.height < 32 || !companionCamera.didUpdateThisFrame)
                {
                    if (Time.unscaledTime - started > 8f && companionFrame == null)
                    { StopCompanionCamera(); SetStatus("The phone camera did not produce an image."); yield break; }
                    yield return null;
                    continue;
                }
                int width = companionCamera.width, height = companionCamera.height;
                if (width > 1920 || height > 1920)
                {
                    StopCompanionCamera();
                    SetStatus("The phone camera supplied an unsupported frame size.");
                    yield break;
                }
                if (pixels == null || pixels.Length != width * height) pixels = new Color32[width * height];
                pixels = companionCamera.GetPixels32(pixels);
                int rotation = companionCamera.videoRotationAngle;
                bool swap = rotation == 90 || rotation == 270;
                int outputWidth = swap ? 240 : 320, outputHeight = swap ? 320 : 240;
                if (companionSnapshot == null || companionSnapshot.width != outputWidth)
                {
                    if (companionSnapshot != null) Destroy(companionSnapshot);
                    companionSnapshot = new Texture2D(outputWidth, outputHeight, TextureFormat.RGB24, false);
                }
                for (int y = 0; y < outputHeight; y++)
                for (int x = 0; x < outputWidth; x++)
                {
                    int sx = rotation == 90 ? outputHeight - 1 - y : rotation == 180 ? outputWidth - 1 - x : rotation == 270 ? y : x;
                    int sy = rotation == 90 ? x : rotation == 180 ? outputHeight - 1 - y : rotation == 270 ? outputWidth - 1 - x : y;
                    sx = sx * width / (swap ? outputHeight : outputWidth);
                    sy = sy * height / (swap ? outputWidth : outputHeight);
                    if (companionCamera.videoVerticallyMirrored) sy = height - 1 - sy;
                    output[y * outputWidth + x] = pixels[sy * width + sx];
                }
                companionSnapshot.SetPixels32(output);
                companionSnapshot.Apply(false);
                string image = Convert.ToBase64String(companionSnapshot.EncodeToJPG(68));
                using var upload = SakuraMobileBackend.PairedRequest(host + "/camera", fingerprint, token, new JObject { ["image"] = image });
                upload.timeout = 4;
                yield return upload.SendWebRequest();
                if (generation != companionCameraGeneration) yield break;
                if (upload.result != UnityWebRequest.Result.Success)
                {
                    StopCompanionCamera();
                    SetStatus("Could not share the camera with the paired PC.");
                    yield break;
                }
                companionFrame = image;
                companionFrameAt = Time.unscaledTime;
                chat.Q<Button>("paired-camera-ask").SetEnabled(true);
                chat.Q<Toggle>("paired-camera-in-chat").SetEnabled(true);
                yield return new WaitForSecondsRealtime(1.5f);
            }
            if (generation == companionCameraGeneration) StopCompanionCamera();
        }

        private void StopCompanionCamera()
        {
            companionCameraGeneration++;
            sharingCompanionCamera = false;
            companionFrame = null;
            cameraConversation.Clear();
            if (companionCamera != null) { companionCamera.Stop(); Destroy(companionCamera); companionCamera = null; }
            if (companionSnapshot != null) { Destroy(companionSnapshot); companionSnapshot = null; }
            if (chat?.Q<Button>("paired-camera-toggle") is Button toggle) toggle.text = "Share phone camera";
            chat?.Q<Button>("paired-camera-ask")?.SetEnabled(false);
            if (chat?.Q<Toggle>("paired-camera-in-chat") is Toggle include)
            {
                include.SetValueWithoutNotify(false);
                include.SetEnabled(false);
            }
            if (chat?.Q<Image>("paired-camera-preview") is Image preview)
            {
                preview.image = null;
                preview.style.display = DisplayStyle.None;
            }
        }

        private bool allowDesktopTracking;
        private int desktopTrackingGeneration;
        private Vector3 lastDesktopAngles;
        private Vector4? lastDesktopExpression;
        private uint desktopPoseRevision;
        private bool desktopPoseSender;

        private void AddTrackingControls()
        {
            trackingButton = new Button(ToggleTracking) { text = TrackingActive ? "Stop face tracking" : "Start face tracking" };
            controls.Add(trackingButton);
            controls.Add(new Button(CalibrateLocalTracking) { text = "Calibrate face tracking" });
            if (!BackendConfigured || SakuraMobileBackend.NormalizeFingerprint(Fingerprint) == null) return;
            var remote = new Toggle("Share tracking with the paired PC") { value = allowDesktopTracking };
            remote.RegisterValueChangedCallback(change =>
            {
                allowDesktopTracking = change.newValue;
                int generation = ++desktopTrackingGeneration;
                if (change.newValue) StartCoroutine(FollowDesktopTracking(generation));
            });
            controls.Add(remote);
        }

        private void CalibrateLocalTracking()
        {
            neutralPose = null;
            SetStatus("Face the camera to recalibrate.");
        }

        private IEnumerator SendDesktopFacePoses(int linkGeneration, int session)
        {
            desktopPoseSender = true;
            string host = BackendHost, fingerprint = Fingerprint, token = BackendToken;
            bool announced = false;
            uint previous = 0;
            bool Current() => allowDesktopTracking && Application.isFocused && experience == "vtuber" &&
                linkGeneration == desktopTrackingGeneration && session == trackingGeneration && TrackingActive;
            try
            {
                while (Current())
                {
                    if (desktopPoseRevision != previous && Time.unscaledTime - lastFacePose < .35f)
                    {
                        if (!announced)
                        {
                            using var start = SakuraMobileBackend.PairedRequest(host + "/command", fingerprint, token,
                                new JObject { ["type"] = "tracking-start" });
                            start.timeout = 3;
                            yield return start.SendWebRequest();
                            if (!Current()) yield break;
                            if (start.result != UnityWebRequest.Result.Success)
                            {
                                allowDesktopTracking = false;
                                BuildLocalExpressions();
                                SetStatus("The paired PC did not accept face tracking.");
                                yield break;
                            }
                            announced = true;
                        }
                        if (Time.unscaledTime - lastFacePose >= .35f) continue;
                        previous = desktopPoseRevision;
                        using var upload = SakuraMobileBackend.PairedRequest(host + "/frame", fingerprint, token,
                            SakuraMobileCore.PhoneFacePacket(lastDesktopAngles, lastDesktopExpression));
                        upload.timeout = 3;
                        yield return upload.SendWebRequest();
                        if (!Current()) yield break;
                        if (upload.result != UnityWebRequest.Result.Success)
                        {
                            allowDesktopTracking = false;
                            BuildLocalExpressions();
                            SetStatus("Face tracking stopped sharing because the PC connection failed.");
                            yield break;
                        }
                    }
                    yield return new WaitForSecondsRealtime(.08f);
                }
            }
            finally { desktopPoseSender = false; }
        }

        private IEnumerator FollowDesktopTracking(int generation)
        {
            string host = BackendHost, fingerprint = Fingerprint, token = BackendToken;
            long? lastSeen = null;
            while (allowDesktopTracking && generation == desktopTrackingGeneration && experience == "vtuber")
            {
                using var poll = SakuraMobileBackend.PairedRequest(host + "/state", fingerprint, token);
                poll.timeout = 5;
                yield return poll.SendWebRequest();
                if (!allowDesktopTracking || generation != desktopTrackingGeneration || experience != "vtuber") yield break;
                if (poll.responseCode == 401 || poll.responseCode == 403)
                {
                    allowDesktopTracking = false;
                    BuildLocalExpressions();
                    SetStatus("The PC session ended. Pair again to allow tracking control.");
                    yield break;
                }
                if (poll.result == UnityWebRequest.Result.Success)
                {
                    JObject command = ReadObject(poll)["tracking_control"] as JObject;
                    long id = command?["id"]?.Type == JTokenType.Integer ? (long)command["id"] : 0;
                    if (Application.isFocused && lastSeen.HasValue && id > lastSeen.Value)
                    {
                        switch ((string)command["action"])
                        {
                            case "start" when !TrackingActive: ToggleTracking(); break;
                            case "stop" when TrackingActive: StopTracking(); SetStatus("Face tracking stopped by the paired PC."); break;
                            case "calibrate" when TrackingActive: CalibrateLocalTracking(); break;
                        }
                    }
                    lastSeen = id == 0 ? lastSeen ?? 0 : id;
                }
                yield return new WaitForSecondsRealtime(poll.result == UnityWebRequest.Result.Success ? 2 : 5);
            }
        }

        private void ToggleTracking()
        {
            if (TrackingActive) { StopTracking(); SetStatus("Face tracking stopped."); return; }
            if (viewport.AvatarRoot == null && !allowDesktopTracking) { SetStatus("Select a character or enable paired-PC sharing first."); return; }
#if UNITY_IOS && !UNITY_EDITOR
            if (Application.platform == RuntimePlatform.IPhonePlayer)
            {
                if (iosFacePending) return;
                if (SakuraIosFaceSupported() == 0) { SetStatus("ARKit face tracking is unavailable on this device."); return; }
                StartCoroutine(StartIosFaceTracking(++trackingGeneration));
                return;
            }
#endif
#if UNITY_ANDROID
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera))
            {
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Camera);
                SetStatus("Allow camera access, then tap Start face tracking.");
                return;
            }
#endif
            var device = WebCamTexture.devices.FirstOrDefault(item => item.isFrontFacing);
            if (string.IsNullOrEmpty(device.name)) { SetStatus("No front camera is available."); return; }
            try
            {
                trackingCamera = new WebCamTexture(device.name, 320, 240, 15);
                trackingCamera.Play();
            }
            catch (Exception error) when (error is UnityException || error is InvalidOperationException)
            {
                StopTracking();
                SetStatus("Could not start the front camera. Check camera access and try again.");
                return;
            }
            trackingGeneration++;
            trackingButton.text = "Stop face tracking";
            SetStatus("Face tracking is on. Look at the camera to calibrate.");
        }

        private void StopTracking()
        {
            trackingGeneration++;
            lastFacePose = -100f;
#if UNITY_IOS && !UNITY_EDITOR
            if (iosFaceActive) SakuraIosFaceStop();
            iosFaceActive = iosFacePending = false;
            iosTargetExpression = iosSmoothExpression = Vector4.zero;
#endif
            if (trackingCamera != null) { trackingCamera.Stop(); Destroy(trackingCamera); trackingCamera = null; }
            if (trackingButton != null) trackingButton.text = "Start face tracking";
            ResetTrackingModel();
            neutralPose = null;
            cameraPixels = null;
        }

        private void ResetTrackingModel()
        {
#if UNITY_IOS && !UNITY_EDITOR
            ReleaseIosExpressions();
#endif
            if (trackingHead != null && wroteHead && Quaternion.Angle(trackingHead.localRotation, writtenHead) < .01f)
                trackingHead.localRotation = baseHead;
            if (trackingModel != null && trackingParameters != null)
                foreach (var parameter in trackingParameters)
                    if (parameter != null) parameter.Value = parameter.DefaultValue;
            trackingModel = null; trackingHead = null; trackingParameters = null; wroteHead = false;
            targetPose = smoothPose = Vector3.zero;
        }

        private void OnApplicationPause(bool paused)
        {
            if (!paused)
            {
                if (experience == "vtuber") BuildLocalExpressions();
                return;
            }
            CloseDesktopControl();
            StopCompanionCamera();
            allowDesktopTracking = false;
            desktopTrackingGeneration++;
#if UNITY_IOS && !UNITY_EDITOR
            // The system camera permission prompt can pause Unity before tracking starts.
            if (iosFacePending) return;
#endif
            if (TrackingActive) StopTracking();
            if (listening && Application.platform == RuntimePlatform.Android) CancelRecognition();
        }

        [UnityEngine.Scripting.Preserve]
        public void OnFacePose(string sample)
        {
            if (trackingCamera == null || string.IsNullOrEmpty(sample)) return;
            var value = sample.Split(',');
            if (!int.TryParse(value[0], out int generation) || generation != trackingGeneration) return;
            if (value.Length == 2 && value[1] == "unavailable")
            { StopTracking(); SetStatus("Android face detection could not start."); return; }
            if (value.Length != 4) return;
            var angles = new Vector3();
            for (int axis = 0; axis < 3; axis++)
            {
                if (!float.TryParse(value[axis + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float angle) ||
                    float.IsNaN(angle) || float.IsInfinity(angle)) return;
                angles[axis] = angle;
            }
            AcceptFacePose(angles);
        }

        private void AcceptFacePose(Vector3 angles, Vector4? expression = null)
        {
            lastDesktopAngles = angles;
            lastDesktopExpression = expression;
            desktopPoseRevision++;

            neutralPose ??= angles;
            for (int axis = 0; axis < 3; axis++) targetPose[axis] = Mathf.Clamp(Mathf.DeltaAngle(neutralPose.Value[axis], angles[axis]), -32f, 32f);
            lastFacePose = Time.unscaledTime;
        }

        private void UpdateFaceTracking()
        {
            if (!TrackingActive) return;
            GameObject avatar = viewport.AvatarRoot;
            if (avatar != trackingModel)
            {
                ResetTrackingModel();
                trackingModel = avatar;
                if (avatar != null)
                {
                    var animator = avatar.GetComponent<Animator>();
                    if (animator != null && animator.isHuman) trackingHead = animator.GetBoneTransform(HumanBodyBones.Head);
                    trackingHead ??= avatar.GetComponentsInChildren<Transform>().FirstOrDefault(bone =>
                        bone.name == "頭" || bone.name.Equals("head", StringComparison.OrdinalIgnoreCase) || bone.name == "J_Bip_C_Head");
                    var cubism = avatar.GetComponent<CubismModel>();
                    if (cubism != null)
                        trackingParameters = new[] { "ParamAngleX", "ParamAngleY", "ParamAngleZ" }
                            .Select(id => cubism.Parameters.FirstOrDefault(parameter => parameter.Id == id)).ToArray();
#if UNITY_IOS && !UNITY_EDITOR
                    if (iosFaceActive) BindIosExpressions(avatar, cubism);
#endif
                }
            }
#if UNITY_IOS && !UNITY_EDITOR
            if (iosFaceActive && !UpdateIosFace()) return;
#endif
            if (allowDesktopTracking && !desktopPoseSender && desktopPoseRevision != 0 && Time.unscaledTime - lastFacePose < .35f)
                StartCoroutine(SendDesktopFacePoses(desktopTrackingGeneration, trackingGeneration));
            bool faceLost = Time.unscaledTime - lastFacePose > .6f;
            smoothPose = Vector3.Lerp(smoothPose, faceLost ? Vector3.zero : targetPose, 1 - Mathf.Exp(-12 * Time.unscaledDeltaTime));
            if (trackingParameters != null && avatar != null)
            {
                Vector3 angle = new Vector3(smoothPose.y, -smoothPose.x, smoothPose.z);
                for (int axis = 0; axis < trackingParameters.Length; axis++)
                {
                    var parameter = trackingParameters[axis];
                    if (parameter != null) parameter.Value = Mathf.Clamp(parameter.DefaultValue + angle[axis], parameter.MinimumValue, parameter.MaximumValue);
                }
            }
            else if (trackingHead != null)
            {
                if (!wroteHead || Quaternion.Angle(trackingHead.localRotation, writtenHead) >= .01f) baseHead = trackingHead.localRotation;
                writtenHead = baseHead * Quaternion.Euler(-smoothPose.x, smoothPose.y, -smoothPose.z);
                trackingHead.localRotation = writtenHead; wroteHead = true;
            }
            if (trackingCamera == null || !trackingCamera.didUpdateThisFrame || Time.unscaledTime < nextTrackingFrame ||
                trackingCamera.width < 32 || trackingCamera.height < 32) return;
            nextTrackingFrame = Time.unscaledTime + .125f;
            int width = trackingCamera.width, height = trackingCamera.height;
            if (cameraPixels == null || cameraPixels.Length != width * height) cameraPixels = new Color32[width * height];
            cameraPixels = trackingCamera.GetPixels32(cameraPixels);
            int side = Mathf.Min(width, height), offsetX = (width - side) / 2, offsetY = (height - side) / 2;
            int rotation = trackingCamera.videoRotationAngle;
            bool mirrored = trackingCamera.videoVerticallyMirrored;
            for (int y = 0; y < TrackingSize; y++)
            for (int x = 0; x < TrackingSize; x++)
            {
                int px = x * side / TrackingSize, py = y * side / TrackingSize;
                int sx = rotation == 90 ? py : rotation == 180 ? side - 1 - px : rotation == 270 ? side - 1 - py : px;
                int sy = rotation == 90 ? side - 1 - px : rotation == 180 ? side - 1 - py : rotation == 270 ? px : py;
                Color32 color = cameraPixels[((mirrored ? sy : side - 1 - sy) + offsetY) * width + sx + offsetX];
                trackingPixels[y * TrackingSize + x] = unchecked((int)0xff000000) | color.r << 16 | color.g << 8 | color.b;
            }
            Platform("trackFace", trackingPixels, TrackingSize, TrackingSize, trackingGeneration);
        }

        private bool TrackingActive => trackingCamera != null
#if UNITY_IOS && !UNITY_EDITOR
            || iosFaceActive
#endif
            ;

        private static Vector4 IosExpressionWeights(float left, float right, float jaw, float leftSmile, float rightSmile) =>
            new Vector4(Mathf.Clamp01(left), Mathf.Clamp01(right), Mathf.Clamp01(jaw),
                (Mathf.Clamp01(leftSmile) + Mathf.Clamp01(rightSmile)) * .5f);

#if UNITY_IOS && !UNITY_EDITOR
        private IEnumerator StartIosFaceTracking(int generation)
        {
            iosFacePending = true;
            if (!Application.HasUserAuthorization(UserAuthorization.WebCam))
                yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
            if (generation != trackingGeneration) yield break;
            iosFacePending = false;
            if (!Application.HasUserAuthorization(UserAuthorization.WebCam))
            { SetStatus("Allow camera access for Sakura Mobile in iPhone Settings."); yield break; }
            if ((viewport.AvatarRoot == null && !allowDesktopTracking) || experience != "vtuber") yield break;
            iosFaceActive = SakuraIosFaceStart() != 0;
            if (!iosFaceActive) { SetStatus("ARKit face tracking could not start."); yield break; }
            trackingButton.text = "Stop face tracking";
            SetStatus("Look at the front camera to calibrate face tracking.");
        }

        private bool UpdateIosFace()
        {
            int result = SakuraIosFaceRead(iosFaceSample);
            if (result < 0)
            {
                StopTracking();
                SetStatus("ARKit face tracking stopped. Tap Start face tracking to retry.");
                return false;
            }
            if (result > 0)
            {
                iosTargetExpression = IosExpressionWeights(iosFaceSample[3], iosFaceSample[4], iosFaceSample[5],
                    iosFaceSample[6], iosFaceSample[7]);
                AcceptFacePose(new Vector3(iosFaceSample[0], iosFaceSample[1], iosFaceSample[2]), iosTargetExpression);
            }
            iosSmoothExpression = Vector4.Lerp(iosSmoothExpression,
                Time.unscaledTime - lastFacePose > .6f ? Vector4.zero : iosTargetExpression,
                1 - Mathf.Exp(-26 * Time.unscaledDeltaTime));
            ApplyIosExpressions(iosSmoothExpression);
            return true;
        }

        private void BindIosExpressions(GameObject avatar, CubismModel cubism)
        {
            if (cubism != null)
                iosFaceParameters = new[] { "ParamEyeLOpen", "ParamEyeROpen", "ParamMouthOpenY", "ParamMouthForm" }
                    .Select(id => cubism.Parameters.FirstOrDefault(parameter => parameter.Id == id)).ToArray();
            iosVrm = avatar.GetComponent<Vrm10Instance>();
            if (iosVrm != null)
            {
                var keys = iosVrm.Runtime.Expression.ExpressionKeys;
                iosCombinedBlink = !keys.Contains(ExpressionKey.BlinkLeft) || !keys.Contains(ExpressionKey.BlinkRight);
            }
            iosIdle = avatar.GetComponent<SakuraIdleMotion>();
            if (iosIdle != null) { iosIdleBlinking = iosIdle.Blinking; iosIdle.Blinking = false; }
        }

        private void ApplyIosExpressions(Vector4 weights)
        {
            if (iosFaceParameters != null)
                for (int i = 0; i < iosFaceParameters.Length; i++)
                {
                    var parameter = iosFaceParameters[i];
                    if (parameter != null)
                        parameter.Value = Mathf.Lerp(parameter.DefaultValue,
                            i < 2 ? parameter.MinimumValue : parameter.MaximumValue, weights[i]);
                }
            if (iosVrm == null) return;
            var expression = iosVrm.Runtime.Expression;
            if (iosCombinedBlink) expression.SetWeight(ExpressionKey.Blink, Mathf.Max(weights.x, weights.y));
            else
            {
                expression.SetWeight(ExpressionKey.BlinkLeft, weights.x);
                expression.SetWeight(ExpressionKey.BlinkRight, weights.y);
            }
            expression.SetWeight(ExpressionKey.Aa, weights.z);
            expression.SetWeight(ExpressionKey.Happy, weights.w);
        }

        private void ReleaseIosExpressions()
        {
            ApplyIosExpressions(Vector4.zero);
            if (iosIdle != null) iosIdle.Blinking = iosIdleBlinking;
            iosFaceParameters = null;
            iosVrm = null;
            iosIdle = null;
        }
#endif
    }
}
