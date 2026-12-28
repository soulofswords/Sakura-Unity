using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Live2D.Cubism.Core;
using Live2D.Cubism.Framework.Json;
using Live2D.Cubism.Rendering;
using Live2D.Cubism.Rendering.Masking;
using Mmd.Parser;
using Mmd.Rendering;
using Mmd.UnityIntegration;
using UnityEngine;
using Object = UnityEngine.Object;
using Newtonsoft.Json.Linq;

namespace Sakura.Unity
{
    public static class SakuraModelImport
    {
        public static string ResolveFile(string root, string relative)
        {
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(root, StringComparison.Ordinal))
                throw new ArgumentException("The model reference leaves its allowed folder.");
            for (string current = path; current != null && current.Length >= root.Length - 1; current = Path.GetDirectoryName(current))
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new ArgumentException("Model files cannot cross symbolic links or junctions.");
            return path;
        }

        public static async Task<GameObject> LoadPmx(string path, CancellationToken token, Action<string> status, bool thumbnail = false)
        {
            if (new FileInfo(path).Length > 512L * 1024 * 1024) throw new InvalidDataException("PMX file exceeds the 512 MB import limit.");
            var model = await Task.Run(() => new NativeMmdParser().LoadModel(File.ReadAllBytes(path)), token);
            token.ThrowIfCancellationRequested();
            // A still thumbnail uses the bind pose and never plays morphs or simulates physics.
            if (thumbnail)
            {
                model.morphs.Clear();
                model.physics = new MmdPhysicsDefinition();
            }
            int repairs = RepairPmxReferences(model);
            var authoredTextures = model.materials.Select(item => new[] { item.texture, item.sphereTexture, item.toonShared ? "Shared toon " + (item.sharedToonIndex + 1) : item.toonTexture }).ToArray();
            ApplyPackageTextureOverrides(path, model);
            MmdUnityModelInstance Create() => model.bones.Count == 0
                ? MmdUnityModelFactory.CreateStaticModel(model, path, .08f, MmdMaterialPreset.MmdToonLit)
                : MmdUnityModelFactory.CreateSkinnedModel(model, path, .08f, MmdMaterialPreset.MmdToonLit);
            if (!thumbnail) status("Preparing PMX textures…");
            var instance = thumbnail ? Create() : await MmdRuntimeTextureResolver.WithPreparedPngs(
                path, model.materials.Select(m => m.texture).Distinct().ToArray(), Create, token);
            var resources = instance.Root.AddComponent<SakuraImportedAssets>();
            resources.Owned.Add(instance.Mesh);
            resources.Owned.AddRange(instance.Materials);
            resources.Owned.AddRange(instance.OwnedTextures);
            instance.Root.AddComponent<SakuraPmxModel>().Initialize(instance, model, path, authoredTextures);
            if (instance.ShaderDiagnostics.shaderFallbackUsed)
            {
                Object.Destroy(instance.Root);
                throw new InvalidOperationException("The MMD URP toon shader is unavailable. " + instance.ShaderDiagnostics.fallbackReason);
            }
            status("PMX loaded · " + instance.Materials.Length + " materials · " + instance.LoadedDiffuseTextureCount +
                " colour textures · " + instance.LoadedToonTextureCount + " toon maps · " + instance.LoadedSphereTextureCount +
                " sphere maps · " + (instance.MissingTextureReferenceCount + instance.UnsupportedTextureReferenceCount) + " unresolved references" +
                (repairs == 0 ? "" : " · " + repairs + " PMX import corrections this session"));
            return instance.Root;
        }

        // Keep PMX indices stable: animation, morphs and rigid bodies refer to them.
        public static int RepairPmxReferences(MmdModelDefinition model)
        {
            var morphs = new HashSet<int>(model.morphs.Select(morph => morph.index));
            var materials = new HashSet<int>(model.materials.Select(material => material.index)) { -1 };
            int repairs = 0;
            // Mesh bounds include orphan vertices. Some PMX exports leave coordinates near
            // float.MaxValue there. Keep the vertex and morph indices stable in memory.
            if (model.indices.Count > 0)
            {
                var used = new bool[model.vertices.Count];
                foreach (int index in model.indices)
                {
                    if ((uint)index >= (uint)used.Length)
                        throw new InvalidDataException("PMX triangle refers to an invalid vertex.");
                    used[index] = true;
                }
                var anchor = model.vertices[model.indices[0]].position;
                bool adjustedBounds = false;
                for (int i = 0; i < used.Length; i++)
                {
                    if (used[i]) continue;
                    var vertex = model.vertices[i];
                    if (vertex.position.Length != 3 || anchor.Length != 3 || (vertex.position[0] == anchor[0] && vertex.position[1] == anchor[1] && vertex.position[2] == anchor[2])) continue;
                    Array.Copy(anchor, vertex.position, 3);
                    adjustedBounds = true;
                }
                if (adjustedBounds) repairs++;
            }
            foreach (var morph in model.morphs)
            {
                if (string.IsNullOrWhiteSpace(morph.name))
                {
                    morph.name = "Unnamed morph " + morph.index;
                    repairs++;
                }
                repairs += morph.groupOffsets.RemoveAll(offset => offset.morphIndex == morph.index || !morphs.Contains(offset.morphIndex));
                repairs += morph.materialOffsets.RemoveAll(offset => !materials.Contains(offset.materialIndex));
            }

            var parents = new Dictionary<int, MmdBoneDefinition>();
            foreach (var bone in model.bones)
                if (!parents.TryAdd(bone.index, bone)) return repairs; // The validator diagnoses duplicate indices.
            var complete = new HashSet<int>();
            var chain = new HashSet<int>();
            foreach (var bone in model.bones)
            {
                chain.Clear();
                var current = bone;
                while (!complete.Contains(current.index))
                {
                    chain.Add(current.index);
                    if (current.parentIndex < 0 || !parents.TryGetValue(current.parentIndex, out var parent)) break;
                    if (chain.Contains(parent.index))
                    {
                        current.parentIndex = -1;
                        repairs++;
                        break;
                    }
                    current = parent;
                }
                complete.UnionWith(chain);
            }
            return repairs;
        }

        public static void ApplyPackageTextureOverrides(string path, MmdModelDefinition model)
        {
            string folder = Path.GetDirectoryName(path);
            string metadata = ResolveFile(folder, "textures.json");
            if (!File.Exists(metadata)) return;
            if (new FileInfo(metadata).Length > 2L * 1024 * 1024) throw new InvalidDataException("Texture mapping metadata exceeds 2 MB.");
            var json = JObject.Parse(File.ReadAllText(metadata));
            var explicitParts = (json["materials"] as JObject)?.GetValue(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) as JObject;
            var aliases = json["textures"] as JObject;
            string Resolve(int index, string slot, string original)
            {
                string chosen = (explicitParts?[index.ToString()] as JObject)?.Value<string>(slot);
                if (chosen == null && aliases != null)
                    chosen = aliases.Properties().FirstOrDefault(property => property.Name.Replace('\\','/').Equals(original.Replace('\\','/'), StringComparison.OrdinalIgnoreCase))?.Value.Value<string>();
                if (chosen == null) return original;
                string resolved = ResolveFile(folder, chosen);
                return resolved.Substring(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace('\\','/');
            }
            foreach (var material in model.materials)
            {
                material.texture = Resolve(material.index, "diffuse", material.texture);
                material.sphereTexture = Resolve(material.index, "sphere", material.sphereTexture);
                string toon = Resolve(material.index, "toon", material.toonTexture);
                if (toon != material.toonTexture) { material.toonShared = false; material.sharedToonIndex = -1; }
                material.toonTexture = toon;
            }
        }

        private static long Live2DModelPixelBudget => (Application.isMobilePlatform ? 64L : 256L) * 1024 * 1024;

        public static long Live2DTexturePixels(byte[] bytes, long remainingPixels)
        {
            long width, height;
            if (bytes != null && bytes.Length >= 33 && bytes[0] == 137 && bytes[1] == 80 && bytes[2] == 78 && bytes[3] == 71
                && bytes[4] == 13 && bytes[5] == 10 && bytes[6] == 26 && bytes[7] == 10
                && ReadDimension(8) == 13 && bytes[12] == 'I' && bytes[13] == 'H' && bytes[14] == 'D' && bytes[15] == 'R')
            {
                width = ReadDimension(16);
                height = ReadDimension(20);
            }
            else if (bytes != null && bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xd8)
            {
                try { (width, height) = MmdJpegHeaderValidator.ReadDimensions(bytes); }
                catch (ArgumentException error) { throw new InvalidDataException("The Live2D JPEG header is invalid or exceeds the texture budget.", error); }
            }
            else throw new InvalidDataException("Live2D textures must be valid PNG or JPEG images.");

            int maximumDimension = Math.Min(8192, SystemInfo.maxTextureSize);
            long maximumPixels = (Application.isMobilePlatform ? 32L : 64L) * 1024 * 1024;
            if (width <= 0 || height <= 0 || width > maximumDimension || height > maximumDimension || width * height > maximumPixels)
                throw new InvalidDataException("A Live2D texture exceeds the supported image size. Use smaller texture atlases.");
            long pixels = width * height;
            if (pixels > remainingPixels) throw new InvalidDataException("Live2D textures exceed this device's combined texture budget. Use smaller texture atlases.");
            return pixels;

            uint ReadDimension(int offset) => (uint)bytes[offset] << 24 | (uint)bytes[offset + 1] << 16 | (uint)bytes[offset + 2] << 8 | bytes[offset + 3];
        }

        // The shared 4K texture retains all outfits. These meshes use original
        // 8192-space texels packed into a second 2048 sheet with top-left offsets.
        private static void ApplyMascotDetails(CubismModel model, List<Object> owned)
        {
#if UNITY_EDITOR || UNITY_STANDALONE
#if UNITY_EDITOR
            string folder = Path.Combine(Application.dataPath, "..", "DesktopAssets");
#else
            string folder = Path.Combine(Application.streamingAssetsPath, "Sakura");
#endif
            var offsets = JObject.Parse(File.ReadAllText(Path.Combine(folder, "kimono-v1.json")));
            var changes = new List<(CubismRenderer renderer, Vector2[] uv)>();
            foreach (var renderer in model.GetComponentsInChildren<CubismRenderer>(true))
            {
                var drawable = renderer.Drawable;
                if (drawable == null || !(offsets[drawable.Id] is JArray shift)) continue;
                if (renderer.Mesh == null || drawable.TextureIndex != 0 || shift.Count != 2)
                    throw new InvalidDataException("Invalid detail mesh " + drawable.Id);
                var uv = drawable.VertexUvs;
                var delta = new Vector2((int)shift[0], -(int)shift[1] - 6144) / 2048f;
                for (int i = 0; i < uv.Length; i++)
                {
                    uv[i] = uv[i] * 4f + delta;
                    if (uv[i].x < 0 || uv[i].x > 1 || uv[i].y < 0 || uv[i].y > 1)
                        throw new InvalidDataException("Invalid UV for " + drawable.Id);
                }
                changes.Add((renderer, uv));
            }
            if (changes.Count != offsets.Count || changes.Count == 0)
                throw new InvalidDataException("Mascot mesh IDs do not match the detail atlas.");
            byte[] bytes = File.ReadAllBytes(Path.Combine(folder, "kimono-v1.png"));
            Live2DTexturePixels(bytes, 2048L * 2048);
            var sheet = new Texture2D(2, 2, TextureFormat.RGBA32, true, false)
                { name = "Sakura Kimono", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
            owned.Add(sheet);
            if (!ImageConversion.LoadImage(sheet, bytes, true) || sheet.width != 2048 || sheet.height != 2048)
                throw new InvalidDataException("Invalid mascot detail texture.");
            foreach (var (renderer, uv) in changes)
            {
                // Cubism alternates buffers as the avatar moves. Update both once.
                renderer.Mesh.uv = uv;
                renderer.SwapMeshes();
                try { renderer.Mesh.uv = uv; }
                finally { renderer.SwapMeshes(); }
                renderer.MainTexture = sheet;
            }
            Debug.Log($"[Sakura] Applied mascot detail texture to {changes.Count} meshes.");
#endif
        }

        // Preserve Cubism mask keywords. Its batcher groups drawables by material.
        static void ApplyStarterFinish(CubismModel model, List<Object> owned)
        {
            var shader = Resources.Load<Shader>("Sakura/MascotFinish");
            if (!shader || !shader.isSupported) { Debug.LogWarning("[Sakura] Mascot shader unavailable."); return; }
            // Only the costume and back hair use the optional finish shader.
            var cache = new Dictionary<(Material, int, string), Material>();
            foreach (var renderer in model.GetComponentsInChildren<CubismRenderer>(true))
            {
                if (renderer.Drawable == null) continue;
                string id = renderer.Drawable.Id;
                int style = id.StartsWith("Kimono", StringComparison.Ordinal) ? 8
                    : id.StartsWith("Hair", StringComparison.Ordinal) || id.StartsWith("Bangs_", StringComparison.Ordinal) ? 9
                    : id == "Body_Neck" || id == "Body_Collar" || id.StartsWith("Body_UpperArm", StringComparison.Ordinal)
                        || id.StartsWith("Fit_Kimono_", StringComparison.Ordinal) ? 10 : 0;
                if (style == 0) continue;
                var original = renderer.DrawMaterial;
                if (!original || original.shader.name != "Unlit/BlendMode/CompatibleBlend") continue;
                var key = (original, style, style == 8 || style == 10 || style == 11 ? "" : id);
                if (!cache.TryGetValue(key, out var material))
                {
                    material = new Material(original) { shader = shader, name = "Sakura finish " + style };
                    material.shaderKeywords = original.shaderKeywords;
                    material.SetFloat("_Finish", style);
                    if (key.Item3.Length != 0 && style != 13)
                    {
                        var map = renderer.Mesh.uv;
                        var low = Vector2.Min(map[0],map[map.Length-1]);
                        var high = Vector2.Max(map[0],map[map.Length-1]);
                        material.SetVector("_Tile", new Vector4(low.x,low.y,high.x,high.y));
                    }
                    cache.Add(key, material);
                    owned.Add(material);
                }
                renderer.DrawMaterial = material;
            }
        }

        public static GameObject LoadLive2D(string path, bool mascot = false)
        {
            if (new FileInfo(path).Length > 8L * 1024 * 1024) throw new InvalidDataException("The Live2D model manifest exceeds 8 MB.");
            string folder = Path.GetDirectoryName(path);
            var owned = new List<Object>();
            var textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
            long remainingPixels = Live2DModelPixelBudget;
            CubismModel model = null;
            try
            {
                object ReadAsset(Type type, string assetPath)
                {
                    string file = ResolveFile(folder, assetPath);
                    if (!File.Exists(file)) return null;
                    if (new FileInfo(file).Length > 128L * 1024 * 1024) throw new InvalidDataException("A Live2D asset exceeds the 128 MB runtime limit.");
                    if (type == typeof(string)) return File.ReadAllText(file);
                    if (type == typeof(byte[])) return File.ReadAllBytes(file);
                    if (type != typeof(Texture2D)) throw new InvalidDataException("Unsupported Live2D asset type.");
                    if (textures.TryGetValue(file, out var existing)) return existing;
                    byte[] bytes = File.ReadAllBytes(file);
                    remainingPixels -= Live2DTexturePixels(bytes, remainingPixels);
                    var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { name = Path.GetFileName(file), wrapMode = TextureWrapMode.Clamp };
                    owned.Add(texture);
                    if (!ImageConversion.LoadImage(texture, bytes, markNonReadable: true)) throw new InvalidDataException("Could not decode Live2D texture " + texture.name);
                    textures.Add(file, texture);
                    return texture;
                }

                var json = CubismModel3Json.LoadAtPath(path, ReadAsset);
                if (json == null || json.Moc3 == null) throw new InvalidDataException("The model3.json or referenced MOC3 is missing.");
                foreach (var texture in json.Textures)
                    if (texture == null) throw new InvalidDataException("A referenced Live2D texture is missing.");
                model = json.ToModel(shouldImportAsOriginalWorkflow: true);
                if (model == null) throw new InvalidDataException("Cubism could not create this model.");
                if (model.GetComponent<CubismRenderController>() == null) model.gameObject.AddComponent<CubismRenderController>();
                int maskGroups = model.Drawables.Select(drawable => drawable.Masks).Where(masks => masks.Length > 0)
                    .Select(masks => string.Join("|", masks.Select(mask => mask.Id).OrderBy(id => id))).Distinct().Count();
                var maskController = model.GetComponent<CubismMaskTextureController>();
                if (maskController != null && maskGroups > 36) maskController.RenderTextureCount = (maskGroups + 31) / 32;
                if (mascot)
                {
                    try { ApplyMascotDetails(model, owned); }
                    catch (Exception e) { Debug.LogWarning("[Sakura] Mascot detail unavailable: " + e.Message); }
                }
                if (mascot) ApplyStarterFinish(model, owned);
                owned.Add(model.Moc);
                var resources = model.gameObject.AddComponent<SakuraImportedAssets>();
                resources.Owned.AddRange(owned);
                return model.gameObject;
            }
            catch
            {
                if (model != null) Object.Destroy(model.gameObject);
                foreach (var asset in owned) if (asset != null) Object.Destroy(asset);
                throw;
            }
        }
    }
}
