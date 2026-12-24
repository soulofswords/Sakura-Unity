using System;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace Sakura.Unity.Editor
{
    public static class SakuraConversionChecks
    {
        // Pass exported files separated by Path.PathSeparator. Never change the selected avatar.
        public static async void RunBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Run in batch mode.");
            int failures = 0;
            string paths = Environment.GetEnvironmentVariable("SAKURA_CONVERSION_CHECK");
            if (string.IsNullOrWhiteSpace(paths))
            {
                Debug.LogError("Set SAKURA_CONVERSION_CHECK to the files to import.");
                EditorApplication.Exit(2);
                return;
            }
            foreach (string path in paths.Split(Path.PathSeparator))
            {
                GameObject model = null;
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    if (path.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase))
                    {
                        model = await SakuraAvatarViewport.LoadVrm(path, timeout.Token);
                        var animator = model.GetComponent<Animator>();
                        if (!animator || !animator.isHuman || !animator.avatar.isValid)
                            throw new InvalidDataException("Invalid humanoid avatar.");
                    }
                    else if (path.EndsWith(".pmx", StringComparison.OrdinalIgnoreCase))
                        model = await SakuraModelImport.LoadPmx(path, timeout.Token, Debug.Log);
                    else throw new InvalidDataException("Expected PMX or VRM.");
                    var meshes = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                    if (meshes.Length == 0 || meshes.Any(m => !m.sharedMesh || m.bones.Length == 0 || m.bones.Any(b => !b)))
                        throw new InvalidDataException("Missing skinned mesh or bones.");
                    Debug.Log($"Conversion PASS {path} meshes={meshes.Length} materials={meshes.Sum(m => m.sharedMaterials.Length)}");
                }
                catch (Exception e)
                {
                    failures++;
                    Debug.LogError($"Conversion FAIL {path} {e}");
                }
                finally
                {
                    if (model) UnityEngine.Object.DestroyImmediate(model);
                }
            }
            EditorApplication.Exit(failures == 0 ? 0 : 1);
        }
    }
}
