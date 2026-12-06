#nullable enable

using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Mmd.Rendering;
using AlphaSamples = Mmd.Rendering.MmdMaterialTransparencyPolicy.AlphaSamples;

namespace Mmd.UnityIntegration
{
    internal static partial class MmdUnityMaterialBuilder
    {
        private static void ApplyMaterialRenderingPolicy(
            Material material,
            float alpha,
            MmdMaterialSurfaceMode transparencyMode,
            string cullingPolicy,
            int materialRenderOrder,
            MmdMaterialRenderingTargets targets)
        {
            if (!IsFinite(alpha) || alpha < 0.0f || alpha > 1.0f)
            {
                throw new ArgumentException("Material alpha must be finite and between 0 and 1.");
            }

            SetColorAlpha(material, targets.BaseColorProperty, alpha);
            SetColorAlpha(material, targets.ColorProperty, alpha);
            if (HasProperty(material, targets.AlphaProperty))
            {
                material.SetFloat(targets.AlphaProperty, alpha);
            }

            ApplyMaterialCullingPolicy(material, cullingPolicy, targets.CullProperty);
            MmdMaterialSurfaceState state = MmdMaterialSurfaceState.Create(
                transparencyMode,
                materialRenderOrder,
                AlphaClipThreshold);
            MmdMaterialSurfaceApplier.Apply(material, state, targets);
        }

        private static void ApplyMaterialCullingPolicy(
            Material material,
            string cullingPolicy,
            string cullProperty)
        {
            if (!HasProperty(material, cullProperty))
            {
                return;
            }

            if (string.Equals(cullingPolicy, "double-sided", StringComparison.Ordinal))
            {
                material.SetFloat(cullProperty, (float)CullMode.Off);
            }
            else if (string.Equals(cullingPolicy, "backface-culling", StringComparison.Ordinal))
            {
                material.SetFloat(cullProperty, (float)CullMode.Back);
            }
        }

        private static MmdMaterialSurfaceMode ResolveMaterialTransparencyMode(
            MmdRenderingDescriptor descriptor,
            MmdMaterialDescriptor source,
            MmdRuntimeTextureResolution textureResolution)
        {
            MmdResolvedTexture? diffuseTexture = FindResolvedDiffuseTexture(textureResolution, source.materialIndex);
            AlphaSamples alpha = source.alpha >= 1.0f
                ? ScanTextureAlpha(diffuseTexture?.Texture, descriptor, source.materialIndex)
                : default;
            string effectiveMaterialName = source.name ?? string.Empty;
            if (diffuseTexture != null)
            {
                effectiveMaterialName += " " + System.IO.Path.GetFileNameWithoutExtension(diffuseTexture.Reference);
                effectiveMaterialName += " " + System.IO.Path.GetFileNameWithoutExtension(diffuseTexture.ResolvedPath);
            }

            string mode = MmdMaterialTransparencyPolicy.ResolveScannedMaterialTransparencyMode(
                source.alpha, effectiveMaterialName, alpha);

            return MapTransparencyMode(mode);
        }

        private static AlphaSamples ScanTextureAlpha(
            Texture2D? texture,
            MmdRenderingDescriptor descriptor,
            int materialIndex)
        {
            if (texture == null || !texture.isReadable || texture.format == TextureFormat.RGB24)
            {
                return default;
            }

            NativeArray<Color32> pixels = default;
            bool ownsPixels = texture.format != TextureFormat.RGBA32;
            try
            {
                pixels = ownsPixels
                    ? new NativeArray<Color32>(texture.GetPixels32(), Allocator.Temp)
                    : texture.GetPixelData<Color32>(0);
                if (pixels.Length == 0)
                {
                    return default;
                }

                AlphaSamples samples = ScanUsedTextureAlpha(texture.width, texture.height, pixels, descriptor, materialIndex);
                if (samples.Count == 0)
                {
                    for (int i = 0; i < pixels.Length; i++) samples.Add(pixels[i].a);
                }

                return samples;
            }
            catch (UnityException)
            {
                return default;
            }
            finally
            {
                if (ownsPixels && pixels.IsCreated)
                {
                    pixels.Dispose();
                }
            }
        }

        private static AlphaSamples ScanUsedTextureAlpha(
            int width,
            int height,
            NativeArray<Color32> pixels,
            MmdRenderingDescriptor descriptor,
            int materialIndex)
        {
            var samples = new AlphaSamples();
            if (descriptor.vertices == null || descriptor.indices == null || descriptor.submeshes == null)
            {
                return samples;
            }

            MmdSubmeshDescriptor? submesh = null;
            for (int i = 0; i < descriptor.submeshes.Count; i++)
            {
                MmdSubmeshDescriptor candidate = descriptor.submeshes[i];
                if (candidate != null && candidate.materialIndex == materialIndex)
                {
                    submesh = candidate;
                    break;
                }
            }

            if (submesh == null)
            {
                return samples;
            }

            int end = Math.Min(descriptor.indices.Count, submesh.indexStart + submesh.indexCount);
            for (int i = Math.Max(0, submesh.indexStart); i + 2 < end; i += 3)
            {
                if (!TryGetViewportUv(descriptor, descriptor.indices[i], out Vector2 a) ||
                    !TryGetViewportUv(descriptor, descriptor.indices[i + 1], out Vector2 b) ||
                    !TryGetViewportUv(descriptor, descriptor.indices[i + 2], out Vector2 c))
                {
                    continue;
                }

                AddTriangleTextureAlpha(width, height, pixels, a, b, c, ref samples);
            }

            return samples;
        }

        private static bool TryGetViewportUv(MmdRenderingDescriptor descriptor, int vertexIndex, out Vector2 uv)
        {
            uv = default;
            if (vertexIndex < 0 || vertexIndex >= descriptor.vertices.Count)
            {
                return false;
            }

            float[] sourceUv = descriptor.vertices[vertexIndex].uv;
            if (sourceUv == null || sourceUv.Length < 2)
            {
                return false;
            }

            float[] viewportUv = MmdTextureOrientationDescriptorBuilder.ToViewportUv(sourceUv);
            uv = new Vector2(viewportUv[0], viewportUv[1]);
            return true;
        }

        private static void AddTriangleTextureAlpha(
            int width,
            int height,
            NativeArray<Color32> pixels,
            Vector2 a,
            Vector2 b,
            Vector2 c,
            ref AlphaSamples samples)
        {
            int scanWidth = Math.Min(width, TextureAlphaGeometryScanResolution);
            int scanHeight = Math.Min(height, TextureAlphaGeometryScanResolution);
            int minX = ClampPixel(Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) * scanWidth), scanWidth);
            int maxX = ClampPixel(Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) * scanWidth), scanWidth);
            int minY = ClampPixel(Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) * scanHeight), scanHeight);
            int maxY = ClampPixel(Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) * scanHeight), scanHeight);
            int before = samples.Count;

            for (int y = minY; y <= maxY; y++)
            {
                float v = (y + 0.5f) / scanHeight;
                for (int x = minX; x <= maxX; x++)
                {
                    float u = (x + 0.5f) / scanWidth;
                    if (IsPointInTriangle(new Vector2(u, v), a, b, c))
                    {
                        int textureX = ClampPixel(Mathf.FloorToInt(u * width), width);
                        int textureY = ClampPixel(Mathf.FloorToInt(v * height), height);
                        samples.Add(pixels[textureY * width + textureX].a);
                    }
                }
            }

            if (samples.Count == before)
            {
                AddNearestTextureAlpha(width, height, pixels, a, ref samples);
                AddNearestTextureAlpha(width, height, pixels, b, ref samples);
                AddNearestTextureAlpha(width, height, pixels, c, ref samples);
            }
        }

        private static bool IsPointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = Sign(p, a, b);
            float d2 = Sign(p, b, c);
            float d3 = Sign(p, c, a);
            bool hasNegative = d1 < 0.0f || d2 < 0.0f || d3 < 0.0f;
            bool hasPositive = d1 > 0.0f || d2 > 0.0f || d3 > 0.0f;
            return !(hasNegative && hasPositive);
        }

        private static float Sign(Vector2 p1, Vector2 p2, Vector2 p3)
        {
            return (p1.x - p3.x) * (p2.y - p3.y) - (p2.x - p3.x) * (p1.y - p3.y);
        }

        private static void AddNearestTextureAlpha(int width, int height, NativeArray<Color32> pixels, Vector2 uv, ref AlphaSamples samples)
        {
            int x = ClampPixel(Mathf.FloorToInt(uv.x * width), width);
            int y = ClampPixel(Mathf.FloorToInt(uv.y * height), height);
            samples.Add(pixels[y * width + x].a);
        }

        private static int ClampPixel(int value, int size)
        {
            if (value < 0)
            {
                return 0;
            }

            if (value >= size)
            {
                return size - 1;
            }

            return value;
        }

        private static MmdMaterialSurfaceMode MapTransparencyMode(string mode)
        {
            return mode switch
            {
                MmdMaterialTransparencyPolicy.ModeAlphaBlend => MmdMaterialSurfaceMode.AlphaBlend,
                MmdMaterialTransparencyPolicy.ModeAlphaTest => MmdMaterialSurfaceMode.AlphaTest,
                _ => MmdMaterialSurfaceMode.Opaque
            };
        }

        internal static void ReapplyImportedMaterialTransparency(
            Material material,
            MmdRenderingDescriptor descriptor,
            MmdMaterialDescriptor source,
            int materialRenderOrder,
            string? diffuseReference,
            string? diffuseResolvedPath,
            Texture2D? diffuseTextureForAlpha,
            MmdMaterialRenderingTargets? renderingTargets = null)
        {
            if (material == null || descriptor == null || source == null) return;
            AlphaSamples alpha = source.alpha >= 1.0f
                ? ScanTextureAlpha(diffuseTextureForAlpha, descriptor, source.materialIndex)
                : default;
            string effectiveMaterialName = source.name ?? string.Empty;
            if (diffuseTextureForAlpha != null)
            {
                effectiveMaterialName += " " + System.IO.Path.GetFileNameWithoutExtension(diffuseReference ?? string.Empty);
                effectiveMaterialName += " " + System.IO.Path.GetFileNameWithoutExtension(diffuseResolvedPath ?? string.Empty);
            }
            string mode = MmdMaterialTransparencyPolicy.ResolveScannedMaterialTransparencyMode(
                source.alpha, effectiveMaterialName, alpha);
            MmdMaterialRenderingTargets effectiveTargets =
                renderingTargets ?? MmdMaterialRenderingTargets.BuiltIn;
            ApplyMaterialRenderingPolicy(
                material,
                source.alpha,
                MapTransparencyMode(mode),
                source.cullingPolicy,
                materialRenderOrder,
                effectiveTargets);
            ApplyMapperShaderState(material, effectiveTargets);
        }
    }
}
