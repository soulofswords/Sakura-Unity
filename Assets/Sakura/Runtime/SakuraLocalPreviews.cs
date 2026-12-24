using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;
using UniVRM10;

namespace Sakura.Unity
{
    public sealed class SakuraLocalPreviews : MonoBehaviour
    {
        private sealed class Card
        {
            public VisualElement Element;
            public Image Image;
            public Label Status;
            public string Path;
            public string CacheFile;
            public Texture2D Thumbnail;
            public bool ReadingThumbnail;
            public bool CheckedThumbnail;
        }

        public const int PreviewLayer = 29;
        public const int PreviewSize = 160;
        private static readonly SemaphoreSlim ImportGate = new SemaphoreSlim(1, 1);
        private static SakuraLocalPreviews current;
        private string source;
        private Card active;
        private CancellationTokenSource cancellation;
        private GameObject previewModel;
        private Camera camera;
        private RenderTexture texture;
        private bool closed, portrait;
        private int revision;
        public bool Loading { get; private set; }
        public bool HasPreview => previewModel != null;
        public string PreviewPath { get; private set; }
        public static int ImportsInFlight => 1 - ImportGate.CurrentCount;

        public static SakuraLocalPreviews Attach(string sourceFolder, VisualElement pickerRoot)
        {
            if (pickerRoot == null) throw new ArgumentNullException(nameof(pickerRoot));
            string folder = Path.GetFullPath(sourceFolder);
            current?.Close();
            var owner = new GameObject("Sakura local model previews") { hideFlags = HideFlags.HideAndDontSave };
            var previews = owner.AddComponent<SakuraLocalPreviews>();
            previews.source = folder; current = previews;
            pickerRoot.RegisterCallback<DetachFromPanelEvent>(_ => previews.Close());
            return previews;
        }

        public void SetSource(string sourceFolder) => source = sourceFolder;

        private static string CacheRoot()
        {
            string cacheRoot = Application.persistentDataPath;
            return Application.platform == RuntimePlatform.WindowsPlayer
                ? Path.Combine(Path.GetDirectoryName(cacheRoot), "Sakura") : cacheRoot;
        }

        private static bool IsBundledSample(string relative) =>
            relative == SakuraAvatarViewport.SampleAvatar || relative == SakuraAvatarViewport.AppleSampleAvatar;

        private Task<string> FindCacheFile(string relative)
        {
            string folder = source, cacheRoot = CacheRoot();
            // The sample resolver may extract a bundled Unity asset on the main thread.
            if (IsBundledSample(relative))
                return Task.FromResult(PreviewCacheFile(folder, relative, cacheRoot));
            return Task.Run(() => PreviewCacheFile(folder, relative, cacheRoot));
        }

        private static string PreviewCacheFile(string folder, string relative, string cacheRoot)
        {
            try
            {
                string path = ResolvePreviewPath(folder, relative);
                var file = new FileInfo(path);
                var mapping = new FileInfo(Path.Combine(file.DirectoryName, "textures.json"));
                string stamp = $"preview2|{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{file.Directory.LastWriteTimeUtc.Ticks}|{mapping.LastWriteTimeUtc.Ticks}";
                using var hash = SHA256.Create();
                string name = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(stamp))).Replace("-", "");
                return Path.Combine(cacheRoot, "model-previews-v1", name + ".png");
            }
            catch (Exception error) when (error is IOException || error is ArgumentException || error is UnauthorizedAccessException)
            { return null; }
        }

        private async void ShowThumbnail(Card card)
        {
            if (closed || card.ReadingThumbnail || card.CheckedThumbnail || active == card || !IsVisible(card.Element)) return;
            card.ReadingThumbnail = true;
            Texture2D result = null;
            try
            {
                string path = card.CacheFile;
                string folder = source, relative = card.Path, cacheRoot = CacheRoot();
                if (path == null && IsBundledSample(relative)) path = PreviewCacheFile(folder, relative, cacheRoot);
                var cached = await Task.Run(() =>
                {
                    string file = path ?? (IsBundledSample(relative) ? null : PreviewCacheFile(folder, relative, cacheRoot));
                    return (file, png: file == null ? null : ReadThumbnail(file));
                });
                if (this == null || closed || active == card || !IsVisible(card.Element)) return;
                card.CacheFile ??= cached.file;
                card.CheckedThumbnail = true;
                if (cached.png == null) return;
                result = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!result.LoadImage(cached.png, true)) return;
                card.Thumbnail = result; result = null;
                card.Image.image = card.Thumbnail;
                card.Image.style.display = DisplayStyle.Flex;
                card.Status.text = "";
            }
            finally
            {
                card.ReadingThumbnail = false;
                if (result != null) Destroy(result);
            }
        }

        private static byte[] ReadThumbnail(string path)
        {
            try
            {
                const int maxBytes = 256 * 1024;
                using var stream = File.OpenRead(path);
                if (stream.Length < 33 || stream.Length > maxBytes) return null;
                var png = new byte[(int)stream.Length];
                for (int offset = 0; offset < png.Length;)
                {
                    int count = stream.Read(png, offset, png.Length - offset);
                    if (count == 0) return null;
                    offset += count;
                }
                return png[0] == 137 && png[1] == 80 && png[2] == 78 && png[3] == 71 &&
                    png[16] == 0 && png[17] == 0 && png[18] == 0 && png[19] == PreviewSize &&
                    png[20] == 0 && png[21] == 0 && png[22] == 0 && png[23] == PreviewSize ? png : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private async Task CacheFrame(string path, CancellationToken token)
        {
            if (path == null || texture == null || File.Exists(path)) return;
            byte[] pixels = null;
            if (SystemInfo.supportsAsyncGPUReadback)
            {
                var snapshot = RenderTexture.GetTemporary(PreviewSize, PreviewSize, 0, RenderTextureFormat.ARGB32);
                try
                {
                    Graphics.Blit(texture, snapshot);
                    var readback = await AsyncGPUReadback.RequestAsync(snapshot, 0, TextureFormat.RGBA32);
                    token.ThrowIfCancellationRequested();
                    if (!readback.hasError) pixels = readback.GetData<byte>().ToArray();
                }
                finally { RenderTexture.ReleaseTemporary(snapshot); }
            }
            if (!HasVisiblePixels(pixels))
            {
                token.ThrowIfCancellationRequested();
                var previous = RenderTexture.active;
                var image = new Texture2D(PreviewSize, PreviewSize, TextureFormat.RGBA32, false);
                try
                {
                    RenderTexture.active = texture;
                    image.ReadPixels(new Rect(0, 0, PreviewSize, PreviewSize), 0, 0);
                    pixels = image.GetRawTextureData<byte>().ToArray();
                }
                finally { RenderTexture.active = previous; Destroy(image); }
            }
            await Task.Run(() => WriteThumbnail(path, pixels, token), token);
        }

        private static void WriteThumbnail(string path, byte[] pixels, CancellationToken token)
        {
            if (!HasVisiblePixels(pixels) || File.Exists(path)) return;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var png = ImageConversion.EncodeArrayToPNG(pixels, GraphicsFormat.R8G8B8A8_UNorm, PreviewSize, PreviewSize);
                File.WriteAllBytes(temporary, png);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static bool HasVisiblePixels(byte[] pixels)
        {
            if (pixels == null) return false;
            for (int alpha = 3; alpha < pixels.Length; alpha += 4)
                if (pixels[alpha] >= 32) return true;
            return false;
        }

        public static string ResolvePreviewPath(string sourceFolder, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative)) throw new ArgumentException("Choose an installed model for preview.");
            string path = SakuraAvatarViewport.ResolveCharacterPath(sourceFolder, relative);
            if (!File.Exists(path)) throw new FileNotFoundException("This model is no longer in the local library.");
            return path;
        }

        public static bool IsVisible(VisualElement element)
        {
            if (element == null || element.panel == null || element.worldBound.width <= 0 || element.worldBound.height <= 0) return false;
            for (var parent = element; parent != null; parent = parent.parent)
            {
                if (parent.resolvedStyle.display == DisplayStyle.None || parent.resolvedStyle.visibility == Visibility.Hidden) return false;
                if (parent is ScrollView scroll && !scroll.contentViewport.worldBound.Overlaps(element.worldBound)) return false;
            }
            return true;
        }

        public void Bind(VisualElement card, string relativeModelPath)
        {
            if (closed) throw new ObjectDisposedException(nameof(SakuraLocalPreviews));
            if (card == null) throw new ArgumentNullException(nameof(card));
            if (card.Q(className: "local-preview-image") != null) return;
            var image = new Image { pickingMode = PickingMode.Ignore, scaleMode = ScaleMode.ScaleToFit };
            image.AddToClassList("local-preview-image");
            image.style.width = Length.Percent(100); image.style.height = 76; image.style.flexShrink = 1;
            image.style.display = DisplayStyle.None;
            var status = new Label("Hover to preview") { pickingMode = PickingMode.Ignore };
            status.AddToClassList("description"); status.AddToClassList("local-preview-status");
            status.style.fontSize = 10; status.style.marginTop = 3; status.style.marginBottom = 0;
            card.style.flexDirection = FlexDirection.Column;
            card.Insert(0, image);
            if (card is Button button && !string.IsNullOrEmpty(button.text))
            {
                var title = new Label(button.text) { pickingMode = PickingMode.Ignore };
                title.AddToClassList("local-preview-title");
                button.tooltip = button.text;
                button.text = "";
                button.Add(title);
            }
            card.Add(status);
            var binding = new Card { Element = card, Image = image, Status = status, Path = relativeModelPath };
            var hover = card.schedule.Execute(() => Begin(binding)).StartingIn(220);
            hover.Pause();
            void CancelHover()
            {
                hover.Pause();
                End(binding);
            }
            card.RegisterCallback<PointerEnterEvent>(_ => hover.ExecuteLater(220));
            card.RegisterCallback<PointerLeaveEvent>(_ => CancelHover());
            card.RegisterCallback<FocusInEvent>(_ => hover.ExecuteLater(220));
            card.RegisterCallback<FocusOutEvent>(_ => CancelHover());
            IVisualElementScheduledItem refresh = null;
            refresh = card.schedule.Execute(() =>
            {
                if (binding.CheckedThumbnail) refresh.Pause();
                else ShowThumbnail(binding);
            }).Every(750);
            card.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                refresh.Pause();
                CancelHover();
                if (binding.Thumbnail != null) Destroy(binding.Thumbnail);
                binding.Thumbnail = null;
            });
        }

        private void Begin(Card card)
        {
            if (closed || active == card || !IsVisible(card.Element)) return;
            StopPreview(); active = card;
            cancellation = new CancellationTokenSource();
            int request = ++revision;
            if (card.Status != null && card.Thumbnail == null) card.Status.text = "Loading preview…";
            Loading = true;
            Load(card, request, cancellation.Token);
        }

        private async void Load(Card card, int request, CancellationToken token)
        {
            bool entered = false;
            GameObject loaded = null;
            try
            {
                string folder = source;
                string relative = card.Path;
                string path = relative == SakuraAvatarViewport.SampleAvatar || relative == SakuraAvatarViewport.AppleSampleAvatar
                    ? ResolvePreviewPath(folder, relative)
                    : await Task.Run(() => ResolvePreviewPath(folder, relative), token);
                token.ThrowIfCancellationRequested();
                card.CacheFile ??= await FindCacheFile(relative);
                await ImportGate.WaitAsync(token); entered = true;
                token.ThrowIfCancellationRequested();
                if (path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase))
                {
                    var vrm = await Vrm10.LoadPathAsync(path, canLoadVrm0X: true,
                        materialGenerator: new UrpVrm10MaterialDescriptorGenerator(), ct: token);
                    loaded = vrm == null ? null : vrm.gameObject;
                }
                else if (path.EndsWith(".pmx", StringComparison.OrdinalIgnoreCase)) loaded = await SakuraModelImport.LoadPmx(path, token, _ => { }, thumbnail: true);
                else loaded = SakuraModelImport.LoadLive2D(path);
                loaded?.GetComponent<SakuraPmxModel>()?.EnableAvatarFill();
                token.ThrowIfCancellationRequested();
                if (loaded == null) throw new InvalidDataException("The model importer returned no preview.");
                if (this == null || closed || request != revision || !IsVisible(card.Element)) return;
                loaded.transform.SetParent(transform, false);
                transform.position = new Vector3(1000, 1000, 1000);
                loaded.transform.localPosition = Vector3.zero;
                portrait = path.EndsWith(".model3.json", StringComparison.OrdinalIgnoreCase);
                loaded.transform.localRotation = Quaternion.Euler(0, portrait ? 180 : 0, 0);
                foreach (var child in loaded.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = PreviewLayer;
                foreach (var collider in loaded.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                foreach (var light in loaded.GetComponentsInChildren<Light>(true)) light.enabled = false;
                foreach (var importedCamera in loaded.GetComponentsInChildren<Camera>(true)) importedCamera.enabled = false;
                foreach (var listener in loaded.GetComponentsInChildren<AudioListener>(true)) listener.enabled = false;
                foreach (var audio in loaded.GetComponentsInChildren<AudioSource>(true)) { audio.Stop(); audio.enabled = false; }
                foreach (var renderer in loaded.GetComponentsInChildren<Renderer>(true)) { renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false; }
                CreateCamera(portrait);
                previewModel = loaded; loaded = null; PreviewPath = card.Path;
                await Task.Yield();
                if (this == null || closed || request != revision || previewModel == null) return;
                FrameModel(); camera.enabled = true;
                if (card.Image != null)
                {
                    card.Image.image = texture; card.Image.style.display = DisplayStyle.Flex;
                    card.Status.text = "";
                }
                if (card.CacheFile != null && !File.Exists(card.CacheFile))
                {
                    await AwaitPreviewFrame(token);
                    if (this != null && !closed && request == revision)
                    {
                        await CacheFrame(card.CacheFile, token);
                        if (File.Exists(card.CacheFile) && card.Thumbnail == null) card.CheckedThumbnail = false;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (this != null && !closed && request == revision)
                {
                    StopPreview();
                    if (card.Element != null && card.Thumbnail == null)
                    { card.Status.text = "Preview unavailable"; card.Element.tooltip = error.Message; }
                }
            }
            finally
            {
                if (loaded != null) Destroy(loaded);
                if (entered) ImportGate.Release();
                if (this != null && request == revision) Loading = false;
            }
        }

        private async Task AwaitPreviewFrame(CancellationToken token)
        {
            int frame = Time.frameCount;
            while (!token.IsCancellationRequested && this != null && !closed && Time.frameCount - frame < 2)
                await Task.Yield();
        }

        private void CreateCamera(bool live2D)
        {
            if (camera == null)
            {
                var owner = new GameObject("Local preview camera") { hideFlags = HideFlags.HideAndDontSave };
                owner.transform.SetParent(transform, false); camera = owner.AddComponent<Camera>();
                camera.enabled = false; camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = Color.clear;
                camera.cullingMask = 1 << PreviewLayer; camera.fieldOfView = 30; camera.nearClipPlane = .01f;
                camera.allowHDR = false; camera.allowMSAA = false;
            }
            var data = camera.GetUniversalAdditionalCameraData(); data.SetRenderer(live2D ? 1 : -1); data.renderPostProcessing = false; data.renderShadows = false;
            if (texture == null)
            {
                texture = new RenderTexture(PreviewSize, PreviewSize, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1, name = "Sakura local hover preview" };
                texture.Create();
            }
            camera.targetTexture = texture;
        }

        // Skinned renderer bounds include room for future animation. Frame the PMX
        // bind pose using only the mesh, including its world transform.
        public static Bounds PreviewBounds(Renderer renderer)
        {
            if (!(renderer is SkinnedMeshRenderer skinned) || !skinned.sharedMesh ||
                !renderer.GetComponentInParent<SakuraPmxModel>()) return renderer.bounds;
            var b = skinned.sharedMesh.bounds;
            var m = renderer.localToWorldMatrix;
            var size = b.size;
            Vector3 Extent(int row) => new Vector3(Mathf.Abs(m[row,0]), Mathf.Abs(m[row,1]), Mathf.Abs(m[row,2]));
            return new Bounds(m.MultiplyPoint3x4(b.center), new Vector3(
                Vector3.Dot(Extent(0), size), Vector3.Dot(Extent(1), size), Vector3.Dot(Extent(2), size)));
        }

        private void FrameModel()
        {
            var renderers = previewModel.GetComponentsInChildren<Renderer>().Where(renderer => renderer.enabled).ToArray();
            if (renderers.Length == 0) throw new InvalidDataException("The model has no visible renderers.");
            var bounds = PreviewBounds(renderers[0]);
            foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(PreviewBounds(renderer));
            if (portrait && SakuraAvatarViewport.Live2DModelBounds(previewModel) is Bounds live2DBounds)
                bounds = live2DBounds;
            Vector3 center = bounds.center;
            float halfHeight = Mathf.Max(bounds.extents.y, bounds.extents.x);
            if (portrait) { center += Vector3.up * bounds.extents.y * .35f; halfHeight *= .7f; }
            float distance = Mathf.Max(.05f, halfHeight / Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f) * 1.12f);
            camera.transform.position = center + Vector3.forward * distance; camera.transform.LookAt(center);
            camera.farClipPlane = Mathf.Max(100, distance + bounds.size.magnitude * 2);
        }

        private void Update()
        {
            if (closed || active == null) return;
            if (!IsVisible(active.Element)) { StopPreview(); return; }
            if (previewModel != null && camera != null && camera.enabled && !portrait)
                previewModel.transform.Rotate(Vector3.up, Time.unscaledDeltaTime * 28, Space.Self);
        }

        private void End(Card card) { if (active == card) StopPreview(); }

        private void StopPreview()
        {
            revision++; cancellation?.Cancel(); cancellation?.Dispose(); cancellation = null;
            Loading = false; PreviewPath = null;
            var previousCard = active;
            active = null;
            if (previousCard?.Image != null)
            {
                previousCard.Image.image = previousCard.Thumbnail;
                previousCard.Image.style.display = previousCard.Thumbnail == null ? DisplayStyle.None : DisplayStyle.Flex;
                previousCard.Status.text = previousCard.Thumbnail == null ? "Hover to preview" : "";
                ShowThumbnail(previousCard);
            }
            if (camera != null) camera.enabled = false;
            if (previewModel != null) { previewModel.SetActive(false); Destroy(previewModel); previewModel = null; }
        }

        public void Close()
        {
            if (closed) return;
            closed = true; StopPreview();
            if (camera != null) { camera.targetTexture = null; Destroy(camera.gameObject); camera = null; }
            if (texture != null) { texture.Release(); Destroy(texture); texture = null; }
            if (current == this) current = null;
            Destroy(gameObject);
        }

        private void OnDisable() { StopPreview(); }
        private void OnDestroy() { Close(); }
    }
}
