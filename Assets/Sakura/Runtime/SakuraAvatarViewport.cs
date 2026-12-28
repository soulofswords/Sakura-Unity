using System.Collections.Generic;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using UniVRM10;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering;

namespace Sakura.Unity
{
    public sealed class SakuraAvatarViewport : MonoBehaviour
    {
        public static async Task<GameObject> LoadVrm(string path, CancellationToken token)
        {
            var instance = await Vrm10.LoadPathAsync(path, canLoadVrm0X: true,
                materialGenerator: new UrpVrm10MaterialDescriptorGenerator(), ct: token);
            return instance == null ? null : instance.gameObject;
        }

        public event Action<string> StatusChanged;
        public event Action ModelChanged;
        public event Action<bool> AvatarTapped;
        public bool Loading { get; private set; }
        public bool HasAvatar => avatar != null;
        public string LoadedFormat { get; private set; }
        public string ImportedVoiceGender { get; private set; }
        public string LastImportError { get; private set; }
        public string ImportDetails { get; private set; }
        public string ImportReport { get; private set; }
        public string LoadedModelPath { get; private set; }
        public SakuraPmxModel Pmx => avatar == null ? null : avatar.GetComponent<SakuraPmxModel>();
        public SakuraIdleMotion Idle => avatar == null ? null : avatar.GetComponent<SakuraIdleMotion>();
        public SakuraAvatarExpressions Expressions => avatar == null ? null : avatar.GetComponent<SakuraAvatarExpressions>();
        private GameObject avatar;
        private Camera avatarCamera;
        private RenderTexture target;
        private CancellationTokenSource lifetime;
        private readonly SemaphoreSlim importGate = new SemaphoreSlim(1);
        private int importRevision;
        private Image image;
        private float yaw, live2DRoll, zoom = 1, targetZoom = 1;
        private Vector3 framingOffset;
        public bool PositionLocked { get; set; }
        public bool TouchReactionsEnabled { get; set; }
        private Bounds? modelBounds;
        private Bounds? framingBounds;
        private Light avatarKeyLight;
        private Action<int> pickedPart;
        private bool pickBone;
        private int renderLimit = 1280, renderSamples = 2, viewportWidth = 1024, viewportHeight = 1024;

        public void BeginPartPick(bool bone, Action<int> completed) { pickBone = bone; pickedPart = completed; }
        public void CancelPartPick() { pickedPart = null; }

        static bool WithinTapDistance(Vector2 movement) => movement.sqrMagnitude <= 64;
        internal static bool IsTouchTap(Vector2 movement, float seconds) => WithinTapDistance(movement) && seconds <= .45f;
        internal static bool IsHeadTouch(float y, float bottom, float top) =>
            top > bottom && y >= Mathf.Lerp(bottom, top, .72f);

        internal static Vector3 AvatarViewSide => Vector3.forward;
        internal static Quaternion AvatarKeyRotation => Quaternion.LookRotation(new Vector3(.38f, -.35f, -1f));
        internal static float AvatarKeyIntensity(string format) => format == "VRM" ? .42f : 1f;

        public void Attach(VisualElement stage)
        {
            lifetime = new CancellationTokenSource();
            var cameraObject = new GameObject("Avatar viewport camera");
            cameraObject.transform.SetParent(transform);
            avatarCamera = cameraObject.AddComponent<Camera>();
            avatarCamera.clearFlags = CameraClearFlags.SolidColor;
            avatarCamera.backgroundColor = Color.clear;
            avatarCamera.cullingMask = 1 << 30;
            avatarCamera.fieldOfView = 30;
            avatarCamera.allowMSAA = true;
            // HDR resolves force an opaque alpha, which turns the transparent window into a solid box.
            avatarCamera.allowHDR = false;
            avatarCamera.nearClipPlane = .01f;
            avatarCamera.farClipPlane = 100;
            // The model lives on layer 30 and must only be drawn by this viewport camera,
            // never by the window/backdrop camera.
            var studioCamera = Camera.main;
            if (studioCamera != null && studioCamera != avatarCamera) studioCamera.cullingMask &= ~(1 << 30);
            image = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            image.style.position = Position.Absolute;
            image.style.left = 0; image.style.right = 0; image.style.top = 0; image.style.bottom = 0;
            stage.Insert(0, image);
            RenderPipelineManager.endCameraRendering -= ApplyModelEffects;
            RenderPipelineManager.endCameraRendering += ApplyModelEffects;
            stage.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0 || pickedPart == null || avatar == null) return;
                var point = stage.WorldToLocal(evt.position);
                int result = PickPart(new Vector2(point.x / Mathf.Max(1,stage.layout.width),1 - point.y / Mathf.Max(1,stage.layout.height)),pickBone);
                if (result >= 0) { var callback = pickedPart; pickedPart = null; callback(result); }
                else StatusChanged?.Invoke("Click a visible part of the model to select it.");
                evt.StopImmediatePropagation();
            });
            Vector2 dragStart = default; Vector3 offsetStart = default; float yawStart = 0;
            float pressedAt = 0, lastTapAt = float.NegativeInfinity;
            int dragButton = -1, dragPointer = -1;
            bool dragged = false;
            GameObject pressedAvatar = null;
            Vector2 Normalized(Vector2 point) => new Vector2(point.x / Mathf.Max(1,stage.layout.width),1 - point.y / Mathf.Max(1,stage.layout.height));
            bool Hit(Vector2 local)
            {
                if (avatar == null) return false;
                var normalized = Normalized(local);
                if (LoadedFormat != "Live2D") return PickPart(normalized,false) >= 0;
                var previous = RenderTexture.active; var pixel = new Texture2D(1,1,TextureFormat.RGBA32,false);
                try
                {
                    RenderTexture.active = target;
                    pixel.ReadPixels(new Rect(Mathf.Clamp((int)(normalized.x * target.width),0,target.width - 1),Mathf.Clamp((int)(normalized.y * target.height),0,target.height - 1),1,1),0,0);
                    pixel.Apply(); return pixel.GetPixel(0,0).a > .1f;
                }
                finally { RenderTexture.active = previous; Destroy(pixel); }
            }
            stage.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (pickedPart != null || dragPointer != -1 || !evt.isPrimary || evt.button < 0 || evt.button > 1
                    || (PositionLocked && (evt.button != 0 || !TouchReactionsEnabled))) return;
                var point = stage.WorldToLocal(evt.position);
                if (!Hit(point)) return;
                dragStart = point; offsetStart = framingOffset; yawStart = LoadedFormat == "Live2D" ? live2DRoll : yaw;
                dragButton = evt.button; dragPointer = evt.pointerId; dragged = false;
                pressedAvatar = avatar; pressedAt = Time.unscaledTime;
                stage.CapturePointer(evt.pointerId); evt.StopPropagation();
            });
            stage.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (dragPointer != evt.pointerId || !stage.HasPointerCapture(evt.pointerId)) return;
                Vector2 delta = stage.WorldToLocal(evt.position) - dragStart;
                dragged |= !WithinTapDistance(delta);
                evt.StopPropagation();
                if (PositionLocked || pressedAvatar != avatar || (TouchReactionsEnabled && dragButton == 0 && !dragged)) return;
                if (dragButton == 1)
                {
                    if (LoadedFormat == "Live2D") live2DRoll = yawStart - delta.x * .35f;
                    else yaw = yawStart - delta.x * .35f;
                    ApplyRotation();
                }
                else
                {
                    float units = 2 * (avatarCamera.transform.position - (modelBounds?.center ?? avatar.transform.position) - framingOffset).magnitude * Mathf.Tan(avatarCamera.fieldOfView * Mathf.Deg2Rad * .5f) / Mathf.Max(1,stage.layout.height);
                    framingOffset = offsetStart - avatarCamera.transform.right * delta.x * units + avatarCamera.transform.up * delta.y * units;
                    FrameAvatar();
                }
            });
            stage.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (dragPointer != evt.pointerId || !stage.HasPointerCapture(evt.pointerId)
                    || (evt.button != dragButton && (evt.pressedButtons & (1 << dragButton)) != 0)) return;
                float now = Time.unscaledTime;
                Vector2 movement = stage.WorldToLocal(evt.position) - dragStart;
                bool tapped = TouchReactionsEnabled && evt.button == 0 && dragButton == 0 && !dragged && pressedAvatar == avatar && avatar != null
                    && IsTouchTap(movement, now - pressedAt) && now - lastTapAt >= .45f;
                stage.ReleasePointer(evt.pointerId);
                dragPointer = -1; pressedAvatar = null;
                evt.StopPropagation();
                if (!tapped || AvatarTapped == null) return;
                lastTapAt = now;
                bool head = false;
                if (framingBounds is Bounds bounds)
                {
                    var bottom = avatarCamera.WorldToViewportPoint(bounds.center - Vector3.up * bounds.extents.y);
                    var top = avatarCamera.WorldToViewportPoint(bounds.center + Vector3.up * bounds.extents.y);
                    head = IsHeadTouch(Normalized(dragStart).y, bottom.y, top.y);
                }
                AvatarTapped.Invoke(head);
            });
            stage.RegisterCallback<PointerCancelEvent>(evt =>
            {
                if (dragPointer != evt.pointerId) return;
                stage.ReleasePointer(evt.pointerId); dragPointer = -1; pressedAvatar = null;
            });
            stage.RegisterCallback<PointerCaptureOutEvent>(evt =>
            {
                if (dragPointer == evt.pointerId) { dragPointer = -1; pressedAvatar = null; }
            });
            stage.RegisterCallback<WheelEvent>(evt => { if (!PositionLocked && Hit(stage.WorldToLocal(evt.mousePosition))) { Zoom(Mathf.Exp(-evt.delta.y * .035f)); evt.StopPropagation(); } });
            stage.RegisterCallback<GeometryChangedEvent>(args => Resize((int)args.newRect.width, (int)args.newRect.height));
            Resize(1024, 1024);
            var lightObject = new GameObject("Avatar key light");
            lightObject.transform.SetParent(transform);
            lightObject.transform.rotation = AvatarKeyRotation;
            avatarKeyLight = lightObject.AddComponent<Light>();
            avatarKeyLight.type = LightType.Directional;
            avatarKeyLight.intensity = AvatarKeyIntensity(LoadedFormat);
            avatarKeyLight.cullingMask = 1 << 30;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.75f, .75f, .75f);
        }

        private bool fullHdRecording;
        private readonly List<Live2D.Cubism.Rendering.URP.CubismRenderPassFeature> directFeatures = new List<Live2D.Cubism.Rendering.URP.CubismRenderPassFeature>();
        private void RestoreCubismPass()
        {
            foreach (var feature in directFeatures)
                if (feature != null) feature.EnableDirectRendering = false;
            directFeatures.Clear();
        }
        public void SetFullHdRecording(bool active)
        {
            if (fullHdRecording == active) return;
            fullHdRecording = active;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (active && LoadedFormat == "Live2D")
            {
                // Cubism automatically falls back for offscreen and backdrop-dependent blends.
                foreach (var feature in Resources.FindObjectsOfTypeAll<Live2D.Cubism.Rendering.URP.CubismRenderPassFeature>())
                {
                    if (feature.EnableDirectRendering) continue;
                    feature.EnableDirectRendering = true;
                    directFeatures.Add(feature);
                }
            }
            else RestoreCubismPass();
#endif
            Resize(viewportWidth, viewportHeight);
        }
        private void Resize(int width, int height)
        {
            viewportWidth = Mathf.Max(128, width); viewportHeight = Mathf.Max(128, height);
            var dimensions = fullHdRecording ? new Vector2Int(1920, 1080) : SakuraOutput.Dimensions(viewportWidth, viewportHeight, renderLimit);
            width = dimensions.x; height = dimensions.y;
            // Cubism silhouettes come from texture alpha. Avoid resolving four full-HD
            // multisamples per pixel while recording that layer.
            int samples = fullHdRecording && LoadedFormat == "Live2D" ? 1 : renderSamples;
            if (target != null && target.width == width && target.height == height && target.antiAliasing == samples) return;
            if (target != null) { avatarCamera.targetTexture = null; target.Release(); Destroy(target); }
            target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) { antiAliasing = samples, filterMode = FilterMode.Bilinear };
            target.Create(); avatarCamera.targetTexture = target; image.image = target;
            if (avatar != null) FrameAvatar();
        }

        public void SetRenderQuality(SakuraOutput.Quality quality)
        {
            renderLimit = quality == SakuraOutput.Quality.Low ? 960 : quality == SakuraOutput.Quality.High ? 1920 : 1280;
            renderSamples = quality == SakuraOutput.Quality.Low ? 1 : quality == SakuraOutput.Quality.High ? 4 : 2;
            if (avatarCamera != null) Resize(viewportWidth, viewportHeight);
        }

        public const string SampleAvatar = "@sample/SakuraMascot/Sakura.model3.json";

        public static string StartupAvatar(string saved) =>
            string.IsNullOrWhiteSpace(saved) || saved == "@sample/HumanoidSampleModel.pmx" ||
            saved == "@sample/HumanoidSampleModelApple.vrm" ? SampleAvatar : saved;

        private static string ResolveSampleAvatar()
        {
#if UNITY_EDITOR
            string atlas = Path.Combine(Application.dataPath, "..", "DesktopAssets", "Sakura4K.png");
#elif UNITY_STANDALONE
            string atlas = Path.Combine(Application.streamingAssetsPath, "Sakura", "Sakura4K.png");
#else
            string atlas = null;
#endif
            bool high = atlas != null && SystemInfo.maxTextureSize >= 4096 && File.Exists(atlas);
            string folder = Path.Combine(Application.persistentDataPath, "sample-avatar", high ? "mascot-4k" : "mascot-2k");
            string entry = Path.Combine(folder, "Sakura.model3.json");
            const string texture = "Sakura.8192/texture_00.png";
            const string version = "sakura-native-20261228-03";
            string marker = Path.Combine(folder, ".bundle-version");
            if (File.Exists(marker) && File.ReadAllText(marker) == version && File.Exists(entry) &&
                File.Exists(Path.Combine(folder, "Sakura.moc3")) && File.Exists(Path.Combine(folder, texture)) &&
                File.Exists(Path.Combine(folder, "master.png")))
                return entry;
            var asset = Resources.Load<TextAsset>("Sakura/SampleAvatar/MascotSample");
            if (asset == null) throw new FileNotFoundException("The built-in Sakura mascot is missing.");
            Directory.CreateDirectory(folder);
            string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            using var zip = new ZipArchive(new MemoryStream(asset.bytes), ZipArchiveMode.Read);
            foreach (var item in zip.Entries)
            {
                if (item.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                string target = Path.GetFullPath(Path.Combine(folder, item.FullName));
                if (!target.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException("Invalid mascot path.");
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (high && item.FullName == texture) File.Copy(atlas, target, true);
                else item.ExtractToFile(target, true);
            }
            File.WriteAllText(marker, version);
            return entry;
        }

        internal const string LinkedPmxPrefix = "@linked-pmx/";
        internal const string LinkedLive2DPrefix = "@linked-live2d/";

        internal static bool IsLinkedCharacter(string relative) =>
            relative.StartsWith(LinkedPmxPrefix, StringComparison.Ordinal) ||
            relative.StartsWith(LinkedLive2DPrefix, StringComparison.Ordinal);

        public static string ResolveCharacterPath(string source, string relative)
        {
            if (relative == SampleAvatar) return ResolveSampleAvatar();
            if (IsLinkedCharacter(relative))
            {
                bool live2d = relative.StartsWith(LinkedLive2DPrefix, StringComparison.Ordinal);
                string extension = live2d ? ".model3.json" : ".pmx";
                string kind = live2d ? "Live2D" : "PMX";
                string reference = relative.Substring((live2d ? LinkedLive2DPrefix : LinkedPmxPrefix).Length);
                var segments = reference.Split('/', '\\');
                if (!reference.EndsWith(extension, StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(reference) ||
                    segments.Contains("..") || (live2d && segments[0].Equals("items", StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException($"Choose a {kind} character from the linked library.");
                string config = Path.Combine(source, live2d ? "linked-live2d-library.txt" : "linked-pmx-library.txt");
                string library = File.Exists(config) ? File.ReadAllText(config).Trim() : "";
                if (!Path.IsPathFullyQualified(library) || library.StartsWith("\\\\", StringComparison.Ordinal) ||
                    library.StartsWith("//", StringComparison.Ordinal) || !Directory.Exists(library))
                    throw new DirectoryNotFoundException($"The linked {kind} library is unavailable. Reconnect its drive and refresh the library.");
                return SakuraModelImport.ResolveFile(library, reference);
            }
            string path = SakuraModelImport.ResolveFile(Path.Combine(source, "models"), relative);
            if (!path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".pmx", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".model3.json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose a PMX, VRM or Live2D model from the existing library.");
            return path;
        }

        public static string RestoreCharacterReference(string source, string relative)
        {
            string path = relative.Replace('\\', '/');
            string linked = path.StartsWith("live2d/", StringComparison.OrdinalIgnoreCase) ? LinkedLive2DPrefix + path.Substring(7)
                : path.StartsWith("pmx/", StringComparison.OrdinalIgnoreCase) ? LinkedPmxPrefix + path.Substring(4) : null;
            if (linked == null) return relative;
            try
            {
                if (!File.Exists(ResolveCharacterPath(source, path)) && File.Exists(ResolveCharacterPath(source, linked)))
                    return linked;
            }
            catch (ArgumentException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return relative;
        }

        public Task LoadVrm(string source, string relative) => LoadModel(source, relative);

        public GameObject AvatarRoot => avatar;
        public RenderTexture OutputTexture => target;
        public Camera RenderCamera => avatarCamera;
        public float ZoomPercent => targetZoom * 100;
        public float MinimumZoomPercent => LoadedFormat == "Live2D" ? 10 : 40;
        public float MaximumZoomPercent => LoadedFormat == "Live2D" ? 1000 : 500;
        public event Action ZoomChanged;

        public int PickPart(Vector2 normalized, bool bone)
        {
            if (avatar == null || avatarCamera == null) return -1;
            var ray = avatarCamera.ViewportPointToRay(new Vector3(normalized.x,normalized.y,0));
            float closest = float.MaxValue; int selected = -1;
            foreach (var renderer in avatar.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!renderer.enabled || renderer.sharedMesh == null) continue;
                var baked = new Mesh();
                var temporary = new GameObject("Temporary model picking surface") { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    renderer.BakeMesh(baked);
                    temporary.transform.SetParent(renderer.transform,false);
                    var collider = temporary.AddComponent<MeshCollider>(); collider.sharedMesh = baked;
                    if (!collider.Raycast(ray,out var hit,avatarCamera.farClipPlane) || hit.distance >= closest) continue;
                    if (bone)
                    {
                        int offset = hit.triangleIndex * 3;
                        var triangles = baked.triangles; var weights = renderer.sharedMesh.boneWeights;
                        if (offset + 2 >= triangles.Length || weights.Length == 0) continue;
                        int vertex = triangles[offset];
                        if (hit.barycentricCoordinate.y > hit.barycentricCoordinate.x) vertex = triangles[offset + 1];
                        if (hit.barycentricCoordinate.z > Mathf.Max(hit.barycentricCoordinate.x,hit.barycentricCoordinate.y)) vertex = triangles[offset + 2];
                        if (vertex >= weights.Length) continue;
                        var weight = weights[vertex]; int index = weight.boneIndex0; float strength = weight.weight0;
                        if (weight.weight1 > strength) { strength = weight.weight1; index = weight.boneIndex1; }
                        if (weight.weight2 > strength) { strength = weight.weight2; index = weight.boneIndex2; }
                        if (weight.weight3 > strength) index = weight.boneIndex3;
                        if (index >= renderer.bones.Length) continue;
                        selected = Pmx == null ? avatar.GetComponent<SakuraModelTools>()?.GetBoneIndex(renderer.bones[index]) ?? -1 : Array.IndexOf(Pmx.Instance.BoneTransforms,renderer.bones[index]);
                    }
                    else
                    {
                        int triangle = hit.triangleIndex * 3, first = 0;
                        for (int part = 0; part < baked.subMeshCount; part++)
                        {
                            int count = (int)baked.GetIndexCount(part);
                            if (triangle >= first && triangle < first + count) { selected = Pmx == null ? avatar.GetComponent<SakuraModelTools>()?.GetMaterialIndex(renderer,part) ?? -1 : part; break; }
                            first += count;
                        }
                    }
                    closest = hit.distance;
                }
                finally { Destroy(temporary); Destroy(baked); }
            }
            return selected;
        }

        public void SetZoomPercent(float percent)
        {
            if (!float.IsFinite(percent)) return;
            float next = Mathf.Clamp(percent, MinimumZoomPercent, MaximumZoomPercent) / 100;
            if (next == targetZoom) return;
            targetZoom = next;
            ZoomChanged?.Invoke();
        }

        public void UnloadModel()
        {
            if (Loading) throw new InvalidOperationException("Wait for the current model import to finish.");
            if (avatar != null) Destroy(avatar);
            avatar = null;
            LoadedModelPath = null;
            LoadedFormat = null;
            ImportedVoiceGender = null;
            modelBounds = null;
        }

        public async Task LoadModel(string source, string relative, CancellationToken cancellation = default)
        {
            using var importLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation);
            var importToken = importLifetime.Token;
            int revision = ++importRevision;
            try { await importGate.WaitAsync(importToken); }
            catch (OperationCanceledException) { return; }
            if (revision != importRevision) { importGate.Release(); return; }
            Loading = true;
            LastImportError = null;
            ImportReport = null;
            try
            {
                importToken.ThrowIfCancellationRequested();
                string path = ResolveCharacterPath(source, relative);
                if (!File.Exists(path)) throw new FileNotFoundException("The selected model has moved or was removed.");
                string format = path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase) ? "VRM" : path.EndsWith(".pmx", StringComparison.OrdinalIgnoreCase) ? "PMX" : "Live2D";
                StatusChanged?.Invoke("Loading " + format + " into Unity…");
                GameObject loaded;
                if (format == "VRM") loaded = await LoadVrm(path, importToken);
                else if (format == "PMX") loaded = await SakuraModelImport.LoadPmx(path, importToken, text => { ImportDetails = text; StatusChanged?.Invoke(text); });
                else loaded = SakuraModelImport.LoadLive2D(path, relative == SampleAvatar);
                if (loaded == null) throw new InvalidOperationException("The importer returned no model.");
                // A model must still appear when an optional editor/rig helper fails.
                // Previously one missing VRM spring-bone list aborted the whole import.
                void Optional(string step, Action action)
                {
                    try { action(); }
                    catch (Exception error) { Debug.LogWarning("[Sakura] " + format + " " + step + " setup skipped: " + error); }
                }
                SakuraIdleMotion motion = null;
                Optional("idle motion", () => { motion = loaded.AddComponent<SakuraIdleMotion>(); motion.Initialize(path); });
                Optional("expressions", () => loaded.AddComponent<SakuraAvatarExpressions>().Initialize(path, motion, relative == SampleAvatar));
                if (format != "PMX") Optional("model tools", () => SakuraModelTools.GetOrCreate(loaded, path));
                else
                {
                    var pmx = loaded.GetComponent<SakuraPmxModel>();
                    pmx.EnableAvatarFill();
                    Optional("physics", () => loaded.AddComponent<SakuraPmxPhysics>().Initialize(pmx));
                }
                Optional("material expressions", () => SakuraMaterialExpressions.GetOrCreate(loaded, path));
                if (format != "Live2D") Optional("rig monitor", () => loaded.AddComponent<SakuraRigMonitor>().Initialize(path));
                var studio = GetComponent<SakuraStudio>();
                if (motion != null) motion.Companion = studio == null || studio.CurrentMode == "Companion";
                if (importToken.IsCancellationRequested) { Destroy(loaded); return; }
                string voiceGender = DetectVoiceGender(loaded, format);
                var previous = avatar;
                avatar = loaded;
                LoadedFormat = format;
                // MToon adds the key and the ambient probe before writing to the LDR avatar target.
                // Leave headroom for white textures without changing the imported materials or PMX fill.
                if (avatarKeyLight != null) avatarKeyLight.intensity = AvatarKeyIntensity(format);
                ImportedVoiceGender = voiceGender;
                LoadedModelPath = relative;
                // The default URP renderer (PC_Renderer) now carries the Cubism render pass feature,
                // so every model - Live2D included - renders through the pipeline's default renderer.
                // Relying on a hard-coded renderer index here was what left the built player blank.
                if (avatarCamera != null)
                    avatarCamera.GetUniversalAdditionalCameraData().SetRenderer(-1);
                Debug.Log("[Sakura] " + format + " loaded; avatar camera uses the default URP renderer.");
                avatar.transform.SetParent(transform, false);
                avatar.transform.localPosition = Vector3.zero;
                yaw = format == "Live2D" ? 180 : 0; live2DRoll = 0; zoom = targetZoom = 1; framingOffset = Vector3.zero;
                ApplyRotation();
                foreach (var child in avatar.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = 30;
                modelBounds = null;
                if (format == "PMX")
                {
                    var skinned = avatar.GetComponentInChildren<SkinnedMeshRenderer>();
                    if (skinned != null)
                    {
                        var baked = new Mesh();
                        try { skinned.BakeMesh(baked); baked.RecalculateBounds(); modelBounds = baked.bounds; }
                        finally { Destroy(baked); }
                    }
                }
                // RuntimeGltfInstance owns and disposes imported meshes, materials and textures on destruction.
                if (previous != null) Destroy(previous);
                await Task.Yield();
                FrameAvatar();
                if (format != "PMX") ImportDetails = format + " loaded in the Unity renderer.";
                Optional("import report", () => ImportReport = DescribeImport());
                ModelChanged?.Invoke();
                StatusChanged?.Invoke(ImportDetails);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { Debug.LogError("[Sakura] Could not load " + relative + ": " + error); LastImportError = error.Message; StatusChanged?.Invoke("Could not load model. " + error.Message); }
            finally { Loading = false; importGate.Release(); }
        }

        private static readonly Regex BreastBone = new Regex(
            @"(?:breasts?(?:_[lr]_c\d+)?|bust|oppai(?:bone)?|boobs?|乳房|おっぱい|[左右][乳胸](?:上|下|変形|操作|親)?先?|[乳胸][左右]|[乳胸][_. -]*[lr])(?:[_. -]*\d+)?(?:[_. -]*(?:left|right|[lr]))?[_. -]*\d*(?:[_. -]*(?:end|tip))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsBreastBone(string name) =>
            !string.IsNullOrWhiteSpace(name) && BreastBone.IsMatch(name.Trim());

        private static string DetectVoiceGender(GameObject model, string format)
        {
            if (format == "Live2D") return "female";
            bool hasBreast;
            if (format == "PMX")
                hasBreast = model.GetComponent<SakuraPmxModel>().Definition.bones.Any(bone => IsBreastBone(bone.name));
            else if (format == "VRM")
                hasBreast = model.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .SelectMany(renderer => renderer.bones).Any(bone => bone != null && IsBreastBone(bone.name))
                    || model.GetComponentsInChildren<VRM10SpringBoneJoint>(true).Any(joint => IsBreastBone(joint.name));
            else return null;
            return hasBreast ? "female" : "male";
        }

        private string DescribeImport()
        {
            if (LoadedFormat == "Live2D") return ImportDetails + "\nModel textures loaded. Live2D uses parameters in place of humanoid bones.";
            var map = SakuraVmc.MapBones(avatar);
            var core = new[] { "Hips", "Spine", "Head", "LeftUpperArm", "RightUpperArm", "LeftLowerArm", "RightLowerArm",
                "LeftHand", "RightHand", "LeftUpperLeg", "RightUpperLeg", "LeftLowerLeg", "RightLowerLeg", "LeftFoot", "RightFoot" };
            var missing = core.Where(bone => !map.ContainsKey(bone)).ToArray();
            string rig = missing.Length == 0 ? "Core humanoid bones mapped." : "Unmapped for humanoid tracking: " + string.Join(", ", missing) + ".";
            if (Pmx != null)
            {
                int bodies = Pmx.Definition.physics?.rigidbodies?.Count ?? 0;
                string state = avatar.GetComponent<SakuraPmxPhysics>() != null ? "Physics component present." : "Physics component unavailable.";
                return ImportDetails + "\n" + rig + "\n" + bodies + " authored rigid bodies. " + state;
            }
            var vrm = avatar.GetComponent<Vrm10Instance>();
            int springs = vrm?.SpringBone?.Springs?.Count ?? 0;
            return ImportDetails + "\n" + rig + "\n" + springs + " VRM spring chains are configured in the loaded model.";
        }

        private void FrameAvatar()
        {
            var renderers = avatar.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return;
            var bounds = renderers[0].bounds;
            foreach (var renderer in renderers) bounds.Encapsulate(renderer.bounds);
            if (modelBounds.HasValue) bounds = modelBounds.Value;
            var live2DBounds = LoadedFormat == "Live2D" ? Live2DModelBounds(avatar) : null;
            if (live2DBounds.HasValue) bounds = live2DBounds.Value;
            framingBounds = bounds;
            float halfHeight = Mathf.Max(bounds.extents.y, bounds.extents.x / Mathf.Max(.1f, avatarCamera.aspect));
            float distance = halfHeight / Mathf.Tan(avatarCamera.fieldOfView * Mathf.Deg2Rad * .5f) * 1.12f / zoom;
            avatarCamera.transform.position = bounds.center + framingOffset + AvatarViewSide * distance;
            avatarCamera.transform.LookAt(bounds.center + framingOffset);
        }

        /// <summary>
        /// Bounds of a Live2D model taken from its drawable meshes.
        /// Renderer.bounds is empty in a build because the Cubism SDK removes the MeshFilters there.
        /// </summary>
        internal static Bounds? Live2DModelBounds(GameObject model)
        {
            if (model == null) return null;
            var controller = model.GetComponentInChildren<Live2D.Cubism.Rendering.CubismRenderController>(true);
            if (controller == null || controller.Renderers == null) return null;
            Bounds result = default;
            var found = false;
            foreach (var cubismRenderer in controller.Renderers)
            {
                if (cubismRenderer == null || cubismRenderer.Mesh == null) continue;
                var meshBounds = cubismRenderer.Mesh.bounds;
                if (meshBounds.size.x <= 0f && meshBounds.size.y <= 0f) continue;
                var scale = cubismRenderer.transform.lossyScale;
                var size = new Vector3(meshBounds.size.x * Mathf.Abs(scale.x), meshBounds.size.y * Mathf.Abs(scale.y), meshBounds.size.z * Mathf.Abs(scale.z));
                var item = new Bounds(cubismRenderer.transform.TransformPoint(meshBounds.center), size);
                if (!found) { result = item; found = true; }
                else result.Encapsulate(item);
            }
            return found ? result : (Bounds?)null;
        }

        void ApplyRotation()
        {
            if (avatar == null) return;
            avatar.transform.localRotation = LoadedFormat == "Live2D"
                ? Quaternion.AngleAxis(live2DRoll, Vector3.forward) * Quaternion.Euler(0, 180, 0)
                : Quaternion.Euler(0, yaw, 0);
        }
        public void Rotate(float degrees)
        {
            if (avatar == null || !float.IsFinite(degrees)) return;
            if (LoadedFormat == "Live2D") live2DRoll -= degrees; else yaw -= degrees;
            ApplyRotation();
        }
        public void ApplyLive2DLimits(SakuraLive2DSettings settings)
        {
            if (LoadedFormat != "Live2D" || avatar == null || avatarCamera == null || settings == null || !settings.limitMovement) return;
            float previousTarget = targetZoom, previousZoom = zoom, previousRoll = live2DRoll;
            Vector3 previousOffset = framingOffset;
            targetZoom = Mathf.Clamp(targetZoom, settings.zoomMin / 100, settings.zoomMax / 100);
            zoom = Mathf.Clamp(zoom, settings.zoomMin / 100, settings.zoomMax / 100);
            live2DRoll = Mathf.Clamp(live2DRoll, settings.rotationMin, settings.rotationMax);
            float distance = Mathf.Abs(Vector3.Dot(avatarCamera.transform.position - avatar.transform.position - framingOffset, avatarCamera.transform.forward));
            float height = 2 * distance * Mathf.Tan(avatarCamera.fieldOfView * Mathf.Deg2Rad * .5f);
            Vector3 right = avatarCamera.transform.right, up = avatarCamera.transform.up;
            float horizontal = Vector3.Dot(framingOffset, right), vertical = Vector3.Dot(framingOffset, up);
            framingOffset += right * (Mathf.Clamp(horizontal, -settings.xMax * height * avatarCamera.aspect / 100, -settings.xMin * height * avatarCamera.aspect / 100) - horizontal)
                + up * (Mathf.Clamp(vertical, -settings.yMax * height / 100, -settings.yMin * height / 100) - vertical);
            if (previousTarget != targetZoom || previousZoom != zoom || previousRoll != live2DRoll || previousOffset != framingOffset)
            { ApplyRotation(); FrameAvatar(); }
            if (previousTarget != targetZoom) ZoomChanged?.Invoke();
        }
        public Newtonsoft.Json.Linq.JObject PluginMove(Newtonsoft.Json.Linq.JObject command)
        {
            if (avatar == null || Loading) throw new InvalidOperationException("Load a character first.");
            if (command.Value<bool?>("relativeToCurrentModelPosition") == true)
                throw new NotSupportedException("Relative plugin movement is not supported by this native build.");
            float Number(string key, float fallback)
            {
                if (command[key] == null) return fallback;
                if (command[key].Type != Newtonsoft.Json.Linq.JTokenType.Integer && command[key].Type != Newtonsoft.Json.Linq.JTokenType.Float)
                    throw new ArgumentException("Plugin movement values must be finite numbers.");
                float value = command.Value<float>(key);
                if (!float.IsFinite(value)) throw new ArgumentException("Plugin movement values must be finite numbers.");
                return value;
            }
            if (Number("timeInSeconds", 0) != 0) throw new NotSupportedException("Use timeInSeconds=0 for native plugin movement.");
            var before = PluginPosition();
            float requestedSize = Number("size", targetZoom);
            float rotation = Mathf.Clamp(Number("rotation", LoadedFormat == "Live2D" ? live2DRoll : yaw), -180, 180);
            float x = Mathf.Clamp(Number("positionX", before.Value<float>("positionX")), -2, 2), y = Mathf.Clamp(Number("positionY", before.Value<float>("positionY")), -2, 2);
            SetZoomPercent(requestedSize * 100); zoom = targetZoom;
            if (LoadedFormat == "Live2D") live2DRoll = rotation; else yaw = rotation;
            ApplyRotation(); FrameAvatar();
            float distance = Mathf.Abs(Vector3.Dot(avatarCamera.transform.position - (framingBounds?.center ?? avatar.transform.position) - framingOffset, avatarCamera.transform.forward));
            float height = 2 * distance * Mathf.Tan(avatarCamera.fieldOfView * Mathf.Deg2Rad * .5f);
            framingOffset = -avatarCamera.transform.right * x * height * avatarCamera.aspect / 2 - avatarCamera.transform.up * y * height / 2;
            FrameAvatar();
            if (LoadedFormat == "Live2D") ApplyLive2DLimits(avatar.GetComponent<SakuraModelTools>()?.Live2D);
            return PluginPosition();
        }
        public Newtonsoft.Json.Linq.JObject PluginPosition()
        {
            if (avatar == null || avatarCamera == null) return new Newtonsoft.Json.Linq.JObject();
            float distance = Mathf.Abs(Vector3.Dot(avatarCamera.transform.position - (framingBounds?.center ?? avatar.transform.position) - framingOffset, avatarCamera.transform.forward));
            float height = Mathf.Max(.001f, 2 * distance * Mathf.Tan(avatarCamera.fieldOfView * Mathf.Deg2Rad * .5f));
            return new Newtonsoft.Json.Linq.JObject {
                ["positionX"] = -2 * Vector3.Dot(framingOffset, avatarCamera.transform.right) / (height * Mathf.Max(.1f, avatarCamera.aspect)),
                ["positionY"] = -2 * Vector3.Dot(framingOffset, avatarCamera.transform.up) / height,
                ["rotation"] = LoadedFormat == "Live2D" ? live2DRoll : yaw, ["size"] = targetZoom };
        }
        public void Zoom(float factor) => SetZoomPercent(targetZoom * factor * 100);
        public void ResetFraming() { SetZoomPercent(100); zoom = targetZoom; framingOffset = Vector3.zero; if (avatar != null) FrameAvatar(); }
        private void Update()
        {
            if (avatar == null || Mathf.Abs(zoom - targetZoom) < .0001f) return;
            zoom = Mathf.Lerp(zoom,targetZoom,1 - Mathf.Exp(-Mathf.Min(Time.unscaledDeltaTime,.1f) / .075f)); FrameAvatar();
        }

        public string SnapshotDirectory
        {
            get
            {
                string folder = System.IO.Path.Combine(Application.persistentDataPath, "snapshots");
                using (var digest = System.Security.Cryptography.SHA256.Create())
                    return System.IO.Path.Combine(folder, BitConverter.ToString(digest.ComputeHash(System.Text.Encoding.UTF8.GetBytes(LoadedModelPath ?? ""))).Replace("-", ""));
            }
        }

        public string SaveSnapshot(string purpose)
        {
            if (target == null || avatar == null) throw new InvalidOperationException("Load a model first.");
            if (string.IsNullOrEmpty(purpose) || purpose.Any(character => !char.IsLetterOrDigit(character) && character != '-' && character != '_'))
                throw new ArgumentException("Invalid snapshot name.");
            string folder = SnapshotDirectory;
            System.IO.Directory.CreateDirectory(folder);
            string file = System.IO.Path.Combine(folder, purpose + ".png");
            var previous = RenderTexture.active;
            var pixels = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = target; pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); pixels.Apply();
                System.IO.File.WriteAllBytes(file, pixels.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; Destroy(pixels); }
            return file;
        }

        public async Task<string> SaveSnapshotNextFrame(string purpose)
        {
            var model = avatar;
            int frame = Time.frameCount;
            float deadline = Time.realtimeSinceStartup + 8;
            while (Time.frameCount <= frame + 1)
            {
                if (this == null || avatar != model || Time.realtimeSinceStartup > deadline) throw new InvalidOperationException("The model changed or renderer stopped before the snapshot was ready.");
                await Task.Yield();
            }
            return SaveSnapshot(purpose);
        }

        public async Task<string> SaveTextureDiagnosticSnapshot(string purpose)
        {
            var model = avatar;
            float previousZoom = zoom, previousTarget = targetZoom;
            Vector3 previousOffset = framingOffset;
            try
            {
                zoom = targetZoom = 1; framingOffset = Vector3.zero; FrameAvatar();
                return await SaveSnapshotNextFrame(purpose);
            }
            finally
            {
                if (avatar == model)
                {
                    zoom = previousZoom; targetZoom = previousTarget; framingOffset = previousOffset; FrameAvatar();
                }
            }
        }

        public float[] EditorDirection()
        {
            var direction = avatar.transform.InverseTransformDirection(-avatarCamera.transform.forward).normalized;
            // MMD loader rotates X/Z by 180 degrees; the editor bridge flips Z itself.
            return new[] { -direction.x, direction.y, direction.z };
        }

        public Color32[] ReadAvatarPixels(int size)
        {
            var temporary = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            try
            {
                Graphics.Blit(target, temporary); RenderTexture.active = temporary;
                texture.ReadPixels(new Rect(0, 0, size, size), 0, 0); texture.Apply(); return texture.GetPixels32();
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(temporary); Destroy(texture); }
        }

        public string CaptureVisionFrame()
        {
            if (avatar == null || target == null || Loading || avatarCamera == null || !avatarCamera.isActiveAndEnabled) return null;
            var size = SakuraOutput.Dimensions(target.width, target.height, 768);
            var temporary = RenderTexture.GetTemporary(size.x, size.y, 0, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            var pixels = new Texture2D(size.x, size.y, TextureFormat.RGB24, false);
            try
            {
                Graphics.Blit(target, temporary); RenderTexture.active = temporary;
                pixels.ReadPixels(new Rect(0, 0, size.x, size.y), 0, 0); pixels.Apply();
                return Convert.ToBase64String(pixels.EncodeToJPG(85));
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(temporary); Destroy(pixels); }
        }

        public Vector2 CursorDirection(Vector2 pointer, Vector3? head)
        {
            if (avatar == null || avatarCamera == null || image == null) return Vector2.zero;
            Vector3 origin = avatar.transform.position;
            if (head.HasValue) origin = head.Value;
            else
            {
                if (framingBounds is Bounds bounds) origin = bounds.center + Vector3.up * bounds.size.y * .3f;
            }
            Vector3 projected = avatarCamera.WorldToViewportPoint(origin);
            Rect rect = image.worldBound;
            var screenOrigin = new Vector2(rect.x + projected.x * rect.width, Screen.height - rect.y - (1 - projected.y) * rect.height);
            return NormalizeCursor(pointer, screenOrigin, rect.size);
        }
        public static Vector2 NormalizeCursor(Vector2 pointer, Vector2 origin, Vector2 viewportSize) => new Vector2(
            Mathf.Clamp((pointer.x - origin.x) / Mathf.Max(1, viewportSize.x * .5f), -1, 1),
            Mathf.Clamp((pointer.y - origin.y) / Mathf.Max(1, viewportSize.y * .5f), -1, 1));

        private void OnDestroy()
        {
            RestoreCubismPass();
            RenderPipelineManager.endCameraRendering -= ApplyModelEffects;
            lifetime?.Cancel(); lifetime?.Dispose();
            if (avatar != null) Destroy(avatar);
            if (target != null) { if (avatarCamera != null) avatarCamera.targetTexture = null; target.Release(); Destroy(target); }
        }

        private void ApplyModelEffects(ScriptableRenderContext context, Camera camera)
        {
            if (camera != avatarCamera || target == null || avatar == null) return;
            var tools = avatar.GetComponent<SakuraModelTools>();
            if (tools != null && tools.HasEffects) tools.ApplyEffects(target, target);
        }
    }
}
