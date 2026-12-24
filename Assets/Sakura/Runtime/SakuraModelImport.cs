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

        public static GameObject LoadLive2D(string path)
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
